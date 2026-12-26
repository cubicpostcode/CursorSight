// Copyright (C) 2026 Cubic Postcode
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program. If not, see <https://www.gnu.org/licenses/>.

using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using CursorSight.Core.Engine;
using CursorSight.Core.Geometry;
using CursorSight.Core.Settings;
using PixelRect = CursorSight.Core.Geometry.PixelRect;

namespace CursorSight.Desktop.Views;

/// <summary>Shows the overlay when rulers or crosshair are on, and keeps it on the pointer's screen.</summary>
internal sealed class OverlayController
{
    private readonly CursorSightEngine _engine;
    private readonly DispatcherTimer? _watch;
    private OverlayWindow? _window;
    private CursorSnapshot? _latest;
    private int _pending;

    public OverlayController(CursorSightEngine engine)
    {
        _engine = engine;
        if (engine.Platform.Overlay is not { } host) return;
        engine.PositionChanged += OnPosition;
        // A compositor can start after CursorSight, for example at login, or stop. Then the rulers must follow.
        _watch = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) =>
        {
            AppSettings s = _engine.Settings;
            if ((s.ShowRulers || s.ShowCrosshair) && (_window?.IsVisible ?? false) != host.CanShowOverlay) Apply();
        });
        _watch.Start();
    }

    private void OnPosition(CursorSnapshot snap)
    {
        lock (this) _latest = snap;
        if (Interlocked.Exchange(ref _pending, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _pending, 0);
            CursorSnapshot? latest;
            lock (this) latest = _latest;
            if (latest is CursorSnapshot s) _window?.Follow(s);
        }, DispatcherPriority.Render);
    }

    public void Apply()
    {
        if (_engine.Platform.Overlay is not { } host) return;
        AppSettings s = _engine.Settings;
        if ((!s.ShowRulers && !s.ShowCrosshair) || !host.CanShowOverlay)
        {
            _window?.Hide();
            return;
        }
        _window ??= new OverlayWindow(host, s);
        if (!_window.IsVisible) _window.Show();
        _window.ApplySettings();
        CursorSnapshot? latest;
        lock (this) latest = _latest;
        if (latest is CursorSnapshot snap) _window.Follow(snap);
    }
}

/// <summary>A transparent, click-through window that covers one screen with rulers and a crosshair.</summary>
internal sealed class OverlayWindow : Window
{
    private readonly Core.Platform.IOverlayHost _host;
    private readonly AppSettings _settings;
    private readonly RulerView _view;
    private CursorSnapshot? _at;

    public OverlayWindow(Core.Platform.IOverlayHost host, AppSettings settings)
    {
        _host = host;
        _settings = settings;
        Title = "CursorSight rulers";
        WindowDecorations = WindowDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = null;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        Content = _view = new RulerView(settings, clearAroundPointer: !host.CanHideFromCapture);
        Opened += (_, _) => ApplySettings();
    }

    private nint Handle => TryGetPlatformHandle()?.Handle ?? 0;

    public void ApplySettings()
    {
        if (Handle != 0) _host.MakeClickThrough(Handle, _settings.HideRulersFromCapture);
        _view.InvalidateVisual();
    }

    public void Follow(CursorSnapshot snap)
    {
        if (Handle != 0 && (_at is not CursorSnapshot old || !old.IsSameScreen(snap)))
        {
            // Avalonia is told first, or it would put its own size back when the window appears.
            Position = new Avalonia.PixelPoint(snap.Screen.Left, snap.Screen.Top);
            Width = snap.Screen.Width / RenderScaling;
            Height = snap.Screen.Height / RenderScaling;
            _host.Place(Handle, snap.Screen);
        }
        _at = snap;
        _view.Pointer = snap;
        _view.InvalidateVisual();
    }
}

/// <summary>Draws the percentage grid (Y grows upwards) and the crosshair, each line with a black halo for contrast.</summary>
internal sealed class RulerView(AppSettings settings, bool clearAroundPointer) : Control
{
    private const double CrosshairGap = 24;

    // The color-blind-safe Okabe-Ito pair: orange for X, sky blue for Y. Both are above 9:1 on the black halo.
    private static readonly IBrush XAxis = new SolidColorBrush(Color.FromRgb(0xE6, 0x9F, 0x00)).ToImmutable();
    private static readonly IBrush YAxis = new SolidColorBrush(Color.FromRgb(0x56, 0xB4, 0xE9)).ToImmutable();

    public CursorSnapshot? Pointer { get; set; }

    private IBrush Brush(bool x) => settings.RulerColor switch
    {
        RulerColorPreset.Cyan => Brushes.Cyan,
        RulerColorPreset.Lime => Brushes.Lime,
        RulerColorPreset.White => Brushes.White,
        RulerColorPreset.Magenta => Brushes.Magenta,
        _ => x ? XAxis : YAxis
    };

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w <= 1 || h <= 1) return;

        Point? pointer = null;
        IDisposable? clip = null;
        if (Pointer is CursorSnapshot c)
        {
            // Fractions of the screen, so the crosshair is exact at any display scaling.
            double sx = w / c.Screen.Width, sy = h / c.Screen.Height;
            pointer = new Point((c.X - c.Screen.Left + 0.5) * sx, (c.Y - c.Screen.Top + 0.5) * sy);
            if (clearAroundPointer)
            {
                // This system cannot hide the rulers from captures: leave the captured square empty instead.
                PixelRect box = ScreenLayout.BoxAround(c, settings.CaptureBoxPx);
                var hole = new Rect((box.Left - c.Screen.Left) * sx, (box.Top - c.Screen.Top) * sy, box.Width * sx, box.Height * sy);
                clip = context.PushGeometryClip(new CombinedGeometry(GeometryCombineMode.Exclude,
                    new RectangleGeometry(new Rect(0, 0, w, h)), new RectangleGeometry(hole)));
            }
        }
        using (clip)
        {
            if (settings.ShowRulers) DrawGrid(context, w, h);
            if (settings.ShowCrosshair && pointer is Point p) DrawCrosshair(context, p, w, h);
        }
    }

    private static void Line(DrawingContext context, IBrush brush, double thickness, Point a, Point b)
    {
        context.DrawLine(new Pen(Brushes.Black, thickness + 2), a, b);
        context.DrawLine(new Pen(brush, thickness), a, b);
    }

    private void DrawGrid(DrawingContext context, double w, double h)
    {
        using DrawingContext.PushedState _ = context.PushOpacity(settings.Opacity);
        double size = Math.Clamp(Math.Min(w, h) / 50.0, 13.0, 22.0);
        int step = Math.Clamp(settings.GridStepPercent, 1, 100);
        for (int p = 0; p <= 100; p += step)
        {
            double t = settings.LineThickness * (p % 50 == 0 ? 1.75 : 1);
            double x = Math.Clamp(p / 100.0 * w, t / 2, w - t / 2), y = Math.Clamp((1 - p / 100.0) * h, t / 2, h - t / 2);
            Line(context, Brush(x: true), t, new Point(x, 0), new Point(x, h));
            Line(context, Brush(x: false), t, new Point(0, y), new Point(w, y));
        }
        for (int p = 0; p <= 100; p += step)
        {
            Label(context, $"X {p}%", Brush(x: true), size, s => new Point(Math.Clamp(p / 100.0 * w - s.Width / 2, 0, w - s.Width), h - s.Height));
            if (p != 0) Label(context, $"Y {p}%", Brush(x: false), size, s => new Point(0, Math.Clamp((1 - p / 100.0) * h - s.Height / 2, 0, h - s.Height)));
        }
    }

    private static void Label(DrawingContext context, string text, IBrush brush, double size, Func<Size, Point> place)
    {
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, weight: FontWeight.Bold), size, brush);
        var box = new Size(formatted.Width + 8, formatted.Height + 2);
        Point at = place(box);
        context.FillRectangle(Brushes.Black, new Rect(at, box));
        context.DrawText(formatted, new Point(at.X + 4, at.Y + 1));
    }

    private void DrawCrosshair(DrawingContext context, Point p, double w, double h)
    {
        using DrawingContext.PushedState _ = context.PushOpacity(Math.Min(1.0, settings.Opacity + 0.2));
        double t = settings.LineThickness + 1;
        Line(context, Brush(x: true), t, new Point(p.X, 0), new Point(p.X, Math.Max(0, p.Y - CrosshairGap)));
        Line(context, Brush(x: true), t, new Point(p.X, Math.Min(h, p.Y + CrosshairGap)), new Point(p.X, h));
        Line(context, Brush(x: false), t, new Point(0, p.Y), new Point(Math.Max(0, p.X - CrosshairGap), p.Y));
        Line(context, Brush(x: false), t, new Point(Math.Min(w, p.X + CrosshairGap), p.Y), new Point(w, p.Y));
    }
}
