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

namespace CursorSight.Platform.MacOS;

/// <summary>
/// First stage of macOS support: pointer position, screens and pointer moves through CoreGraphics. Everything else is
/// reported as not implemented. Coordinates are points, the unit every macOS pointer and accessibility call uses.
/// </summary>
public static class MacPlatform
{
    public static PlatformServices Create()
    {
        const string Next = "Not implemented on macOS yet.";
        var report = Enum.GetValues<Capability>().ToDictionary(c => c, _ => CapabilityStatus.Unavailable(Next));
        report[Capability.PointerTracking] = CapabilityStatus.Available;
        report[Capability.PointerControl] = CapabilityStatus.Limited("The pointer can be moved, but not clicked yet.");
        return new PlatformServices { Name = "macOS", Capabilities = new CapabilityReport(report), Pointer = new MacPointer() };
    }
}

internal sealed unsafe partial class MacPointer : IPointer
{
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    [StructLayout(LayoutKind.Sequential)] private struct CGPoint { public double X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct CGRect { public double X, Y, Width, Height; }

    public PixelPoint? GetPosition()
    {
        nint e = CGEventCreate(0);
        if (e == 0) return null;
        CGPoint p = CGEventGetLocation(e);
        CFRelease(e);
        return new PixelPoint((int)Math.Floor(p.X), (int)Math.Floor(p.Y));
    }

    public bool MoveTo(int x, int y) => CGWarpMouseCursorPosition(new CGPoint { X = x, Y = y }) == 0;

    public bool IsButtonDown() => CGEventSourceButtonState(0, 0) || CGEventSourceButtonState(0, 1);

    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        uint* ids = stackalloc uint[32];
        if (CGGetActiveDisplayList(32, ids, out uint count) != 0) return [];
        uint main = CGMainDisplayID();
        var result = new List<MonitorInfo>();
        for (int i = 0; i < count; i++)
        {
            CGRect r = CGDisplayBounds(ids[i]);
            result.Add(new MonitorInfo(new PixelRect((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height), ids[i] == main));
        }
        return result;
    }

    [LibraryImport(CoreGraphics)] private static partial nint CGEventCreate(nint source);
    [LibraryImport(CoreGraphics)] private static partial CGPoint CGEventGetLocation(nint e);
    [LibraryImport(CoreGraphics)] private static partial int CGWarpMouseCursorPosition(CGPoint p);
    [LibraryImport(CoreGraphics)] [return: MarshalAs(UnmanagedType.I1)] private static partial bool CGEventSourceButtonState(int state, uint button);
    [LibraryImport(CoreGraphics)] private static partial int CGGetActiveDisplayList(uint max, uint* ids, out uint count);
    [LibraryImport(CoreGraphics)] private static partial uint CGMainDisplayID();
    [LibraryImport(CoreGraphics)] private static partial CGRect CGDisplayBounds(uint id);
    [LibraryImport(CoreFoundation)] private static partial void CFRelease(nint o);
}
