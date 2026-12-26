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

namespace CursorSight.Platform.Windows;

internal static unsafe partial class Win32
{
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public int Size; public RECT Monitor, Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int Dx, Dy; public uint Data, Flags, Time; public nint Extra; }
    [StructLayout(LayoutKind.Sequential)] public struct KEYBDINPUT { public ushort Vk, Scan; public uint Flags, Time; public nint Extra; }
    [StructLayout(LayoutKind.Explicit)] public struct InputUnion { [FieldOffset(0)] public MOUSEINPUT Mouse; [FieldOffset(0)] public KEYBDINPUT Key; }
    [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint Type; public InputUnion U; }
    [StructLayout(LayoutKind.Sequential)] public struct MSG { public nint Hwnd; public uint Message; public nint WParam, LParam; public uint Time; public POINT Pt; public uint Private; }
    [StructLayout(LayoutKind.Sequential)] public struct RAWINPUTDEVICE { public ushort UsagePage, Usage; public uint Flags; public nint Target; }
    [StructLayout(LayoutKind.Sequential)] public struct RAWINPUTHEADER { public uint Type, Size; public nint Device, WParam; }
    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER { public uint Size; public int Width, Height; public ushort Planes, BitCount; public uint Compression, SizeImage; public int XPels, YPels; public uint ClrUsed, ClrImportant; }

    private const string User = "user32.dll", Gdi = "gdi32.dll", Kernel = "kernel32.dll", Advapi = "advapi32.dll";

    [LibraryImport(User)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetCursorPos(out POINT p);
    [LibraryImport(User)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetCursorPos(int x, int y);
    [LibraryImport(User)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool EnumDisplayMonitors(nint hdc, nint clip, delegate* unmanaged<nint, nint, RECT*, nint, int> callback, nint data);
    [LibraryImport(User, EntryPoint = "GetMonitorInfoW")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetMonitorInfo(nint monitor, ref MONITORINFO info);
    [LibraryImport("shcore.dll")] public static partial int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);
    [LibraryImport(User)] public static partial short GetAsyncKeyState(int vk);
    [LibraryImport(User)] public static partial uint SendInput(uint count, INPUT* inputs, int size);
    [LibraryImport(User, EntryPoint = "MapVirtualKeyW")] public static partial uint MapVirtualKey(uint code, uint type);

    [LibraryImport(User)] public static partial nint GetDC(nint hwnd);
    [LibraryImport(User)] public static partial int ReleaseDC(nint hwnd, nint dc);
    [LibraryImport(Gdi)] public static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport(Gdi)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool DeleteDC(nint dc);
    [LibraryImport(Gdi)] public static partial nint CreateDIBSection(nint dc, BITMAPINFOHEADER* info, uint usage, out nint bits, nint section, uint offset);
    [LibraryImport(Gdi)] public static partial nint SelectObject(nint dc, nint o);
    [LibraryImport(Gdi)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool DeleteObject(nint o);
    [LibraryImport(Gdi)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool BitBlt(nint dst, int x, int y, int w, int h, nint src, int sx, int sy, uint rop);

    [LibraryImport(User)] public static partial nint GetForegroundWindow();
    [LibraryImport(User, EntryPoint = "GetClassNameW")] public static partial int GetClassName(nint hwnd, char* text, int max);
    [LibraryImport(User, EntryPoint = "GetWindowTextW")] public static partial int GetWindowText(nint hwnd, char* text, int max);
    [LibraryImport(User)] public static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [LibraryImport(Kernel, SetLastError = true)] public static partial nint OpenProcess(uint access, int inherit, uint pid);
    [LibraryImport(Kernel)] public static partial nint GetCurrentProcess();
    [LibraryImport(Kernel)] private static partial int GetCurrentPackageFullName(ref uint length, char* name);

    /// <summary>True in an app installed from the Store or another MSIX package.</summary>
    public static bool HasPackageIdentity()
    {
        const int NoPackage = 15700;
        uint length = 0;
        return GetCurrentPackageFullName(ref length, null) != NoPackage;
    }
    [LibraryImport(Advapi, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool OpenProcessToken(nint process, uint access, out nint token);
    [LibraryImport(Advapi)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetTokenInformation(nint token, int kind, out int value, int size, out int needed);
    [LibraryImport(Kernel)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool CloseHandle(nint h);
    [LibraryImport(User, EntryPoint = "SystemParametersInfoW")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SystemParametersInfo(uint action, uint param, out int value, uint ini);

    [LibraryImport(User, EntryPoint = "GetWindowLongPtrW")] public static partial nint GetWindowLongPtr(nint hwnd, int index);
    [LibraryImport(User, EntryPoint = "SetWindowLongPtrW")] public static partial nint SetWindowLongPtr(nint hwnd, int index, nint value);
    [LibraryImport(User)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetWindowDisplayAffinity(nint hwnd, uint affinity);
    [LibraryImport(User)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);

    [LibraryImport(User, EntryPoint = "CreateWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint CreateWindowEx(uint exStyle, string cls, string? name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [LibraryImport(User)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool DestroyWindow(nint hwnd);
    [LibraryImport(User, EntryPoint = "GetMessageW")] public static partial int GetMessage(out MSG msg, nint hwnd, uint min, uint max);
    [LibraryImport(User, EntryPoint = "DispatchMessageW")] public static partial nint DispatchMessage(in MSG msg);
    [LibraryImport(User, EntryPoint = "PostMessageW")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool PostMessage(nint hwnd, uint msg, nint w, nint l);
    [LibraryImport(User)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint vk);
    [LibraryImport(User)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool UnregisterHotKey(nint hwnd, int id);
    [LibraryImport(User)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool RegisterRawInputDevices(RAWINPUTDEVICE* devices, uint count, uint size);
    [LibraryImport(User)] public static partial uint GetRawInputData(nint raw, uint command, void* data, ref uint size, uint headerSize);

    [LibraryImport("winmm.dll", EntryPoint = "PlaySoundW")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool PlaySound(nint sound, nint module, uint flags);
}
