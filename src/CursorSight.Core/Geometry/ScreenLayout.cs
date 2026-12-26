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

namespace CursorSight.Core.Geometry;

/// <summary>
/// All connected screens at one moment, and every coordinate rule CursorSight has: naming, percentages, neighbours and
/// edge wrap. Pure calculation, so the same behaviour is tested once and shared by every operating system.
/// </summary>
public sealed class ScreenLayout
{
    /// <summary>
    /// Orders the screens for reading and names them by position: "left screen", "right screen", "top screen" and so on,
    /// otherwise "screen 1", "screen 2". A single screen has an empty name, because naming it would only add words.
    /// </summary>
    public ScreenLayout(IEnumerable<MonitorInfo> monitors)
    {
        List<MonitorInfo> all = monitors.Where(m => m.Bounds.Width > 0 && m.Bounds.Height > 0).DistinctBy(m => m.Bounds).ToList();
        bool oneRow = true, oneColumn = true;
        for (int i = 0; i < all.Count; i++)
        {
            for (int j = i + 1; j < all.Count; j++)
            {
                PixelRect a = all[i].Bounds, b = all[j].Bounds;
                if (a.Top >= b.Bottom || b.Top >= a.Bottom) oneRow = false;
                if (a.Left >= b.Right || b.Left >= a.Right) oneColumn = false;
            }
        }

        List<MonitorInfo> ordered = oneRow
            ? all.OrderBy(m => m.Bounds.Left + m.Bounds.Right).ToList()
            : oneColumn
                ? all.OrderBy(m => m.Bounds.Top + m.Bounds.Bottom).ToList()
                : all.OrderBy(m => m.Bounds.Top).ThenBy(m => m.Bounds.Left).ToList();

        string[]? names = ordered.Count switch
        {
            1 => [string.Empty],
            2 when oneRow => ["left screen", "right screen"],
            3 when oneRow => ["left screen", "middle screen", "right screen"],
            2 when oneColumn => ["top screen", "bottom screen"],
            3 when oneColumn => ["top screen", "middle screen", "bottom screen"],
            _ => null
        };
        Screens = ordered.Select((m, i) => new ScreenInfo(m.Bounds, m.IsPrimary, m.Scale, names?[i] ?? $"screen {i + 1}", i)).ToList();
    }

    public IReadOnlyList<ScreenInfo> Screens { get; }

    /// <summary>The screen that contains the point, or the nearest one. Null only if there are no screens.</summary>
    public ScreenInfo? ScreenAt(int x, int y)
    {
        ScreenInfo? best = null;
        long bestDistance = long.MaxValue;
        foreach (ScreenInfo s in Screens)
        {
            long dx = x < s.Bounds.Left ? s.Bounds.Left - x : x >= s.Bounds.Right ? x - s.Bounds.Right + 1 : 0;
            long dy = y < s.Bounds.Top ? s.Bounds.Top - y : y >= s.Bounds.Bottom ? y - s.Bounds.Bottom + 1 : 0;
            long distance = dx * dx + dy * dy;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = s;
            }
        }
        return best;
    }

    public ScreenInfo? ScreenOf(in CursorSnapshot snap)
    {
        foreach (ScreenInfo s in Screens)
        {
            if (s.Bounds == snap.Screen) return s;
        }
        return null;
    }

    public bool IsOnAnyScreen(int x, int y) => Screens.Any(s => s.Bounds.Contains(x, y));

    /// <summary>Builds the percentages for a physical-pixel point on the screen that holds it.</summary>
    public CursorSnapshot? Snapshot(PixelPoint p)
    {
        if (ScreenAt(p.X, p.Y) is not ScreenInfo s) return null;
        double fx = (p.X - s.Bounds.Left) / (double)s.Bounds.Width;
        double fy = (p.Y - s.Bounds.Top) / (double)s.Bounds.Height;
        return new CursorSnapshot(p.X, p.Y, s.Bounds,
            Math.Clamp((int)Math.Round(fx * 100.0), 0, 100),
            Math.Clamp((int)Math.Round((1.0 - fy) * 100.0), 0, 100));
    }

    /// <summary>
    /// The pixel for the given percentages on a screen. The snapshot repeats the requested percentages exactly, so speech
    /// matches the command even after pixel rounding.
    /// </summary>
    public static CursorSnapshot AtPercent(PixelRect screen, int xPercent, int yPercent)
    {
        xPercent = Math.Clamp(xPercent, 0, 100);
        yPercent = Math.Clamp(yPercent, 0, 100);
        int x = screen.Left + (int)Math.Round(xPercent / 100.0 * (screen.Width - 1));
        int y = screen.Top + (int)Math.Round((1.0 - yPercent / 100.0) * (screen.Height - 1));
        return new CursorSnapshot(x, y, screen, xPercent, yPercent);
    }

    /// <summary>A square around the pointer, shifted (not shrunk) to stay inside its screen.</summary>
    public static PixelRect BoxAround(in CursorSnapshot snap, int boxSize)
    {
        PixelRect s = snap.Screen;
        int size = Math.Max(1, Math.Min(Math.Max(16, boxSize), Math.Min(s.Width, s.Height)));
        return new PixelRect(
            Math.Clamp(snap.X - size / 2, s.Left, s.Right - size),
            Math.Clamp(snap.Y - size / 2, s.Top, s.Bottom - size),
            size, size);
    }

    /// <summary>
    /// The neighbouring screen in a direction (dx, dy of -1, 0 or 1 in pixel terms, so dy 1 is down), touching the edge of
    /// the pointer's screen and overlapping its row or column. Null if that edge is an outer edge of the desktop.
    /// </summary>
    public ScreenInfo? Neighbour(in CursorSnapshot snap, int dx, int dy)
    {
        const int Slack = 2;
        PixelRect from = snap.Screen;
        ScreenInfo? best = null;
        int bestDistance = int.MaxValue;
        foreach (ScreenInfo s in Screens)
        {
            PixelRect b = s.Bounds;
            if (b == from) continue;
            int distance;
            if (dx != 0)
            {
                bool touches = dx > 0 ? Math.Abs(b.Left - from.Right) <= Slack : Math.Abs(b.Right - from.Left) <= Slack;
                if (!touches || b.Top >= from.Bottom || from.Top >= b.Bottom) continue;
                distance = snap.Y < b.Top ? b.Top - snap.Y : snap.Y >= b.Bottom ? snap.Y - (b.Bottom - 1) : 0;
            }
            else
            {
                bool touches = dy > 0 ? Math.Abs(b.Top - from.Bottom) <= Slack : Math.Abs(b.Bottom - from.Top) <= Slack;
                if (!touches || b.Left >= from.Right || from.Left >= b.Right) continue;
                distance = snap.X < b.Left ? b.Left - snap.X : snap.X >= b.Right ? snap.X - (b.Right - 1) : 0;
            }
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = s;
            }
        }
        return best;
    }

    /// <summary>
    /// Where the pointer should reappear when it is pushed past an outer edge of the desktop, or null if it is not at an
    /// outer edge in that direction. It lands on the far side, at the same percentage across its screen, so the position
    /// stays meaningful even with screens of different sizes.
    /// </summary>
    public PixelPoint? EdgeWrapTarget(in CursorSnapshot snap, int pushX, int pushY, bool allEdges)
    {
        if (Screens.Count == 0) return null;
        PixelRect from = snap.Screen;
        int px = snap.X, py = snap.Y;
        if (pushX != 0)
        {
            bool atLeft = pushX < 0 && px <= from.Left && !IsOnAnyScreen(px - 1, py);
            bool atRight = pushX > 0 && px >= from.Right - 1 && !IsOnAnyScreen(px + 1, py);
            if (!atLeft && !atRight) return null;
            List<PixelRect> row = Screens.Select(s => s.Bounds).Where(b => py >= b.Top && py < b.Bottom).ToList();
            if (row.Count == 0) row = Screens.Select(s => s.Bounds).ToList();
            PixelRect target = atLeft ? row.MaxBy(b => b.Right) : row.MinBy(b => b.Left);
            int y = py >= target.Top && py < target.Bottom ? py
                : target.Top + (int)Math.Round(Math.Clamp((py - from.Top) / (double)from.Height, 0, 1) * (target.Height - 1));
            return new PixelPoint(atLeft ? target.Right - 1 : target.Left, y);
        }
        if (pushY != 0 && allEdges)
        {
            bool atTop = pushY < 0 && py <= from.Top && !IsOnAnyScreen(px, py - 1);
            bool atBottom = pushY > 0 && py >= from.Bottom - 1 && !IsOnAnyScreen(px, py + 1);
            if (!atTop && !atBottom) return null;
            List<PixelRect> column = Screens.Select(s => s.Bounds).Where(b => px >= b.Left && px < b.Right).ToList();
            if (column.Count == 0) column = Screens.Select(s => s.Bounds).ToList();
            PixelRect target = atTop ? column.MaxBy(b => b.Bottom) : column.MinBy(b => b.Top);
            int x = px >= target.Left && px < target.Right ? px
                : target.Left + (int)Math.Round(Math.Clamp((px - from.Left) / (double)from.Width, 0, 1) * (target.Width - 1));
            return new PixelPoint(x, atTop ? target.Bottom - 1 : target.Top);
        }
        return null;
    }
}
