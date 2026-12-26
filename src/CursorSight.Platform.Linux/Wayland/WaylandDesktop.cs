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

using System.Diagnostics;
using CursorSight.Core.Platform;
using CursorSight.Platform.Linux.AtSpi;
using Microsoft.Win32.SafeHandles;
using SkiaSharp;

namespace CursorSight.Platform.Linux.Wayland;

/// <summary>Pointer, screens, screen capture, clicks and keys on Wayland, after the user allowed them.</summary>
internal sealed class WaylandDesktop : IPointer, IScreenCapture, IInputController, IDisposable
{
    private const int LeftButton = 0x110, RightButton = 0x111, Shift = 0xFFE1, Alt = 0xFFE9, F4 = 0xFFC1;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);

    private readonly PortalSession _portal;
    private readonly ScreenStreams _streams;
    private readonly Func<CancellationToken, Task<ForegroundWindow>> _activeWindow;
    private readonly IReadOnlyList<MonitorInfo> _monitors;
    private volatile bool _closed;

    private WaylandDesktop(PortalSession portal, ScreenStreams streams, Func<CancellationToken, Task<ForegroundWindow>> activeWindow)
    {
        (_portal, _streams, _activeWindow) = (portal, streams, activeWindow);
        _monitors = Arrange(portal.Screens.Select((s, i) => (s.Bounds, streams.Size(i))).ToList());
        portal.Closed += () =>
        {
            _closed = true;
            Closed?.Invoke();
        };
    }

    public event Action? Closed;
    public bool CanControl => _portal.CanControl;

    /// <summary>
    /// Asks for the screens and connects to them. Returns null and a reason if that was refused or failed.
    /// <paramref name="explain"/> is called before the desktop shows its question.
    /// </summary>
    public static async Task<(WaylandDesktop? Desktop, string Problem)> OpenAsync(PermissionFile permission, Action explain, Func<CancellationToken, Task<ForegroundWindow>> activeWindow)
    {
        const string Broken = "Your desktop did not share the screen in a way CursorSight understands.";
        if (await PortalSession.TryConnectAsync().ConfigureAwait(false) is not { } portal) return (null, Broken);
        ScreenStreams? streams = null;
        try
        {
            string token = permission.Read();
            Task<string?> asking = portal.OpenDesktopAsync(token, TimeSpan.FromMinutes(3));
            // An earlier yes is accepted at once. If not, the desktop is asking again, for example because a screen was added.
            if (token.Length == 0 || await Task.WhenAny(asking, Task.Delay(1500)).ConfigureAwait(false) != asking) explain();
            if (await asking.ConfigureAwait(false) is not { } next)
            {
                return (null, "CursorSight was not allowed to see the screen. Start CursorSight again to be asked once more.");
            }
            // Each permission is good for one start, and comes with the next one.
            permission.Write(next);
            using SafeFileHandle? remote = await portal.OpenPipeWireAsync().ConfigureAwait(false);
            if (remote == null || portal.Screens.Count == 0) return (null, Broken);
            streams = ScreenStreams.TryOpen(remote, portal.Screens.Select(s => s.Node).ToList());
            if (streams == null) return (null, "The PipeWire library is missing, so CursorSight cannot see the screen.");
            for (var clock = Stopwatch.StartNew(); Enumerable.Range(0, portal.Screens.Count).Any(i => streams.Size(i).Width == 0);)
            {
                if (clock.Elapsed > TimeSpan.FromSeconds(10)) return (null, Broken);
                await Task.Delay(20).ConfigureAwait(false);
            }
            var desktop = new WaylandDesktop(portal, streams, activeWindow);
            (portal, streams) = (null, null);
            return (desktop, string.Empty);
        }
        catch (Exception ex) when (PortalSession.IsExpected(ex))
        {
            return (null, Broken);
        }
        finally
        {
            streams?.Dispose();
            portal?.Dispose();
        }
    }

    /// <summary>
    /// Places the screens in one space of real pixels. Desktops place them in units that hide the scaling, so positions are
    /// stretched by the largest scale: screens never overlap, but there can be a gap beside a less scaled one.
    /// </summary>
    internal static IReadOnlyList<MonitorInfo> Arrange(IReadOnlyList<(PixelRect Logical, (int Width, int Height) Pixels)> screens)
    {
        static double Scale((PixelRect Logical, (int Width, int Height) Pixels) s) => s.Logical.Width > 0 ? (double)s.Pixels.Width / s.Logical.Width : 1;
        double largest = screens.Max(Scale);
        return screens.Select(s => new MonitorInfo(
            new PixelRect((int)Math.Round(s.Logical.Left * largest), (int)Math.Round(s.Logical.Top * largest), s.Pixels.Width, s.Pixels.Height),
            s.Logical is { Left: 0, Top: 0 }, Scale(s))).ToList();
    }

    // ------------------------------------------------------------------ pointer and screens

    public PixelPoint? GetPosition() =>
        !_closed && _streams.Position is var (screen, x, y) ? new PixelPoint(_monitors[screen].Bounds.Left + x, _monitors[screen].Bounds.Top + y) : null;

    public IReadOnlyList<MonitorInfo> GetMonitors() => _monitors;

    /// <summary>Wayland does not tell.</summary>
    public bool IsButtonDown() => false;

    public bool MoveTo(int x, int y)
    {
        for (int i = 0; i < _monitors.Count; i++)
        {
            MonitorInfo m = _monitors[i];
            if (!m.Bounds.Contains(x, y)) continue;
            double sx = (x - m.Bounds.Left) / m.Scale, sy = (y - m.Bounds.Top) / m.Scale;
            // The new position arrives with the next image. The caller reads it right after this. GNOME can lose the very first
            // move, while it is still adding the pointer, so an unconfirmed move is made once more, from beside the target.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (attempt > 0 && !Send(() => _portal.MoveAsync(_portal.Screens[i].Node, sx > 8 ? sx - 8 : sx + 8, sy))) return false;
                if (!Send(() => _portal.MoveAsync(_portal.Screens[i].Node, sx, sy))) return false;
                for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < 250; Thread.Sleep(2))
                {
                    if (GetPosition() is { } now && Math.Abs(now.X - x) <= 1 && Math.Abs(now.Y - y) <= 1) return true;
                }
            }
            return false;
        }
        return false;
    }

    // ------------------------------------------------------------------ capture

    public SKBitmap? Capture(PixelRect region)
    {
        if (_closed || region.Width <= 0 || region.Height <= 0) return null;
        var bitmap = new SKBitmap(new SKImageInfo(region.Width, region.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        bitmap.Erase(SKColors.Black);
        bool any = false;
        for (int i = 0; i < _monitors.Count; i++)
        {
            PixelRect b = _monitors[i].Bounds;
            int left = Math.Max(region.Left, b.Left), top = Math.Max(region.Top, b.Top);
            int right = Math.Min(region.Right, b.Right), bottom = Math.Min(region.Bottom, b.Bottom);
            if (right <= left || bottom <= top) continue;
            any |= _streams.Copy(i, new PixelRect(left - b.Left, top - b.Top, right - left, bottom - top), bitmap, left - region.Left, top - region.Top);
        }
        if (any)
        {
            bitmap.NotifyPixelsChanged();
            return bitmap;
        }
        bitmap.Dispose();
        return null;
    }

    // ------------------------------------------------------------------ clicks and keys

    private bool Send(Func<Task> action)
    {
        if (_closed || !CanControl) return false;
        try
        {
            return Task.Run(action).Wait(Limit);
        }
        catch (AggregateException ex) when (PortalSession.IsExpected(ex.GetBaseException()))
        {
            return false;
        }
    }

    public bool Click(PointerButton button, int clicks)
    {
        int code = button == PointerButton.Right ? RightButton : LeftButton;
        return Send(async () =>
        {
            for (int i = 0; i < clicks; i++)
            {
                await _portal.ButtonAsync(code, true).ConfigureAwait(false);
                await _portal.ButtonAsync(code, false).ConfigureAwait(false);
            }
        });
    }

    public bool PressKey(string keyId, int count)
    {
        // Every desktop with these portals closes windows with Alt+F4, unless the user changed that.
        if (keyId == "close window") return PressWith([Alt], F4);
        return X11.X11Desktop.Keys.TryGetValue(keyId, out (uint Keysym, bool Shift) key) && PressWith(key.Shift ? [Shift] : [], (int)key.Keysym, Math.Clamp(count, 1, 20));
    }

    internal bool PressWith(int[] modifiers, int key, int count = 1) => Send(async () =>
    {
        try
        {
            foreach (int m in modifiers) await _portal.KeyAsync(m, true).ConfigureAwait(false);
            for (int i = 0; i < count; i++)
            {
                await _portal.KeyAsync(key, true).ConfigureAwait(false);
                await _portal.KeyAsync(key, false).ConfigureAwait(false);
            }
        }
        finally
        {
            // A modifier that stays down would change every key the user presses afterwards.
            foreach (int m in modifiers) await _portal.KeyAsync(m, false).ConfigureAwait(false);
        }
    });

    public ForegroundWindow GetForegroundWindow()
    {
        using var limit = new CancellationTokenSource(Limit);
        try { return Task.Run(() => _activeWindow(limit.Token)).WaitAsync(Limit).GetAwaiter().GetResult(); }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { return new ForegroundWindow(string.Empty, true, false, false); }
    }

    public void Dispose()
    {
        _closed = true;
        _streams.Dispose();
        _portal.Dispose();
    }
}

/// <summary>Remembers the user's yes, so that the desktop asks only once. Useless to any other user or app.</summary>
internal sealed class PermissionFile(string path)
{
    public static PermissionFile Default()
    {
        string state = Environment.GetEnvironmentVariable("XDG_STATE_HOME") is { Length: > 0 } s && Path.IsPathRooted(s) ? s
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify), ".local", "state");
        return new PermissionFile(Path.Combine(state, "cursorsight", "screen-permission"));
    }

    public string Read()
    {
        try { return File.Exists(path) ? File.ReadAllText(path).Trim() : string.Empty; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return string.Empty; }
    }

    public void Write(string token)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Delete(path);
            if (token.Length == 0) return;
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var file = new StreamWriter(path, options);
            file.Write(token);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* The desktop asks again next time. */ }
    }
}
