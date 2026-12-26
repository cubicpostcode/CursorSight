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

using System.Runtime.InteropServices;
using CursorSight.Core.Platform;
using SkiaSharp;
using static CursorSight.Platform.Windows.Win32;

namespace CursorSight.Platform.Windows;

/// <summary>Pointer, screens, capture, clicks, keys and overlay placement. All coordinates are physical pixels.</summary>
internal sealed unsafe class WindowsDesktop : IPointer, IScreenCapture, IInputController, IOverlayHost
{
    private const ushort Shift = 0x10, Alt = 0x12;
    private static readonly Dictionary<string, (ushort Key, ushort Modifier)> Keys = new()
    {
        ["tab"] = (0x09, 0), ["shift tab"] = (0x09, Shift), ["enter"] = (0x0D, 0), ["escape"] = (0x1B, 0), ["space"] = (0x20, 0),
        ["page up"] = (0x21, 0), ["page down"] = (0x22, 0), ["end"] = (0x23, 0), ["home"] = (0x24, 0), ["left"] = (0x25, 0),
        ["up"] = (0x26, 0), ["right"] = (0x27, 0), ["down"] = (0x28, 0), ["delete"] = (0x2E, 0), ["backspace"] = (0x08, 0),
        ["close window"] = (0x73, Alt)
    };

    /// <summary>The ruler window, which inspection must look through.</summary>
    public nint OverlayWindow { get; private set; }

    // ------------------------------------------------------------------ pointer and screens

    public PixelPoint? GetPosition() => GetCursorPos(out POINT p) ? new PixelPoint(p.X, p.Y) : null;
    public bool MoveTo(int x, int y) => SetCursorPos(x, y);
    public bool IsButtonDown() => (GetAsyncKeyState(1) & 0x8000) != 0 || (GetAsyncKeyState(2) & 0x8000) != 0 || (GetAsyncKeyState(4) & 0x8000) != 0;

    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        var handles = new List<nint>();
        var pin = GCHandle.Alloc(handles);
        try { EnumDisplayMonitors(0, 0, &OnMonitor, GCHandle.ToIntPtr(pin)); }
        finally { pin.Free(); }

        var result = new List<MonitorInfo>(handles.Count);
        foreach (nint h in handles)
        {
            var info = new MONITORINFO { Size = sizeof(MONITORINFO) };
            if (!GetMonitorInfo(h, ref info)) continue;
            double scale = GetDpiForMonitor(h, 0, out uint dpi, out _) == 0 && dpi >= 48 ? dpi / 96.0 : 1.0;
            RECT r = info.Monitor;
            result.Add(new MonitorInfo(new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), (info.Flags & 1) != 0, scale));
        }
        return result;
    }

    [UnmanagedCallersOnly]
    private static int OnMonitor(nint monitor, nint dc, RECT* r, nint data)
    {
        ((List<nint>)GCHandle.FromIntPtr(data).Target!).Add(monitor);
        return 1;
    }

    // ------------------------------------------------------------------ capture

    public SKBitmap? Capture(PixelRect region)
    {
        if (region.Width <= 0 || region.Height <= 0) return null;
        nint screen = GetDC(0);
        if (screen == 0) return null;
        nint memory = 0, dib = 0, old = 0;
        try
        {
            memory = CreateCompatibleDC(screen);
            // Negative height: rows from top to bottom, as Skia expects.
            var header = new BITMAPINFOHEADER { Size = (uint)sizeof(BITMAPINFOHEADER), Width = region.Width, Height = -region.Height, Planes = 1, BitCount = 32 };
            dib = CreateDIBSection(memory, &header, 0, out nint bits, 0, 0);
            if (memory == 0 || dib == 0) return null;
            old = SelectObject(memory, dib);
            // Fails on secure screens (sign-in, UAC) and while the session is locked.
            if (!BitBlt(memory, 0, 0, region.Width, region.Height, screen, region.Left, region.Top, 0x00CC0020)) return null;

            var bitmap = new SKBitmap(new SKImageInfo(region.Width, region.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
            var from = new ReadOnlySpan<uint>((void*)bits, region.Width * region.Height);
            for (int row = 0; row < region.Height; row++)
            {
                var to = new Span<uint>((byte*)bitmap.GetPixels() + (long)row * bitmap.RowBytes, region.Width);
                // GDI leaves the alpha channel undefined.
                for (int i = 0; i < to.Length; i++) to[i] = from[row * region.Width + i] | 0xFF000000;
            }
            bitmap.NotifyPixelsChanged();
            return bitmap;
        }
        finally
        {
            if (old != 0) SelectObject(memory, old);
            if (dib != 0) DeleteObject(dib);
            if (memory != 0) DeleteDC(memory);
            _ = ReleaseDC(0, screen);
        }
    }

    // ------------------------------------------------------------------ clicks and keys

    private static bool Send(List<INPUT> inputs)
    {
        fixed (INPUT* p = CollectionsMarshal.AsSpan(inputs)) return SendInput((uint)inputs.Count, p, sizeof(INPUT)) == inputs.Count;
    }

    public bool Click(PointerButton button, int clicks)
    {
        (uint down, uint up) = button == PointerButton.Right ? (0x0008u, 0x0010u) : (0x0002u, 0x0004u);
        var inputs = new List<INPUT>();
        for (int i = 0; i < clicks; i++)
        {
            inputs.Add(new INPUT { U = { Mouse = { Flags = down } } });
            inputs.Add(new INPUT { U = { Mouse = { Flags = up } } });
        }
        return Send(inputs);
    }

    public bool PressKey(string keyId, int count)
    {
        if (!Keys.TryGetValue(keyId, out (ushort Key, ushort Modifier) key)) return false;
        var inputs = new List<INPUT>();
        for (int i = 0; i < Math.Clamp(count, 1, 20); i++)
        {
            if (key.Modifier != 0) inputs.Add(KeyInput(key.Modifier, up: false));
            inputs.Add(KeyInput(key.Key, up: false));
            inputs.Add(KeyInput(key.Key, up: true));
            if (key.Modifier != 0) inputs.Add(KeyInput(key.Modifier, up: true));
        }
        return Send(inputs);
    }

    private static INPUT KeyInput(ushort vk, bool up)
    {
        bool extended = vk is >= 0x21 and <= 0x28 or 0x2D or 0x2E;
        return new INPUT { Type = 1, U = { Key = new KEYBDINPUT { Vk = vk, Scan = (ushort)MapVirtualKey(vk, 0), Flags = (extended ? 1u : 0) | (up ? 2u : 0) } } };
    }

    public ForegroundWindow GetForegroundWindow()
    {
        nint hwnd = Win32.GetForegroundWindow();
        if (hwnd == 0) return new ForegroundWindow(string.Empty, false, false, false);
        char* text = stackalloc char[512];
        string cls = new(text, 0, GetClassName(hwnd, text, 256));
        string title = new(text, 0, GetWindowText(hwnd, text, 512));
        _ = GetWindowThreadProcessId(hwnd, out uint pid);
        bool own = pid == (uint)Environment.ProcessId;
        return new ForegroundWindow(title.Trim(), own || !IsElevatedBeyondUs(pid),
            cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd", own);
    }

    /// <summary>Windows drops input sent to a window that runs as administrator when CursorSight does not.</summary>
    private static bool IsElevatedBeyondUs(uint pid)
    {
        if (pid == 0) return true;
        nint process = OpenProcess(0x1000, 0, pid);
        if (process == 0) return false;
        try
        {
            if (!OpenProcessToken(process, 8, out nint token))
            {
                // Being refused the token is what an elevated process looks like from a normal one.
                return Marshal.GetLastPInvokeError() == 5 && !Environment.IsPrivilegedProcess;
            }
            bool elevated = GetTokenInformation(token, 20, out int value, sizeof(int), out _) && value != 0;
            CloseHandle(token);
            return elevated && !Environment.IsPrivilegedProcess;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    // ------------------------------------------------------------------ overlay

    public bool CanHideFromCapture => true;

    public void MakeClickThrough(nint window, bool hideFromCapture)
    {
        OverlayWindow = window;
        const int ExStyle = -20;
        const long TransparentToolWindowLayeredNoActivate = 0x20 | 0x80 | 0x80000 | 0x08000000;
        SetWindowLongPtr(window, ExStyle, (nint)(GetWindowLongPtr(window, ExStyle) | TransparentToolWindowLayeredNoActivate));
        SetWindowDisplayAffinity(window, hideFromCapture ? 0x11u : 0u);
    }

    public void Place(nint window, PixelRect b) => SetWindowPos(window, -1, b.Left, b.Top, b.Width, b.Height, 0x0010 | 0x0200);
}
