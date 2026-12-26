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

using SkiaSharp;

namespace CursorSight.Core.Inspection;

/// <summary>
/// Recognizes photos by their pixels, for apps and web pages that do not say that something is a picture. Windows, buttons
/// and text have one exact background color; a photo has hardly two equal pixels.
/// </summary>
public static class PictureDetector
{
    private const int LocalSize = 72;

    /// <param name="wide">Also look at the whole crop, so that a dark hat or a clear sky inside a photo counts.</param>
    public static bool LooksLikePhoto(ScreenCrop crop, bool wide)
    {
        var all = new SKRectI(0, 0, crop.Bitmap.Width, crop.Bitmap.Height);
        var near = SKRectI.Intersect(all, SKRectI.Create(crop.CursorX - LocalSize / 2, crop.CursorY - LocalSize / 2, LocalSize, LocalSize));
        return IsVaried(crop.Bitmap, near, 0.20) || (wide && IsVaried(crop.Bitmap, all, 0.25));
    }

    private static bool IsVaried(SKBitmap bitmap, SKRectI area, double maxShareOfOneColor)
    {
        if (area.Width < 24 || area.Height < 24) return false;
        // An odd number of samples a row, so that they do not fall in step with fine patterns.
        const int Grid = 37;
        var counts = new Dictionary<SKColor, int>();
        for (int y = 0; y < Grid; y++)
        {
            for (int x = 0; x < Grid; x++)
            {
                SKColor c = bitmap.GetPixel(area.Left + x * area.Width / Grid, area.Top + y * area.Height / Grid);
                counts[c] = counts.GetValueOrDefault(c) + 1;
            }
        }
        // A color gradient has many colors too, but only about one for each row or column.
        return counts.Count >= Grid * 5 && counts.Values.Max() <= Grid * Grid * maxShareOfOneColor;
    }
}
