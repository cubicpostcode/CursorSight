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

using CursorSight.Core.Inspection;
using SkiaSharp;

namespace CursorSight.Tests;

/// <summary>Runs the real models on a drawn image, so a missing model or native library fails the build instead of going unnoticed.</summary>
public sealed class OcrTests
{
    private static ScreenCrop Draw(int cursorY)
    {
        var bitmap = new SKBitmap(420, 200, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bitmap);
        using var font = new SKFont(SKTypeface.Default, 30);
        using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        canvas.Clear(SKColors.White);
        canvas.DrawText("Save changes", 40, 60, font, ink);
        canvas.DrawText("Open folder", 40, 150, font, ink);
        return new ScreenCrop(bitmap, 100, cursorY);
    }

    [Fact]
    public async Task Reads_the_line_nearest_to_the_pointer()
    {
        using var ocr = new OcrEngine();
        using ScreenCrop top = Draw(50), bottom = Draw(140);
        string? first = await ocr.NearestTextAsync(top, TestContext.Current.CancellationToken);
        Assert.True(first != null, ocr.FailureReason);
        Assert.Equal("Save changes", first, ignoreCase: true, ignoreWhiteSpaceDifferences: true);
        Assert.Equal("Open folder", await ocr.NearestTextAsync(bottom, TestContext.Current.CancellationToken), ignoreCase: true, ignoreWhiteSpaceDifferences: true);
    }
}
