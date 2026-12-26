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

namespace CursorSight.Platform.Linux.X11;

/// <summary>The few Xlib, XTest, RandR, Shape and XInput2 calls CursorSight needs. C "long" is nint on every 64-bit Linux.</summary>
internal static unsafe partial class Xlib
{
    private const string X11 = "libX11.so.6", Xtst = "libXtst.so.6", Xrandr = "libXrandr.so.2", Xext = "libXext.so.6", Xi = "libXi.so.6";

    public const int KeyPress = 2, GenericEvent = 35, ClientMessage = 33;
    public const uint ShiftMask = 1, LockMask = 2, ControlMask = 4, Mod1Mask = 8, Mod2Mask = 16;
    public const int XI_RawMotion = 17;

    [StructLayout(LayoutKind.Sequential)]
    public struct XRRMonitorInfo
    {
        public nint Name;
        public int Primary, Automatic, NOutput, X, Y, Width, Height, MWidth, MHeight;
        public nint Outputs;
    }

    /// <summary>The start of XImage: enough to read pixels.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct XImage
    {
        public int Width, Height, XOffset, Format;
        public nint Data;
        public int ByteOrder, BitmapUnit, BitmapBitOrder, BitmapPad, Depth, BytesPerLine, BitsPerPixel;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XErrorEvent
    {
        public int Type;
        public nint Display;
        public nuint ResourceId, Serial;
        public byte ErrorCode, RequestCode, MinorCode;
    }

    /// <summary>XEvent is a union of 24 longs.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 192)]
    public struct XEvent
    {
        [FieldOffset(0)] public int Type;
        // XKeyEvent
        [FieldOffset(80)] public uint KeyState;
        [FieldOffset(84)] public uint KeyCode;
        // XGenericEventCookie
        [FieldOffset(32)] public int CookieExtension;
        [FieldOffset(36)] public int CookieEvType;
        [FieldOffset(48)] public nint CookieData;
        // XClientMessageEvent
        [FieldOffset(32)] public nuint ClientWindow;
        [FieldOffset(40)] public nuint ClientMessageType;
        [FieldOffset(48)] public int ClientFormat;
        [FieldOffset(56)] public nint ClientData0;
        [FieldOffset(64)] public nint ClientData1;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XIEventMask
    {
        public int DeviceId, MaskLen;
        public byte* Mask;
    }

    /// <summary>XIRawEvent up to its valuators.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct XIRawEvent
    {
        public int Type;
        public nuint Serial;
        public int SendEvent;
        public nint Display;
        public int Extension, EvType;
        public nuint Time;
        public int DeviceId, SourceId, Detail, Flags;
        public int MaskLen;
        public byte* Mask;
        public double* Values;
        public double* RawValues;
    }

    [LibraryImport(X11)] public static partial int XInitThreads();
    [LibraryImport(X11, StringMarshalling = StringMarshalling.Utf8)] public static partial nint XOpenDisplay(string? name);
    [LibraryImport(X11)] public static partial int XCloseDisplay(nint d);
    [LibraryImport(X11)] public static partial nuint XDefaultRootWindow(nint d);
    [LibraryImport(X11)] public static partial int XConnectionNumber(nint d);
    [LibraryImport(X11)] public static partial int XSync(nint d, int discard);
    [LibraryImport(X11)] public static partial int XFlush(nint d);
    [LibraryImport(X11)] public static partial int XPending(nint d);
    [LibraryImport(X11)] public static partial int XNextEvent(nint d, XEvent* e);
    [LibraryImport(X11)] public static partial int XGetEventData(nint d, XEvent* cookie);
    [LibraryImport(X11)] public static partial void XFreeEventData(nint d, XEvent* cookie);
    [LibraryImport(X11)] public static partial delegate* unmanaged[Cdecl]<nint, XErrorEvent*, int> XSetErrorHandler(delegate* unmanaged[Cdecl]<nint, XErrorEvent*, int> handler);
    [LibraryImport(X11)] public static partial int XFree(nint p);
    [LibraryImport(X11, StringMarshalling = StringMarshalling.Utf8)] public static partial nuint XInternAtom(nint d, string name, int onlyIfExists);
    [LibraryImport(X11)] public static partial int XQueryPointer(nint d, nuint w, out nuint root, out nuint child, out int rootX, out int rootY, out int winX, out int winY, out uint mask);
    [LibraryImport(X11)] public static partial int XWarpPointer(nint d, nuint src, nuint dest, int sx, int sy, uint sw, uint sh, int dx, int dy);
    [LibraryImport(X11)] public static partial int XTranslateCoordinates(nint d, nuint src, nuint dest, int sx, int sy, out int dx, out int dy, out nuint child);
    [LibraryImport(X11)] public static partial int XGetGeometry(nint d, nuint w, out nuint root, out int x, out int y, out uint width, out uint height, out uint border, out uint depth);
    [LibraryImport(X11)] public static partial XImage* XGetImage(nint d, nuint w, int x, int y, uint width, uint height, nuint planes, int format);
    [LibraryImport(X11)] public static partial int XDestroyImage(XImage* image);
    [LibraryImport(X11)] public static partial int XGetWindowProperty(nint d, nuint w, nuint property, nint offset, nint length, int delete, nuint type, out nuint actualType, out int format, out nuint items, out nuint bytesAfter, out nint data);
    [LibraryImport(X11)] public static partial int XSendEvent(nint d, nuint w, int propagate, nint mask, XEvent* e);
    [LibraryImport(X11)] public static partial nuint XGetSelectionOwner(nint d, nuint selection);
    [LibraryImport(X11)] public static partial int XMoveResizeWindow(nint d, nuint w, int x, int y, uint width, uint height);
    [LibraryImport(X11)] public static partial int XRaiseWindow(nint d, nuint w);
    [LibraryImport(X11)] public static partial byte XKeysymToKeycode(nint d, nuint keysym);
    [LibraryImport(X11)] public static partial int XGrabKey(nint d, int keycode, uint modifiers, nuint w, int ownerEvents, int pointerMode, int keyboardMode);
    [LibraryImport(X11)] public static partial int XUngrabKey(nint d, int keycode, uint modifiers, nuint w);
    [LibraryImport(X11, StringMarshalling = StringMarshalling.Utf8)] public static partial int XQueryExtension(nint d, string name, out int opcode, out int firstEvent, out int firstError);
    [LibraryImport(X11, StringMarshalling = StringMarshalling.Utf8)] public static partial nint XGetDefault(nint d, string program, string option);

    [LibraryImport(Xtst)] public static partial int XTestFakeButtonEvent(nint d, uint button, int press, nuint delay);
    [LibraryImport(Xtst)] public static partial int XTestFakeKeyEvent(nint d, uint keycode, int press, nuint delay);
    [LibraryImport(Xrandr)] public static partial XRRMonitorInfo* XRRGetMonitors(nint d, nuint w, int active, out int count);
    [LibraryImport(Xrandr)] public static partial void XRRFreeMonitors(XRRMonitorInfo* m);
    [LibraryImport(Xext)] public static partial void XShapeCombineRectangles(nint d, nuint w, int kind, int x, int y, nint rects, int count, int op, int ordering);
    [LibraryImport(Xi)] public static partial int XIQueryVersion(nint d, ref int major, ref int minor);
    [LibraryImport(Xi)] public static partial int XISelectEvents(nint d, nuint w, XIEventMask* masks, int count);

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd { public int Fd; public short Events, REvents; }
    [LibraryImport("libc", SetLastError = true)] public static partial int poll(PollFd* fds, nuint count, int timeoutMs);
}
