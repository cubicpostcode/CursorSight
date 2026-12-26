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

/// <summary>Tier 3: names the dominant color, brightness and contrast around the pointer.</summary>
public static class ColorDescriber
{
    public static string Describe(ScreenCrop crop)
    {
        int sampleSize = Math.Max(8, Math.Min(crop.Bitmap.Width, crop.Bitmap.Height) / 3);
        using SKBitmap? center = FrameTools.CropCentered(crop.Bitmap, crop.CursorX, crop.CursorY, sampleSize);
        if (center == null || center.ColorType != SKColorType.Bgra8888) return string.Empty;

        ReadOnlySpan<byte> px = center.GetPixelSpan();
        int rowBytes = center.RowBytes;
        var bins = new int[512];
        var binR = new long[512];
        var binG = new long[512];
        var binB = new long[512];
        double lumaSum = 0, lumaSqSum = 0;
        int count = 0;

        for (int y = 0; y < center.Height; y++)
        {
            int row = y * rowBytes;
            for (int x = 0; x < center.Width; x++)
            {
                int i = row + x * 4;
                byte b = px[i], g = px[i + 1], r = px[i + 2];
                int bin = ((r >> 5) << 6) | ((g >> 5) << 3) | (b >> 5);
                bins[bin]++;
                binR[bin] += r;
                binG[bin] += g;
                binB[bin] += b;
                double luma = 0.2126 * r + 0.7152 * g + 0.0722 * b;
                lumaSum += luma;
                lumaSqSum += luma * luma;
                count++;
            }
        }
        if (count == 0) return string.Empty;

        int dominant = 0;
        for (int i = 1; i < bins.Length; i++)
        {
            if (bins[i] > bins[dominant]) dominant = i;
        }
        int n = Math.Max(1, bins[dominant]);
        string colorName = NameColor((int)(binR[dominant] / n), (int)(binG[dominant] / n), (int)(binB[dominant] / n));

        double mean = lumaSum / count;
        double stdDev = Math.Sqrt(Math.Max(0, lumaSqSum / count - mean * mean));
        string brightness = mean < 70 ? "dim" : mean > 185 ? "bright" : "medium brightness";
        string contrast = stdDev > 55 ? "high contrast" : stdDev < 18 ? "low contrast" : "medium contrast";

        return $"{char.ToUpperInvariant(colorName[0])}{colorName[1..]} area, {brightness}, {contrast}.";
    }

    public static string NameColor(int r, int g, int b)
    {
        double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
        double max = Math.Max(rf, Math.Max(gf, bf));
        double min = Math.Min(rf, Math.Min(gf, bf));
        double lightness = (max + min) / 2.0;
        double delta = max - min;
        double saturation = delta < 1e-6 ? 0 : delta / (1.0 - Math.Abs(2.0 * lightness - 1.0));

        if (lightness < 0.1) return "black";
        if (lightness > 0.93) return "white";
        if (saturation < 0.15)
        {
            return lightness < 0.35 ? "dark gray" : lightness > 0.7 ? "light gray" : "gray";
        }

        double hue;
        if (max == rf) hue = 60 * (((gf - bf) / delta) % 6);
        else if (max == gf) hue = 60 * (((bf - rf) / delta) + 2);
        else hue = 60 * (((rf - gf) / delta) + 4);
        if (hue < 0) hue += 360;

        string baseName = hue switch
        {
            < 15 => "red",
            < 40 => lightness < 0.4 ? "brown" : "orange",
            < 65 => "yellow",
            < 160 => "green",
            < 195 => "cyan",
            < 255 => "blue",
            < 290 => "purple",
            < 335 => lightness > 0.6 ? "pink" : "magenta",
            _ => "red"
        };

        if (baseName == "brown") return baseName;
        if (lightness < 0.3) return "dark " + baseName;
        if (lightness > 0.72) return "light " + baseName;
        return baseName;
    }

}
