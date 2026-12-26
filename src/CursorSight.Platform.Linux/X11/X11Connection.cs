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

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using static CursorSight.Platform.Linux.X11.Xlib;

namespace CursorSight.Platform.Linux.X11;

/// <summary>
/// One private connection to the X server. Xlib's default reaction to any X error is to end the process, so an error
/// handler is always installed; windows closing at the wrong moment make such errors routine.
/// </summary>
internal sealed unsafe class X11Connection : IDisposable
{
    private static volatile int s_lastError;
    private readonly Dictionary<string, nuint> _atoms = [];
    private bool _disposed;

    private X11Connection(nint display)
    {
        Display = display;
        Root = XDefaultRootWindow(display);
    }

    public nint Display { get; }
    public nuint Root { get; }

    /// <summary>Held around every use of the connection.</summary>
    public Lock Gate { get; } = new();

    public static X11Connection? TryOpen()
    {
        try
        {
            _ = XInitThreads();
            nint display = XOpenDisplay(null);
            if (display == 0) return null;
            InstallErrorHandler();
            return new X11Connection(display);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Installed again before risky requests, because the UI toolkit sets its own process-wide handler.</summary>
    private static void InstallErrorHandler() => _ = XSetErrorHandler(&OnError);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnError(nint display, XErrorEvent* e)
    {
        s_lastError = e->ErrorCode;
        return 0;
    }

    /// <summary>Runs requests and returns the X error they caused, or 0. Call with <see cref="Gate"/> held.</summary>
    public int Check(Action requests)
    {
        InstallErrorHandler();
        _ = XSync(Display, 0);
        s_lastError = 0;
        requests();
        _ = XSync(Display, 0);
        return s_lastError;
    }

    public nuint Atom(string name) => _atoms.TryGetValue(name, out nuint a) ? a : _atoms[name] = XInternAtom(Display, name, 0);

    /// <summary>Raw property bytes; 32-bit items arrive as 8-byte longs. Empty if missing.</summary>
    private byte[] Property(nuint window, string name)
    {
        if (XGetWindowProperty(Display, window, Atom(name), 0, 1024, 0, 0, out _, out int format, out nuint items, out _, out nint data) != 0 || data == 0) return [];
        try
        {
            int size = (int)items * (format == 32 ? sizeof(nint) : format / 8);
            return new ReadOnlySpan<byte>((void*)data, size).ToArray();
        }
        finally
        {
            _ = XFree(data);
        }
    }

    public nuint[] Longs(nuint window, string name) => MemoryMarshal.Cast<byte, nuint>(Property(window, name)).ToArray();

    public string Text(nuint window, string name) => Encoding.UTF8.GetString(Property(window, name)).TrimEnd('\0');

    public string Title(nuint window) => Text(window, "_NET_WM_NAME") is { Length: > 0 } t ? t : Text(window, "WM_NAME");

    public int Pid(nuint window) => Longs(window, "_NET_WM_PID") is [var pid, ..] ? (int)pid : 0;

    public PixelRect? Bounds(nuint window)
    {
        if (XGetGeometry(Display, window, out _, out _, out _, out uint w, out uint h, out _, out _) == 0) return null;
        return XTranslateCoordinates(Display, window, Root, 0, 0, out int x, out int y, out _) == 0 ? null : new PixelRect(x, y, (int)w, (int)h);
    }

    /// <summary>
    /// The application window under the pointer and its process, looking through window-manager frames. Click-through
    /// windows, such as CursorSight's own rulers, are skipped by the X server itself.
    /// </summary>
    public (nuint Window, int Pid, PixelRect Bounds)? WindowUnderPointer()
    {
        lock (Gate)
        {
            InstallErrorHandler();
            nuint current = Root, top = 0;
            for (int depth = 0; depth < 32; depth++)
            {
                if (XQueryPointer(Display, current, out _, out nuint child, out _, out _, out _, out _, out _) == 0 || child == 0) break;
                current = child;
                if (top == 0) top = child;
                if (Pid(child) is > 0 and int pid && Bounds(child) is PixelRect b) return (child, pid, b);
            }
            return top != 0 && Bounds(top) is PixelRect bounds ? (top, 0, bounds) : null;
        }
    }

    public void Dispose()
    {
        lock (Gate)
        {
            if (_disposed) return;
            _disposed = true;
            _ = XCloseDisplay(Display);
        }
    }
}
