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

/// <summary>A point in physical pixels, with Y growing downwards as every desktop system reports it.</summary>
public readonly record struct PixelPoint(int X, int Y);

/// <summary>A rectangle in physical pixels.</summary>
public readonly record struct PixelRect(int Left, int Top, int Width, int Height)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
}

/// <summary>What a platform reports about one connected screen.</summary>
public readonly record struct MonitorInfo(PixelRect Bounds, bool IsPrimary, double Scale = 1.0);

/// <summary>A connected screen with its position-based spoken name and reading-order index.</summary>
public readonly record struct ScreenInfo(PixelRect Bounds, bool IsPrimary, double Scale, string Name, int Index);

/// <summary>
/// The pointer in physical pixels, the screen it is on, and its percentages on that screen:
/// X 0 (left) to 100 (right), Y 0 (bottom) to 100 (top).
/// </summary>
public readonly record struct CursorSnapshot(int X, int Y, PixelRect Screen, int XPercent, int YPercent)
{
    public bool IsSameScreen(in CursorSnapshot other) => Screen == other.Screen;
}
