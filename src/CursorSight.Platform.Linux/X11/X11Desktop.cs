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
using System.Runtime.InteropServices;
using CursorSight.Core.Platform;
using CursorSight.Core.Settings;
using SkiaSharp;
using static CursorSight.Platform.Linux.X11.Xlib;

namespace CursorSight.Platform.Linux.X11;

/// <summary>Pointer, screens, screen capture, clicks, keys and overlay placement on an X11 session.</summary>
internal sealed unsafe class X11Desktop(X11Connection x) : IPointer, IScreenCapture, IInputController, IOverlayHost, IDisposable
{
    internal static readonly Dictionary<string, (uint Keysym, bool Shift)> Keys = new()
    {
        ["tab"] = (0xFF09, false), ["shift tab"] = (0xFF09, true), ["enter"] = (0xFF0D, false), ["escape"] = (0xFF1B, false),
        ["space"] = (0x20, false), ["page up"] = (0xFF55, false), ["page down"] = (0xFF56, false), ["end"] = (0xFF57, false),
        ["home"] = (0xFF50, false), ["left"] = (0xFF51, false), ["up"] = (0xFF52, false), ["right"] = (0xFF53, false),
        ["down"] = (0xFF54, false), ["delete"] = (0xFFFF, false), ["backspace"] = (0xFF08, false)
    };

    private IReadOnlyList<MonitorInfo> _monitors = [];
    private long _monitorsAt = long.MinValue / 2;

    // ------------------------------------------------------------------ pointer and screens

    private bool Query(out int px, out int py, out uint mask) =>
        XQueryPointer(x.Display, x.Root, out _, out _, out px, out py, out _, out _, out mask) != 0;

    public PixelPoint? GetPosition()
    {
        lock (x.Gate) return Query(out int px, out int py, out _) ? new PixelPoint(px, py) : null;
    }

    public bool MoveTo(int px, int py)
    {
        lock (x.Gate) return x.Check(() => XWarpPointer(x.Display, 0, x.Root, 0, 0, 0, 0, px, py)) == 0;
    }

    public bool IsButtonDown()
    {
        lock (x.Gate) return Query(out _, out _, out uint mask) && (mask & 0x700) != 0;
    }

    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        lock (x.Gate)
        {
            // Asked on every poll; screens change rarely, so ask the server at most once a second.
            long now = Environment.TickCount64;
            if (now - _monitorsAt < 1000 && _monitors.Count > 0) return _monitors;
            _monitorsAt = now;

            // Desktops publish their scaling as Xft.dpi (96 = 100%); X11 has no scaling per screen.
            double scale = Marshal.PtrToStringUTF8(XGetDefault(x.Display, "Xft", "dpi")) is { } dpi &&
                           double.TryParse(dpi, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d >= 48 ? d / 96.0 : 1.0;
            var found = new List<MonitorInfo>();
            XRRMonitorInfo* m = XRRGetMonitors(x.Display, x.Root, 1, out int count);
            if (m != null)
            {
                for (int i = 0; i < count; i++) found.Add(new MonitorInfo(new PixelRect(m[i].X, m[i].Y, m[i].Width, m[i].Height), m[i].Primary != 0, scale));
                XRRFreeMonitors(m);
            }
            if (found.Count == 0 && x.Bounds(x.Root) is PixelRect root) found.Add(new MonitorInfo(root, true, scale));
            return _monitors = found;
        }
    }

    // ------------------------------------------------------------------ capture

    public SKBitmap? Capture(PixelRect region)
    {
        lock (x.Gate)
        {
            // Asking for pixels outside the desktop is an X error, so stay inside it.
            if (x.Bounds(x.Root) is not PixelRect root || region.Left < 0 || region.Top < 0 || region.Right > root.Width || region.Bottom > root.Height) return null;
            XImage* image = null;
            int error = x.Check(() => image = XGetImage(x.Display, x.Root, region.Left, region.Top, (uint)region.Width, (uint)region.Height, nuint.MaxValue, 2));
            if (image == null) return null;
            try
            {
                if (error != 0 || image->BitsPerPixel != 32 || image->ByteOrder != 0) return null;
                var bitmap = new SKBitmap(new SKImageInfo(region.Width, region.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
                byte* target = (byte*)bitmap.GetPixels();
                for (int row = 0; row < region.Height; row++)
                {
                    var from = new ReadOnlySpan<uint>((byte*)image->Data + (long)row * image->BytesPerLine, region.Width);
                    var to = new Span<uint>(target + (long)row * bitmap.RowBytes, region.Width);
                    for (int i = 0; i < from.Length; i++) to[i] = from[i] | 0xFF000000;
                }
                bitmap.NotifyPixelsChanged();
                return bitmap;
            }
            finally
            {
                _ = XDestroyImage(image);
            }
        }
    }

    // ------------------------------------------------------------------ clicks and keys

    public bool Click(PointerButton button, int clicks)
    {
        uint b = button == PointerButton.Right ? 3u : 1u;
        lock (x.Gate)
        {
            return x.Check(() =>
            {
                for (int i = 0; i < clicks; i++)
                {
                    _ = XTestFakeButtonEvent(x.Display, b, 1, 0);
                    _ = XTestFakeButtonEvent(x.Display, b, 0, 0);
                }
            }) == 0;
        }
    }

    public bool PressKey(string keyId, int count)
    {
        if (keyId == "close window") return CloseActiveWindow();
        if (!Keys.TryGetValue(keyId, out (uint Keysym, bool Shift) key)) return false;
        lock (x.Gate)
        {
            uint code = XKeysymToKeycode(x.Display, key.Keysym), shift = XKeysymToKeycode(x.Display, 0xFFE1);
            if (code == 0) return false;
            return x.Check(() =>
            {
                for (int i = 0; i < Math.Clamp(count, 1, 20); i++)
                {
                    if (key.Shift) _ = XTestFakeKeyEvent(x.Display, shift, 1, 0);
                    _ = XTestFakeKeyEvent(x.Display, code, 1, 0);
                    _ = XTestFakeKeyEvent(x.Display, code, 0, 0);
                    if (key.Shift) _ = XTestFakeKeyEvent(x.Display, shift, 0, 0);
                }
            }) == 0;
        }
    }

    private nuint ActiveWindow() => x.Longs(x.Root, "_NET_ACTIVE_WINDOW") is [var w, ..] ? w : 0;

    public ForegroundWindow GetForegroundWindow()
    {
        lock (x.Gate)
        {
            nuint w = ActiveWindow();
            // No active window means the desktop itself; keys still go wherever the desktop sends them.
            if (w == 0) return new ForegroundWindow(string.Empty, true, true, false);
            nuint[] types = x.Longs(w, "_NET_WM_WINDOW_TYPE");
            bool desktop = types.Contains(x.Atom("_NET_WM_WINDOW_TYPE_DESKTOP")) || types.Contains(x.Atom("_NET_WM_WINDOW_TYPE_DOCK"));
            return new ForegroundWindow(x.Title(w), true, desktop, x.Pid(w) == Environment.ProcessId);
        }
    }

    /// <summary>Asks the window manager to close the window, which works whatever its keyboard shortcuts are.</summary>
    private bool CloseActiveWindow()
    {
        lock (x.Gate)
        {
            nuint w = ActiveWindow();
            if (w == 0) return false;
            var e = new XEvent
            {
                Type = ClientMessage, ClientWindow = w, ClientMessageType = x.Atom("_NET_CLOSE_WINDOW"), ClientFormat = 32, ClientData0 = 0, ClientData1 = 2
            };
            XEvent* p = &e;
            const nint SubstructureNotifyAndRedirect = (1 << 19) | (1 << 20);
            return x.Check(() => _ = XSendEvent(x.Display, x.Root, 0, SubstructureNotifyAndRedirect, p)) == 0;
        }
    }

    // ------------------------------------------------------------------ overlay

    public bool CanHideFromCapture => false;

    /// <summary>
    /// Without a compositor a "transparent" window is solid black and would hide the whole screen. A compositor owns this
    /// selection for as long as it runs.
    /// </summary>
    public bool CanShowOverlay
    {
        get { lock (x.Gate) return XGetSelectionOwner(x.Display, x.Atom("_NET_WM_CM_S0")) != 0; }
    }

    public void MakeClickThrough(nint window, bool hideFromCapture)
    {
        // An empty input region lets every click and pointer query pass through to the window below.
        lock (x.Gate) _ = x.Check(() => XShapeCombineRectangles(x.Display, (nuint)window, 2, 0, 0, 0, 0, 0, 0));
    }

    public void Place(nint window, PixelRect b)
    {
        lock (x.Gate)
        {
            _ = x.Check(() =>
            {
                _ = XMoveResizeWindow(x.Display, (nuint)window, b.Left, b.Top, (uint)b.Width, (uint)b.Height);
                _ = XRaiseWindow(x.Display, (nuint)window);
            });
        }
    }

    public void Dispose() => x.Dispose();
}
