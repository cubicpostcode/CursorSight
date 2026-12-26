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

using CursorSight.Core.Speech;
using RapidOcrNet;
using SkiaSharp;

namespace CursorSight.Core.Inspection;

/// <summary>A captured square of the screen around the pointer. Owns (and disposes) its bitmap.</summary>
public sealed class ScreenCrop(SKBitmap bitmap, int cursorX, int cursorY) : IDisposable
{
    public SKBitmap Bitmap { get; } = bitmap;

    /// <summary>The pointer's position inside the bitmap.</summary>
    public int CursorX { get; } = cursorX;
    public int CursorY { get; } = cursorY;

    public void Dispose() => Bitmap.Dispose();
}

public interface ITextRecognizer : IDisposable
{
    bool IsAvailable { get; }

    /// <summary>The recognized line nearest to the pointer, empty if there is no text, or null if recognition is unavailable.</summary>
    Task<string?> NearestTextAsync(ScreenCrop crop, CancellationToken ct);

    /// <summary>All text in reading order, empty if there is none, or null if recognition is unavailable.</summary>
    Task<string?> AllTextAsync(ScreenCrop crop, CancellationToken ct);
}

/// <summary>Tier 2: offline text recognition with the PaddleOCR models that ship inside the app.</summary>
public sealed class OcrEngine : ITextRecognizer
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private RapidOcr? _ocr;
    private volatile bool _failed;
    private bool _disposed;

    public bool IsAvailable => !_failed;

    /// <summary>Why recognition could not start, for Feature Status.</summary>
    public string? FailureReason { get; private set; }

    public async Task<string?> NearestTextAsync(ScreenCrop crop, CancellationToken ct) =>
        await RunAsync(crop.Bitmap, ct).ConfigureAwait(false) is { } r ? NearestText(r, crop.CursorX, crop.CursorY) : null;

    public async Task<string?> AllTextAsync(ScreenCrop crop, CancellationToken ct) =>
        await RunAsync(crop.Bitmap, ct).ConfigureAwait(false) is { } r ? ReadAllText(r) : null;

    private async Task<OcrResult?> RunAsync(SKBitmap bitmap, CancellationToken ct)
    {
        if (_failed) return null;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_disposed || _failed) return null;
            _ocr ??= await Task.Run(CreateEngine, ct).ConfigureAwait(false);
            if (_ocr is not { } engine)
            {
                _failed = true;
                return null;
            }
            return await Task.Run(() =>
            {
                try
                {
                    return engine.Detect(bitmap, RapidOcrOptions.Default, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Native inference failure on one frame: skip text recognition for this frame only.
                    return null;
                }
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private RapidOcr? CreateEngine()
    {
        RapidOcr? engine = null;
        try
        {
            engine = new RapidOcr();
            // Full paths: the current folder depends on how CursorSight was started.
            string models = Path.Combine(AppContext.BaseDirectory, "models", "v5");
            engine.InitModels(Path.Combine(models, "ch_PP-OCRv5_mobile_det.onnx"), Path.Combine(models, "ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx"),
                Path.Combine(models, "latin_PP-OCRv5_rec_mobile_infer.onnx"), Path.Combine(models, "ppocrv5_latin_dict.txt"));
            RapidOcr ok = engine;
            engine = null;
            return ok;
        }
        catch (Exception ex)
        {
            // Missing native runtime or models (for example an unsupported CPU): disabled for this session.
            FailureReason = ex.Message;
            return null;
        }
        finally
        {
            engine?.Dispose();
        }
    }

    private static string NearestText(OcrResult result, int cursorX, int cursorY)
    {
        TextBlock[]? blocks = result.TextBlocks;
        if (blocks == null || blocks.Length == 0) return string.Empty;

        string best = string.Empty;
        double bestDistance = double.MaxValue;
        foreach (TextBlock block in blocks)
        {
            string text = (block.Text ?? string.Empty).Trim();
            if (text.Length == 0 || block.BoxPoints == null || block.BoxPoints.Length == 0) continue;

            int minX = block.BoxPoints.Min(p => p.X), maxX = block.BoxPoints.Max(p => p.X);
            int minY = block.BoxPoints.Min(p => p.Y), maxY = block.BoxPoints.Max(p => p.Y);
            double dx = cursorX < minX ? minX - cursorX : cursorX > maxX ? cursorX - maxX : 0;
            double dy = cursorY < minY ? minY - cursorY : cursorY > maxY ? cursorY - maxY : 0;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = text;
            }
        }
        return Phrases.Shorten(best, 160);
    }

    private static string ReadAllText(OcrResult result)
    {
        TextBlock[]? blocks = result.TextBlocks;
        if (blocks == null || blocks.Length == 0) return string.Empty;

        var items = new List<(int Top, int Left, int Height, string Text)>();
        foreach (TextBlock block in blocks)
        {
            string text = (block.Text ?? string.Empty).Trim();
            if (text.Length == 0 || block.BoxPoints == null || block.BoxPoints.Length == 0) continue;
            int top = block.BoxPoints.Min(p => p.Y);
            int bottom = block.BoxPoints.Max(p => p.Y);
            int left = block.BoxPoints.Min(p => p.X);
            items.Add((top, left, Math.Max(1, bottom - top), text));
        }
        if (items.Count == 0) return string.Empty;

        // Reading order: group into rows by vertical overlap, then left to right.
        int rowTolerance = Math.Max(4, (int)items.Average(i => i.Height) / 2);
        IEnumerable<string> ordered = items
            .OrderBy(i => i.Top)
            .GroupBy(i => i.Top / rowTolerance)
            .SelectMany(g => g.OrderBy(i => i.Left))
            .Select(i => i.Text);

        return Phrases.Shorten(string.Join(" ", ordered), 400);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // Wait briefly for a frame in progress so the native session is never freed while it is running.
        bool acquired = _gate.Wait(TimeSpan.FromSeconds(3));
        if (!acquired) return;
        _ocr?.Dispose();
        _ocr = null;
        _gate.Release();
        _gate.Dispose();
    }
}
