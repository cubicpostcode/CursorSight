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

/// <summary>Cropping and the fast luminance-grid comparison used to skip unchanged frames.</summary>
public static class FrameTools
{
    public const int HashGridSize = 16;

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

    /// <summary>Computes a 16×16 grayscale luminance grid used as a fast perceptual frame hash.</summary>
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

}
