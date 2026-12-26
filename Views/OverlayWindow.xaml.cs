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
using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using CursorSight.Models;
using CursorSight.Services;

namespace CursorSight.Views
{
    /// <summary>
    /// Topmost, click-through (WS_EX_TRANSPARENT | WS_EX_LAYERED) ruler overlay covering the cursor's monitor:
    /// X 0%-100% left-to-right, Y 0%-100% bottom-up, plus an optional full-screen crosshair.
    /// </summary>
    public partial class OverlayWindow : Window
    {
        private AppSettings? _settings;
        private CursorSnapshot? _monitor;
        private CursorSnapshot? _lastCursor;
        private IntPtr _handle;
        private uint _appliedAffinity = uint.MaxValue;

        /// <summary>
        /// Half-size of the empty square left around the pointer (like the PowerToys crosshair gap), so the crosshair never
        /// hides the pointer or the word right under it.
        /// </summary>
        private const double CrosshairGap = 18;

        // Two segments per crosshair line (before and after the gap), updated in place instead of reallocated each move.
        private readonly LineGeometry[] _vSegments = { new(), new() };
        private readonly LineGeometry[] _hSegments = { new(), new() };

        public OverlayWindow()
        {
            InitializeComponent();
            var vertical = new GeometryGroup { Children = { _vSegments[0], _vSegments[1] } };
            var horizontal = new GeometryGroup { Children = { _hSegments[0], _hSegments[1] } };
            CrossV.Data = vertical;
            CrossVShadow.Data = vertical;
            CrossH.Data = horizontal;
            CrossHShadow.Data = horizontal;
            SourceInitialized += OnSourceInitialized;
            SizeChanged += (_, _) => Redraw();
        }

        /// <summary>Native window handle (read from any thread), used so inspection ignores the overlay itself.</summary>
        public IntPtr Handle => _handle;

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            _handle = hwnd;

            long exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            exStyle |= WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(exStyle));

            ApplyCaptureAffinity();

            if (_monitor is CursorSnapshot m) PlaceOnMonitor(m);
        }

        /// <summary>Applies colors, thickness, opacity, grid step and visibility from settings.</summary>
        public void ApplySettings(AppSettings settings)
        {
            _settings = settings;
            ApplyCaptureAffinity();
            double thickness = settings.LineThickness;

            // The vertical crosshair line marks X, the horizontal one marks Y.
            CrossV.Stroke = XBrushFor(settings.RulerColor);
            CrossH.Stroke = YBrushFor(settings.RulerColor);
            CrossV.StrokeThickness = thickness + 1;
            CrossH.StrokeThickness = thickness + 1;
            CrossVShadow.StrokeThickness = thickness + 4;
            CrossHShadow.StrokeThickness = thickness + 4;

            RulerCanvas.Opacity = settings.Opacity;
            CrosshairCanvas.Opacity = Math.Min(1.0, settings.Opacity + 0.2);
            RulerCanvas.Visibility = settings.ShowRulers ? Visibility.Visible : Visibility.Collapsed;
            CrosshairCanvas.Visibility = settings.ShowCrosshair ? Visibility.Visible : Visibility.Collapsed;

            bool shouldShow = settings.ShowRulers || settings.ShowCrosshair;
            if (shouldShow && !IsVisible) Show();
            else if (!shouldShow && IsVisible) Hide();

            Redraw();
        }

        /// <summary>Moves the overlay to the cursor's monitor if needed and repositions the crosshair.</summary>
        public void UpdateCursor(CursorSnapshot snap)
        {
            _lastCursor = snap;
            if (_monitor is not CursorSnapshot m || !m.IsSameMonitor(snap))
            {
                _monitor = snap;
                PlaceOnMonitor(snap);
                Redraw();
            }
            else
            {
                PositionCrosshair();
            }
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            // WPF applies the system-suggested rectangle on DPI change; snap back to the exact monitor bounds.
            if (_monitor is CursorSnapshot m) PlaceOnMonitor(m);
        }

        private void PlaceOnMonitor(CursorSnapshot m)
        {
            if (_handle == IntPtr.Zero) return;
            SetWindowPos(_handle, HWND_TOPMOST, m.MonitorLeft, m.MonitorTop, m.MonitorWidth, m.MonitorHeight,
                SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        }

        private void Redraw()
        {
            RulerCanvas.Children.Clear();
            AppSettings? s = _settings;
            double w = ActualWidth, h = ActualHeight;
            if (s == null || w <= 1 || h <= 1)
            {
                PositionCrosshair();
                return;
            }

            if (s.ShowRulers)
            {
                Brush xStroke = XBrushFor(s.RulerColor);
                Brush yStroke = YBrushFor(s.RulerColor);
                double thickness = s.LineThickness;
                int step = Math.Clamp(s.GridStepPercent, 1, 100);
                double fontSize = Math.Clamp(Math.Min(w, h) / 50.0, 13.0, 22.0);

                for (int p = 0; p <= 100; p += step)
                {
                    bool major = p % 50 == 0;
                    double t = major ? thickness * 1.75 : thickness;

                    // Vertical line at X = p% (left to right).
                    double x = Math.Clamp(p / 100.0 * w, t / 2, w - t / 2);
                    AddLine(x, 0, x, h, t, xStroke);

                    // Horizontal line at Y = p% (bottom up).
                    double y = Math.Clamp((1.0 - p / 100.0) * h, t / 2, h - t / 2);
                    AddLine(0, y, w, y, t, yStroke);

                    string label = p.ToString(CultureInfo.InvariantCulture) + "%";
                    AddLabel("X " + label, x, h, fontSize, xStroke, alignBottom: true);
                    if (p != 0) AddLabel("Y " + label, 0, y, fontSize, yStroke, alignBottom: false);
                }
            }

            PositionCrosshair();
        }

        private void AddLine(double x1, double y1, double x2, double y2, double thickness, Brush stroke)
        {
            // A black halo under each colored line keeps it visible on light and dark content alike.
            RulerCanvas.Children.Add(new Line
            {
                X1 = x1, Y1 = y1, X2 = x2, Y2 = y2,
                Stroke = Brushes.Black,
                StrokeThickness = thickness + 2,
                IsHitTestVisible = false
            });
            RulerCanvas.Children.Add(new Line
            {
                X1 = x1, Y1 = y1, X2 = x2, Y2 = y2,
                Stroke = stroke,
                StrokeThickness = thickness,
                IsHitTestVisible = false
            });
        }

        private void AddLabel(string text, double anchorX, double anchorY, double fontSize, Brush foreground, bool alignBottom)
        {
            var label = new Border
            {
                Background = Brushes.Black,
                Padding = new Thickness(4, 1, 4, 1),
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = text,
                    FontFamily = App.UiFont,
                    Foreground = foreground,
                    FontSize = fontSize,
                    FontWeight = FontWeights.Bold,
                    IsHitTestVisible = false
                }
            };
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Size size = label.DesiredSize;

            double left, top;
            if (alignBottom)
            {
                left = Math.Clamp(anchorX - size.Width / 2, 0, Math.Max(0, ActualWidth - size.Width));
                top = Math.Max(0, anchorY - size.Height);
            }
            else
            {
                left = anchorX;
                top = Math.Clamp(anchorY - size.Height / 2, 0, Math.Max(0, ActualHeight - size.Height));
            }

            Canvas.SetLeft(label, left);
            Canvas.SetTop(label, top);
            RulerCanvas.Children.Add(label);
        }

        /// <summary>
        /// By default the rulers are kept out of screen captures (Windows 10 2004+), so OCR and vision never read the overlay
        /// and it never shows in screenshots or meetings. Turning that off lets a sighted helper see it when screen sharing.
        /// </summary>
        private void ApplyCaptureAffinity()
        {
            if (_handle == IntPtr.Zero) return;
            uint wanted = _settings?.HideRulersFromCapture == false ? WDA_NONE : WDA_EXCLUDEFROMCAPTURE;
            if (wanted == _appliedAffinity) return;
            if (SetWindowDisplayAffinity(_handle, wanted)) _appliedAffinity = wanted;
        }

        private void PositionCrosshair()
        {
            if (_lastCursor is not CursorSnapshot c || ActualWidth <= 1 || ActualHeight <= 1) return;

            // Work in monitor fractions so the crosshair is exact at any DPI scale.
            double fx = (c.X - c.MonitorLeft) / (double)c.MonitorWidth;
            double fy = (c.Y - c.MonitorTop) / (double)c.MonitorHeight;
            double x = Math.Clamp(fx, 0, 1) * ActualWidth;
            double y = Math.Clamp(fy, 0, 1) * ActualHeight;

            _vSegments[0].StartPoint = new Point(x, 0);
            _vSegments[0].EndPoint = new Point(x, Math.Max(0, y - CrosshairGap));
            _vSegments[1].StartPoint = new Point(x, Math.Min(ActualHeight, y + CrosshairGap));
            _vSegments[1].EndPoint = new Point(x, ActualHeight);
            _hSegments[0].StartPoint = new Point(0, y);
            _hSegments[0].EndPoint = new Point(Math.Max(0, x - CrosshairGap), y);
            _hSegments[1].StartPoint = new Point(Math.Min(ActualWidth, x + CrosshairGap), y);
            _hSegments[1].EndPoint = new Point(ActualWidth, y);
        }

        /// <summary>
        /// X-axis color: Okabeâ€“Ito orange #E69F00. About 9.4:1 contrast on the black halo, and it stays distinct from
        /// the Y color for protanopia, deuteranopia and tritanopia (unlike red, which turns dark for protanopia).
        /// </summary>
        public static readonly Brush AxisXColor = CreateFrozenBrush(0xE6, 0x9F, 0x00);

        /// <summary>
        /// Y-axis color: Okabeâ€“Ito sky blue #56B4E9. About 9.1:1 contrast on black, nearly the same brightness as the
        /// X color so neither axis looks weaker.
        /// </summary>
        public static readonly Brush AxisYColor = CreateFrozenBrush(0x56, 0xB4, 0xE9);

        /// <summary>Color for X-axis elements: orange in the default axis-color scheme, otherwise the single chosen color.</summary>
        public static Brush XBrushFor(RulerColorPreset preset) => preset switch
        {
            RulerColorPreset.Cyan => Brushes.Cyan,
            RulerColorPreset.Lime => Brushes.Lime,
            RulerColorPreset.White => Brushes.White,
            RulerColorPreset.Magenta => Brushes.Magenta,
            _ => AxisXColor
        };

        /// <summary>Color for Y-axis elements: sky blue in the default axis-color scheme, otherwise the single chosen color.</summary>
        public static Brush YBrushFor(RulerColorPreset preset) => preset switch
        {
            RulerColorPreset.Cyan => Brushes.Cyan,
            RulerColorPreset.Lime => Brushes.Lime,
            RulerColorPreset.White => Brushes.White,
            RulerColorPreset.Magenta => Brushes.Magenta,
            _ => AxisYColor
        };

        private static Brush CreateFrozenBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        // ------------------------------------------------------------------ P/Invoke

        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_TRANSPARENT = 0x00000020L;
        private const long WS_EX_TOOLWINDOW = 0x00000080L;
        private const long WS_EX_LAYERED = 0x00080000L;
        private const long WS_EX_NOACTIVATE = 0x08000000L;
        private const uint WDA_NONE = 0x00000000;
        private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_NOOWNERZORDER = 0x0200;
        private static readonly IntPtr HWND_TOPMOST = new(-1);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
    }
}

