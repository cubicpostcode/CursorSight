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
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace CursorSight.Services
{
    /// <summary>Cursor position in physical pixels plus the monitor it is on and its normalized coordinates.</summary>
    public readonly record struct CursorSnapshot(
        int X,
        int Y,
        int MonitorLeft,
        int MonitorTop,
        int MonitorWidth,
        int MonitorHeight,
        int XPercent,
        int YPercent)
    {
        public bool IsSameMonitor(in CursorSnapshot other) =>
            MonitorLeft == other.MonitorLeft && MonitorTop == other.MonitorTop &&
            MonitorWidth == other.MonitorWidth && MonitorHeight == other.MonitorHeight;
    }

    /// <summary>A connected screen in physical pixels, with its position-based spoken name and reading-order index.</summary>
    public readonly record struct ScreenInfo(int Left, int Top, int Width, int Height, bool IsPrimary, string Name, int Index);

    /// <summary>A captured square of the screen around the cursor. Owns (and disposes) its bitmap.</summary>
    public sealed class ScreenCrop : IDisposable
    {
        public ScreenCrop(SKBitmap bitmap, int cursorX, int cursorY)
        {
            Bitmap = bitmap;
            CursorX = cursorX;
            CursorY = cursorY;
        }

        public SKBitmap Bitmap { get; }

        /// <summary>Cursor X relative to the crop's left edge.</summary>
        public int CursorX { get; }

        /// <summary>Cursor Y relative to the crop's top edge.</summary>
        public int CursorY { get; }

        public void Dispose() => Bitmap.Dispose();
    }

    /// <summary>
    /// DPI-aware (per-monitor v2, physical pixel) cursor/monitor queries, GDI screen capture converted to SkiaSharp,
    /// SkiaSharp cropping, a fast luminance-grid hash for skipping unchanged frames, and pointer control for voice mode.
    /// </summary>
    public sealed class ScreenCaptureService
    {
        public const int HashGridSize = 16;

        /// <summary>Returns the current cursor snapshot, or null if the cursor position cannot be read (e.g. secure desktop).</summary>
        public CursorSnapshot? GetSnapshot()
        {
            if (!NativeMethods.GetCursorPos(out NativeMethods.POINT pt)) return null;
            return CreateSnapshot(pt.X, pt.Y);
        }

        /// <summary>Builds a snapshot for an arbitrary physical-pixel point using the monitor that contains it.</summary>
        public static CursorSnapshot? CreateSnapshot(int x, int y)
        {
            IntPtr monitor = NativeMethods.MonitorFromPoint(new NativeMethods.POINT { X = x, Y = y }, NativeMethods.MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero) return null;

            var info = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            if (!NativeMethods.GetMonitorInfo(monitor, ref info)) return null;

            int left = info.rcMonitor.Left;
            int top = info.rcMonitor.Top;
            int width = Math.Max(1, info.rcMonitor.Right - info.rcMonitor.Left);
            int height = Math.Max(1, info.rcMonitor.Bottom - info.rcMonitor.Top);

            double monitorWidth = width;
            double monitorHeight = height;
            int xPercent = Math.Clamp((int)Math.Round((x - left) / monitorWidth * 100.0), 0, 100);
            int yPercent = Math.Clamp((int)Math.Round((1.0 - (y - top) / monitorHeight) * 100.0), 0, 100);

            return new CursorSnapshot(x, y, left, top, width, height, xPercent, yPercent);
        }

        /// <summary>
        /// Captures a <paramref name="boxSize"/> square centered on the cursor, shifted (not shrunk) to stay inside the
        /// cursor's monitor. Returns null if capture fails (e.g. secure desktop or locked session).
        /// </summary>
        public ScreenCrop? CaptureAroundCursor(in CursorSnapshot snap, int boxSize)
        {
            int size = Math.Max(16, Math.Min(boxSize, Math.Min(snap.MonitorWidth, snap.MonitorHeight)));
            int left = Math.Clamp(snap.X - size / 2, snap.MonitorLeft, snap.MonitorLeft + snap.MonitorWidth - size);
            int top = Math.Clamp(snap.Y - size / 2, snap.MonitorTop, snap.MonitorTop + snap.MonitorHeight - size);

            SKBitmap? bitmap = CaptureRegion(left, top, size, size);
            if (bitmap == null) return null;
            return new ScreenCrop(bitmap, snap.X - left, snap.Y - top);
        }

        /// <summary>Captures a screen region via GDI and copies it into an opaque BGRA SKBitmap.</summary>
        public static SKBitmap? CaptureRegion(int left, int top, int width, int height)
        {
            if (width <= 0 || height <= 0) return null;

            SKBitmap? result = null;
            try
            {
                using var gdiBitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(gdiBitmap))
                {
                    g.CopyFromScreen(left, top, 0, 0, new System.Drawing.Size(width, height), CopyPixelOperation.SourceCopy);
                }

                result = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
                BitmapData data = gdiBitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    int srcStride = data.Stride;
                    int dstStride = result.RowBytes;
                    int rowBytes = width * 4;
                    IntPtr dst = result.GetPixels();
                    unsafe
                    {
                        byte* srcBase = (byte*)data.Scan0;
                        byte* dstBase = (byte*)dst;
                        for (int row = 0; row < height; row++)
                        {
                            byte* srcRow = srcBase + (long)row * srcStride;
                            byte* dstRow = dstBase + (long)row * dstStride;
                            Buffer.MemoryCopy(srcRow, dstRow, dstStride, rowBytes);
                            // Force opaque alpha; GDI leaves the alpha channel undefined on some drivers.
                            for (int i = 3; i < rowBytes; i += 4) dstRow[i] = 255;
                        }
                    }
                }
                finally
                {
                    gdiBitmap.UnlockBits(data);
                }

                result.NotifyPixelsChanged();
                SKBitmap ok = result;
                result = null;
                return ok;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or ArgumentException or ExternalException or InvalidOperationException)
            {
                return null;
            }
            finally
            {
                result?.Dispose();
            }
        }

        /// <summary>Returns a new bitmap containing the given subset of <paramref name="source"/> (clamped to its bounds).</summary>
        public static SKBitmap? Crop(SKBitmap source, SKRectI region)
        {
            var bounds = new SKRectI(0, 0, source.Width, source.Height);
            SKRectI clamped = SKRectI.Intersect(bounds, region);
            if (clamped.Width <= 0 || clamped.Height <= 0) return null;

            using var subset = new SKBitmap();
            if (!source.ExtractSubset(subset, clamped)) return null;
            return subset.Copy();
        }

        /// <summary>Crops a square of <paramref name="size"/> centered on (cx, cy).</summary>
        public static SKBitmap? CropCentered(SKBitmap source, int cx, int cy, int size)
        {
            int half = Math.Max(1, size / 2);
            return Crop(source, new SKRectI(cx - half, cy - half, cx + half, cy + half));
        }

        /// <summary>Computes a 16Ã—16 grayscale luminance grid used as a fast perceptual frame hash.</summary>
        public static byte[] ComputeHash(SKBitmap source)
        {
            var info = new SKImageInfo(HashGridSize, HashGridSize, SKColorType.Gray8, SKAlphaType.Opaque);
            using SKBitmap small = source.Resize(info, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            var hash = new byte[HashGridSize * HashGridSize];
            if (small == null) return hash;

            ReadOnlySpan<byte> pixels = small.GetPixelSpan();
            int rowBytes = small.RowBytes;
            for (int y = 0; y < HashGridSize; y++)
            {
                pixels.Slice(y * rowBytes, HashGridSize).CopyTo(hash.AsSpan(y * HashGridSize, HashGridSize));
            }
            return hash;
        }

        /// <summary>Percentage (0-100) of hash cells whose luminance changed by more than a small noise floor.</summary>
        public static int DiffPercent(byte[]? a, byte[]? b)
        {
            if (a == null || b == null || a.Length != b.Length || a.Length == 0) return 100;
            const int noiseFloor = 12;
            int changed = 0;
            for (int i = 0; i < a.Length; i++)
            {
                if (Math.Abs(a[i] - b[i]) > noiseFloor) changed++;
            }
            return changed * 100 / a.Length;
        }

        /// <summary>Moves the pointer to the given normalized coordinates (X left-to-right, Y bottom-up) on the snapshot's monitor.</summary>
        public static CursorSnapshot? MoveCursorToPercent(in CursorSnapshot monitorOf, int xPercent, int yPercent)
        {
            xPercent = Math.Clamp(xPercent, 0, 100);
            yPercent = Math.Clamp(yPercent, 0, 100);
            int x = monitorOf.MonitorLeft + (int)Math.Round(xPercent / 100.0 * (monitorOf.MonitorWidth - 1));
            int y = monitorOf.MonitorTop + (int)Math.Round((1.0 - yPercent / 100.0) * (monitorOf.MonitorHeight - 1));
            if (!NativeMethods.SetCursorPos(x, y)) return null;

            // Report the requested percentages exactly so speech matches the command, even after pixel rounding.
            return new CursorSnapshot(x, y, monitorOf.MonitorLeft, monitorOf.MonitorTop,
                monitorOf.MonitorWidth, monitorOf.MonitorHeight, xPercent, yPercent);
        }

        /// <summary>Sends a left button down/up at the current pointer position. Returns false if input was blocked (UIPI).</summary>
        public static bool LeftClick()
        {
            var inputs = new NativeMethods.INPUT[2];
            inputs[0].type = NativeMethods.INPUT_MOUSE;
            inputs[0].U.mi.dwFlags = NativeMethods.MOUSEEVENTF_LEFTDOWN;
            inputs[1].type = NativeMethods.INPUT_MOUSE;
            inputs[1].U.mi.dwFlags = NativeMethods.MOUSEEVENTF_LEFTUP;
            uint sent = NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
            return sent == inputs.Length;
        }

        // ================================================================== screens (multi-monitor)

        /// <summary>
        /// All connected screens in reading order, named by physical position: "left screen", "middle screen", "right screen"
        /// for side-by-side layouts, "top screen" and "bottom screen" for stacked ones, otherwise "screen 1", "screen 2" and so on.
        /// A single screen has an empty name, because naming it would only add words.
        /// </summary>
        public static IReadOnlyList<ScreenInfo> GetScreens()
        {
            var rects = new List<(NativeMethods.RECT Rect, bool Primary)>();
            NativeMethods.MonitorEnumProc callback = (IntPtr hMonitor, IntPtr hdc, ref NativeMethods.RECT r, IntPtr data) =>
            {
                var info = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
                if (NativeMethods.GetMonitorInfo(hMonitor, ref info)) rects.Add((info.rcMonitor, (info.dwFlags & NativeMethods.MONITORINFOF_PRIMARY) != 0));
                return true;
            };
            NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
            GC.KeepAlive(callback);
            if (rects.Count == 0) return Array.Empty<ScreenInfo>();

            bool oneRow = true, oneColumn = true;
            for (int i = 0; i < rects.Count; i++)
            {
                for (int j = i + 1; j < rects.Count; j++)
                {
                    NativeMethods.RECT a = rects[i].Rect, b = rects[j].Rect;
                    if (a.Top >= b.Bottom || b.Top >= a.Bottom) oneRow = false;
                    if (a.Left >= b.Right || b.Left >= a.Right) oneColumn = false;
                }
            }

            List<(NativeMethods.RECT Rect, bool Primary)> ordered = oneRow
                ? rects.OrderBy(r => r.Rect.Left + r.Rect.Right).ToList()
                : oneColumn
                    ? rects.OrderBy(r => r.Rect.Top + r.Rect.Bottom).ToList()
                    : rects.OrderBy(r => r.Rect.Top).ThenBy(r => r.Rect.Left).ToList();

            string[]? names = ordered.Count switch
            {
                1 => new[] { string.Empty },
                2 when oneRow => new[] { "left screen", "right screen" },
                3 when oneRow => new[] { "left screen", "middle screen", "right screen" },
                2 when oneColumn => new[] { "top screen", "bottom screen" },
                3 when oneColumn => new[] { "top screen", "middle screen", "bottom screen" },
                _ => null
            };

            var result = new List<ScreenInfo>(ordered.Count);
            for (int i = 0; i < ordered.Count; i++)
            {
                NativeMethods.RECT r = ordered[i].Rect;
                string name = names?[i] ?? $"screen {i + 1}";
                result.Add(new ScreenInfo(r.Left, r.Top, Math.Max(1, r.Right - r.Left), Math.Max(1, r.Bottom - r.Top), ordered[i].Primary, name, i));
            }
            return result;
        }

        /// <summary>The screen that holds <paramref name="snap"/>, or null if the layout changed in the meantime.</summary>
        public static ScreenInfo? ScreenOf(IReadOnlyList<ScreenInfo> screens, in CursorSnapshot snap)
        {
            foreach (ScreenInfo s in screens)
            {
                if (s.Left == snap.MonitorLeft && s.Top == snap.MonitorTop && s.Width == snap.MonitorWidth && s.Height == snap.MonitorHeight) return s;
            }
            return null;
        }

        /// <summary>A snapshot of the same percentages on another screen.</summary>
        public static CursorSnapshot? MoveCursorToScreen(ScreenInfo screen, int xPercent, int yPercent)
        {
            var target = new CursorSnapshot(0, 0, screen.Left, screen.Top, screen.Width, screen.Height, 0, 0);
            return MoveCursorToPercent(target, xPercent, yPercent);
        }

        /// <summary>
        /// The neighbouring screen in a direction (dx, dy of -1, 0 or 1 in pixel terms, so dy 1 is down), touching the edge the pointer is on and overlapping
        /// the pointer's row or column. Null if that edge is an outer edge of the desktop.
        /// </summary>
        public static ScreenInfo? NeighbourScreen(IReadOnlyList<ScreenInfo> screens, in CursorSnapshot snap, int dx, int dy)
        {
            const int Slack = 2;
            ScreenInfo? best = null;
            int bestDistance = int.MaxValue;
            foreach (ScreenInfo s in screens)
            {
                if (s.Left == snap.MonitorLeft && s.Top == snap.MonitorTop && s.Width == snap.MonitorWidth && s.Height == snap.MonitorHeight) continue;
                bool touches;
                int distance;
                if (dx != 0)
                {
                    touches = dx > 0 ? Math.Abs(s.Left - (snap.MonitorLeft + snap.MonitorWidth)) <= Slack
                                     : Math.Abs(s.Left + s.Width - snap.MonitorLeft) <= Slack;
                    if (!touches || s.Top >= snap.MonitorTop + snap.MonitorHeight || snap.MonitorTop >= s.Top + s.Height) continue;
                    distance = snap.Y < s.Top ? s.Top - snap.Y : snap.Y >= s.Top + s.Height ? snap.Y - (s.Top + s.Height - 1) : 0;
                }
                else
                {
                    touches = dy > 0 ? Math.Abs(s.Top - (snap.MonitorTop + snap.MonitorHeight)) <= Slack
                                     : Math.Abs(s.Top + s.Height - snap.MonitorTop) <= Slack;
                    if (!touches || s.Left >= snap.MonitorLeft + snap.MonitorWidth || snap.MonitorLeft >= s.Left + s.Width) continue;
                    distance = snap.X < s.Left ? s.Left - snap.X : snap.X >= s.Left + s.Width ? snap.X - (s.Left + s.Width - 1) : 0;
                }
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = s;
                }
            }
            return best;
        }

        /// <summary>Windows display scaling of the snapshot's monitor as a factor (1.0 = 100%, 1.5 = 150%).</summary>
        public static double ScaleFactor(in CursorSnapshot snap)
        {
            try
            {
                IntPtr monitor = NativeMethods.MonitorFromPoint(new NativeMethods.POINT { X = snap.X, Y = snap.Y }, NativeMethods.MONITOR_DEFAULTTONEAREST);
                if (monitor != IntPtr.Zero && NativeMethods.GetDpiForMonitor(monitor, 0, out uint dpiX, out _) == 0 && dpiX >= 48)
                {
                    return dpiX / 96.0;
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
            return 1.0;
        }

        /// <summary>Moves the pointer to a physical-pixel point and returns where Windows actually put it.</summary>
        public static CursorSnapshot? MoveCursorToPoint(int x, int y)
        {
            if (!NativeMethods.SetCursorPos(x, y)) return null;
            if (!NativeMethods.GetCursorPos(out NativeMethods.POINT pt)) return null;
            return CreateSnapshot(pt.X, pt.Y);
        }

        /// <summary>True if some screen contains the physical-pixel point.</summary>
        public static bool IsOnAnyScreen(int x, int y) =>
            NativeMethods.MonitorFromPoint(new NativeMethods.POINT { X = x, Y = y }, NativeMethods.MONITOR_DEFAULTTONULL) != IntPtr.Zero;

        /// <summary>
        /// Where the pointer should reappear when it is pushed past an outer edge of the desktop, or null if it is not at an
        /// outer edge in that direction. The pointer lands on the far side of the desktop, at the same percentage across its
        /// screen, so the position stays meaningful even with screens of different sizes.
        /// </summary>
        public static (int X, int Y)? EdgeWrapTarget(IReadOnlyList<ScreenInfo> screens, in CursorSnapshot snap, int pushX, int pushY, bool allEdges)
        {
            if (screens.Count == 0) return null;
            if (pushX != 0)
            {
                bool atLeft = pushX < 0 && snap.X <= snap.MonitorLeft && !IsOnAnyScreen(snap.X - 1, snap.Y);
                bool atRight = pushX > 0 && snap.X >= snap.MonitorLeft + snap.MonitorWidth - 1 && !IsOnAnyScreen(snap.X + 1, snap.Y);
                if (!atLeft && !atRight) return null;
                int y = snap.Y;
                IEnumerable<ScreenInfo> row = screens.Where(s => y >= s.Top && y < s.Top + s.Height);
                ScreenInfo target = atLeft
                    ? (row.Any() ? row : screens).OrderByDescending(s => s.Left + s.Width).First()
                    : (row.Any() ? row : screens).OrderBy(s => s.Left).First();
                if (!row.Any() || y < target.Top || y >= target.Top + target.Height)
                {
                    double fy = (snap.Y - snap.MonitorTop) / (double)snap.MonitorHeight;
                    y = target.Top + (int)Math.Round(Math.Clamp(fy, 0, 1) * (target.Height - 1));
                }
                return (atLeft ? target.Left + target.Width - 1 : target.Left, y);
            }
            if (pushY != 0 && allEdges)
            {
                bool atTop = pushY < 0 && snap.Y <= snap.MonitorTop && !IsOnAnyScreen(snap.X, snap.Y - 1);
                bool atBottom = pushY > 0 && snap.Y >= snap.MonitorTop + snap.MonitorHeight - 1 && !IsOnAnyScreen(snap.X, snap.Y + 1);
                if (!atTop && !atBottom) return null;
                int x = snap.X;
                IEnumerable<ScreenInfo> column = screens.Where(s => x >= s.Left && x < s.Left + s.Width);
                ScreenInfo target = atTop
                    ? (column.Any() ? column : screens).OrderByDescending(s => s.Top + s.Height).First()
                    : (column.Any() ? column : screens).OrderBy(s => s.Top).First();
                if (!column.Any() || x < target.Left || x >= target.Left + target.Width)
                {
                    double fx = (snap.X - snap.MonitorLeft) / (double)snap.MonitorWidth;
                    x = target.Left + (int)Math.Round(Math.Clamp(fx, 0, 1) * (target.Width - 1));
                }
                return (x, atTop ? target.Top + target.Height - 1 : target.Top);
            }
            return null;
        }

        /// <summary>True while any mouse button is held, so edge wrap never interrupts a drag.</summary>
        public static bool IsMouseButtonDown() =>
            (NativeMethods.GetAsyncKeyState(0x01) & 0x8000) != 0 ||
            (NativeMethods.GetAsyncKeyState(0x02) & 0x8000) != 0 ||
            (NativeMethods.GetAsyncKeyState(0x04) & 0x8000) != 0;

        // ================================================================== clicks and keys

        /// <summary>Right-clicks at the current pointer position. Returns false if input was blocked.</summary>
        public static bool RightClick() => SendMouse(NativeMethods.MOUSEEVENTF_RIGHTDOWN, NativeMethods.MOUSEEVENTF_RIGHTUP, 1);

        /// <summary>Double-clicks at the current pointer position. Returns false if input was blocked.</summary>
        public static bool DoubleClick() => SendMouse(NativeMethods.MOUSEEVENTF_LEFTDOWN, NativeMethods.MOUSEEVENTF_LEFTUP, 2);

        private static bool SendMouse(uint down, uint up, int clicks)
        {
            var inputs = new NativeMethods.INPUT[clicks * 2];
            for (int i = 0; i < clicks; i++)
            {
                inputs[i * 2].type = NativeMethods.INPUT_MOUSE;
                inputs[i * 2].U.mi.dwFlags = down;
                inputs[i * 2 + 1].type = NativeMethods.INPUT_MOUSE;
                inputs[i * 2 + 1].U.mi.dwFlags = up;
            }
            return NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>()) == inputs.Length;
        }

        /// <summary>Virtual-key codes for the spoken key names CursorSight supports.</summary>
        public static readonly IReadOnlyDictionary<string, (ushort Key, ushort Modifier)> KeyCodes = new Dictionary<string, (ushort, ushort)>
        {
            ["tab"] = (0x09, 0),
            ["shift tab"] = (0x09, 0x10),
            ["enter"] = (0x0D, 0),
            ["escape"] = (0x1B, 0),
            ["space"] = (0x20, 0),
            ["page up"] = (0x21, 0),
            ["page down"] = (0x22, 0),
            ["end"] = (0x23, 0),
            ["home"] = (0x24, 0),
            ["left"] = (0x25, 0),
            ["up"] = (0x26, 0),
            ["right"] = (0x27, 0),
            ["down"] = (0x28, 0),
            ["delete"] = (0x2E, 0),
            ["backspace"] = (0x08, 0),
            ["close window"] = (0x73, 0x12)
        };

        /// <summary>
        /// Presses a key (with an optional modifier) <paramref name="count"/> times in the foreground window.
        /// Returns false if Windows rejected the input.
        /// </summary>
        public static bool PressKey(ushort key, ushort modifier, int count)
        {
            count = Math.Clamp(count, 1, 20);
            var list = new List<NativeMethods.INPUT>(count * 4);
            for (int i = 0; i < count; i++)
            {
                if (modifier != 0) list.Add(KeyInput(modifier, false));
                list.Add(KeyInput(key, false));
                list.Add(KeyInput(key, true));
                if (modifier != 0) list.Add(KeyInput(modifier, true));
            }
            NativeMethods.INPUT[] inputs = list.ToArray();
            return NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>()) == inputs.Length;
        }

        private static NativeMethods.INPUT KeyInput(ushort vk, bool up)
        {
            bool extended = vk is >= 0x21 and <= 0x28 or 0x2D or 0x2E;
            var input = new NativeMethods.INPUT { type = NativeMethods.INPUT_KEYBOARD };
            input.U.ki.wVk = vk;
            input.U.ki.wScan = (ushort)NativeMethods.MapVirtualKey(vk, 0);
            input.U.ki.dwFlags = (extended ? NativeMethods.KEYEVENTF_EXTENDEDKEY : 0) | (up ? NativeMethods.KEYEVENTF_KEYUP : 0);
            return input;
        }

        /// <summary>
        /// Describes the window that will receive keys. <paramref name="canReceive"/> is false when Windows will not deliver
        /// input from CursorSight to it: a window running as administrator, or a secure screen such as sign-in or UAC.
        /// <paramref name="isDesktop"/> is true for the desktop and taskbar, where Alt+F4 would open the shut-down dialog.
        /// </summary>
        public static string ForegroundWindowInfo(out bool canReceive, out bool isDesktop, out bool isOwnProcess)
        {
            canReceive = false;
            isDesktop = false;
            isOwnProcess = false;
            IntPtr hwnd = NativeMethods.GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return string.Empty;

            var className = new System.Text.StringBuilder(256);
            NativeMethods.GetClassName(hwnd, className, className.Capacity);
            string cls = className.ToString();
            isDesktop = cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";

            var title = new System.Text.StringBuilder(512);
            NativeMethods.GetWindowText(hwnd, title, title.Capacity);

            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            isOwnProcess = pid == (uint)Environment.ProcessId;
            canReceive = isOwnProcess || !IsElevatedBeyondUs(pid);
            return title.ToString().Trim();
        }

        private static bool IsElevatedBeyondUs(uint pid)
        {
            if (pid == 0) return true;
            IntPtr process = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (process == IntPtr.Zero) return false;
            try
            {
                if (!NativeMethods.OpenProcessToken(process, NativeMethods.TOKEN_QUERY, out IntPtr token))
                {
                    // Access denied to the token is what an elevated window looks like from a normal process.
                    return Marshal.GetLastWin32Error() == 5 && !IsCurrentProcessElevated();
                }
                try
                {
                    return TokenIsElevated(token) && !IsCurrentProcessElevated();
                }
                finally
                {
                    NativeMethods.CloseHandle(token);
                }
            }
            finally
            {
                NativeMethods.CloseHandle(process);
            }
        }

        private static bool IsCurrentProcessElevated()
        {
            if (!NativeMethods.OpenProcessToken(NativeMethods.GetCurrentProcess(), NativeMethods.TOKEN_QUERY, out IntPtr token)) return false;
            try { return TokenIsElevated(token); }
            finally { NativeMethods.CloseHandle(token); }
        }

        private static bool TokenIsElevated(IntPtr token)
        {
            return NativeMethods.GetTokenInformation(token, 20, out int elevated, sizeof(int), out _) && elevated != 0;
        }

        /// <summary>The window that currently has keyboard focus.</summary>
        public static IntPtr ForegroundHandle() => NativeMethods.GetForegroundWindow();

        /// <summary>True when Windows reports that a screen reader (Narrator, NVDA, JAWS and others) is running.</summary>
        public static bool IsScreenReaderRunning()
        {
            bool running = false;
            return NativeMethods.SystemParametersInfo(0x0046, 0, ref running, 0) && running;
        }

        // ================================================================== global shortcuts and raw mouse input

        public const uint ModAlt = 0x0001, ModControl = 0x0002, ModShift = 0x0004, ModNoRepeat = 0x4000;
        public const int WmHotKey = 0x0312, WmInput = 0x00FF, WmDisplayChange = 0x007E;

        /// <summary>Registers a system-wide shortcut for a window. Returns false if another app already uses it.</summary>
        public static bool RegisterGlobalHotKey(IntPtr hwnd, int id, uint modifiers, uint key) =>
            NativeMethods.RegisterHotKey(hwnd, id, modifiers | ModNoRepeat, key);

        public static void UnregisterGlobalHotKey(IntPtr hwnd, int id) => NativeMethods.UnregisterHotKey(hwnd, id);

        /// <summary>
        /// Starts or stops receiving relative mouse movement (Raw Input) for edge wrap, even while CursorSight is in the
        /// background. Raw Input only reports movement; unlike a low-level mouse hook it can never slow the mouse down.
        /// </summary>
        public static bool SetRawMouseInput(IntPtr hwnd, bool enable)
        {
            var device = new NativeMethods.RAWINPUTDEVICE
            {
                usUsagePage = 0x01,
                usUsage = 0x02,
                dwFlags = enable ? NativeMethods.RIDEV_INPUTSINK : NativeMethods.RIDEV_REMOVE,
                hwndTarget = enable ? hwnd : IntPtr.Zero
            };
            return NativeMethods.RegisterRawInputDevices(new[] { device }, 1, (uint)Marshal.SizeOf<NativeMethods.RAWINPUTDEVICE>());
        }

        /// <summary>Reads relative mouse movement from a WM_INPUT message. Absolute devices (pens, some touch screens) are ignored.</summary>
        public static unsafe bool TryReadRawMouseMove(IntPtr lParam, out int dx, out int dy)
        {
            dx = dy = 0;
            int headerSize = Marshal.SizeOf<NativeMethods.RAWINPUTHEADER>();
            uint size = 0;
            if (NativeMethods.GetRawInputData(lParam, NativeMethods.RID_INPUT, IntPtr.Zero, ref size, (uint)headerSize) != 0 || size == 0 || size > 256) return false;
            byte* buffer = stackalloc byte[(int)size];
            if (NativeMethods.GetRawInputData(lParam, NativeMethods.RID_INPUT, (IntPtr)buffer, ref size, (uint)headerSize) != size) return false;
            var header = *(NativeMethods.RAWINPUTHEADER*)buffer;
            if (header.dwType != 0) return false;
            byte* mouse = buffer + headerSize;
            ushort flags = *(ushort*)mouse;
            if ((flags & 0x01) != 0) return false;
            dx = *(int*)(mouse + 12);
            dy = *(int*)(mouse + 16);
            return dx != 0 || dy != 0;
        }

        private static class NativeMethods
        {
            public const uint MONITOR_DEFAULTTONEAREST = 2;
            public const uint MONITOR_DEFAULTTONULL = 0;
            public const uint MONITORINFOF_PRIMARY = 1;
            public const uint INPUT_KEYBOARD = 1;
            public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
            public const uint KEYEVENTF_KEYUP = 0x0002;
            public const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
            public const uint MOUSEEVENTF_RIGHTUP = 0x0010;
            public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
            public const uint TOKEN_QUERY = 0x0008;
            public const uint INPUT_MOUSE = 0;
            public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
            public const uint MOUSEEVENTF_LEFTUP = 0x0004;

            [StructLayout(LayoutKind.Sequential)]
            public struct POINT
            {
                public int X;
                public int Y;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct RECT
            {
                public int Left;
                public int Top;
                public int Right;
                public int Bottom;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct MONITORINFO
            {
                public int cbSize;
                public RECT rcMonitor;
                public RECT rcWork;
                public uint dwFlags;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct MOUSEINPUT
            {
                public int dx;
                public int dy;
                public uint mouseData;
                public uint dwFlags;
                public uint time;
                public IntPtr dwExtraInfo;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct KEYBDINPUT
            {
                public ushort wVk;
                public ushort wScan;
                public uint dwFlags;
                public uint time;
                public IntPtr dwExtraInfo;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct HARDWAREINPUT
            {
                public uint uMsg;
                public ushort wParamL;
                public ushort wParamH;
            }

            [StructLayout(LayoutKind.Explicit)]
            public struct InputUnion
            {
                [FieldOffset(0)] public MOUSEINPUT mi;
                [FieldOffset(0)] public KEYBDINPUT ki;
                [FieldOffset(0)] public HARDWAREINPUT hi;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct INPUT
            {
                public uint type;
                public InputUnion U;
            }

            [DllImport("user32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool GetCursorPos(out POINT lpPoint);

            [DllImport("user32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool SetCursorPos(int x, int y);

            [DllImport("user32.dll")]
            public static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

            [DllImport("user32.dll", SetLastError = true)]
            public static extern uint SendInput(uint nInputs, [MarshalAs(UnmanagedType.LPArray), In] INPUT[] pInputs, int cbSize);

            public delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT lprcMonitor, IntPtr dwData);

            [DllImport("user32.dll")]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

            [DllImport("shcore.dll")]
            public static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

            [DllImport("user32.dll")]
            public static extern short GetAsyncKeyState(int vKey);

            [DllImport("user32.dll")]
            public static extern uint MapVirtualKey(uint uCode, uint uMapType);

            [DllImport("user32.dll")]
            public static extern IntPtr GetForegroundWindow();

            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            public static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            public static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder lpString, int nMaxCount);

            [DllImport("user32.dll")]
            public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

            [DllImport("kernel32.dll", SetLastError = true)]
            public static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

            [DllImport("kernel32.dll")]
            public static extern IntPtr GetCurrentProcess();

            [DllImport("advapi32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

            [DllImport("advapi32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass, out int tokenInformation,
                int tokenInformationLength, out int returnLength);

            [DllImport("kernel32.dll")]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool CloseHandle(IntPtr hObject);

            [DllImport("user32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, [MarshalAs(UnmanagedType.Bool)] ref bool pvParam, uint fWinIni);
            public const uint RIDEV_REMOVE = 0x00000001;
            public const uint RIDEV_INPUTSINK = 0x00000100;
            public const uint RID_INPUT = 0x10000003;

            [StructLayout(LayoutKind.Sequential)]
            public struct RAWINPUTDEVICE
            {
                public ushort usUsagePage;
                public ushort usUsage;
                public uint dwFlags;
                public IntPtr hwndTarget;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct RAWINPUTHEADER
            {
                public uint dwType;
                public uint dwSize;
                public IntPtr hDevice;
                public IntPtr wParam;
            }

            [DllImport("user32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

            [DllImport("user32.dll")]
            public static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

            [DllImport("user32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

            [DllImport("user32.dll")]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        }
    }
}

