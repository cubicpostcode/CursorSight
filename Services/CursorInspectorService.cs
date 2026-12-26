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
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using CursorSight.Models;
using RapidOcrNet;
using SkiaSharp;

namespace CursorSight.Services
{
    public enum InspectMode
    {
        /// <summary>Tiers 1-3 (UI Automation, OCR, color fallback), each honoring its setting.</summary>
        Standard,

        /// <summary>Forced OCR of the whole capture box ("read here").</summary>
        ReadText,

        /// <summary>Tier 4 local vision description.</summary>
        Describe
    }

    public sealed record InspectionResult(string Text, string Tier)
    {
        public static readonly InspectionResult Empty = new(string.Empty, "None");
    }

    /// <summary>
    /// Four-tier inspection pipeline: Tier 1 Windows UI Automation, Tier 2 RapidOcrNet OCR,
    /// Tier 3 SkiaSharp dominant color and brightness, Tier 4 local Ollama vision description.
    /// </summary>
    public sealed class CursorInspectorService : IDisposable
    {
        private static readonly TimeSpan UiaTimeout = TimeSpan.FromMilliseconds(1500);

        private readonly ScreenCaptureService _capture;
        private readonly OllamaVisionService _ollama;
        private readonly Func<AppSettings> _settings;
        private readonly Func<IntPtr> _overlayHandle;
        private readonly SemaphoreSlim _ocrGate = new(1, 1);
        private RapidOcr? _ocr;
        private volatile bool _ocrFailed;
        private bool _disposed;

        public CursorInspectorService(ScreenCaptureService capture, OllamaVisionService ollama, Func<AppSettings> settings, Func<IntPtr> overlayHandle)
        {
            _capture = capture ?? throw new ArgumentNullException(nameof(capture));
            _ollama = ollama ?? throw new ArgumentNullException(nameof(ollama));
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _overlayHandle = overlayHandle ?? throw new ArgumentNullException(nameof(overlayHandle));
        }

        /// <summary>False once the OCR engine has failed to initialize on this machine.</summary>
        public bool OcrAvailable => !_ocrFailed;

        /// <summary>
        /// Inspects the area under the cursor. <paramref name="crop"/> may be supplied to reuse an existing capture
        /// (the caller keeps ownership); otherwise a capture is taken and disposed here when needed.
        /// Describe mode throws <see cref="OllamaUnavailableException"/> when local vision is unreachable.
        /// </summary>
        public async Task<InspectionResult> InspectAsync(CursorSnapshot snap, ScreenCrop? crop, InspectMode mode, CancellationToken ct)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            AppSettings s = _settings();
            ScreenCrop? owned = null;

            try
            {
                ScreenCrop? GetCrop()
                {
                    if (crop != null) return crop;
                    owned ??= _capture.CaptureAroundCursor(snap, s.CaptureBoxPx);
                    return owned;
                }

                switch (mode)
                {
                    case InspectMode.Describe:
                    {
                        ScreenCrop? c = await Task.Run(GetCrop, ct).ConfigureAwait(false);
                        if (c == null) return new InspectionResult("Screen capture is unavailable.", "Vision");
                        string description = await _ollama.DescribeCropAsync(c.Bitmap, ct, new VisionContext(c.CursorX, c.CursorY)).ConfigureAwait(false);
                        return new InspectionResult(
                            string.IsNullOrWhiteSpace(description) ? "No description was returned." : EnsureSentence(description),
                            "Vision");
                    }

                    case InspectMode.ReadText:
                    {
                        ScreenCrop? c = await Task.Run(GetCrop, ct).ConfigureAwait(false);
                        if (c == null) return new InspectionResult("Screen capture is unavailable.", "OCR");
                        OcrResult? result = await RunOcrAsync(c.Bitmap, ct).ConfigureAwait(false);
                        if (result == null) return new InspectionResult("Text recognition is unavailable.", "OCR");
                        string all = ReadAllText(result);
                        return new InspectionResult(all.Length == 0 ? "No text found." : "Text: " + EnsureSentence(all), "OCR");
                    }

                    default:
                    {
                        if (s.EnableUia)
                        {
                            string? uia = await DescribeUiaAsync(snap.X, snap.Y, ct).ConfigureAwait(false);
                            if (!string.IsNullOrWhiteSpace(uia)) return new InspectionResult(uia, "UI Automation");
                        }

                        if (!s.EnableOcr && !s.EnableColorFallback) return InspectionResult.Empty;

                        ScreenCrop? c = await Task.Run(GetCrop, ct).ConfigureAwait(false);
                        if (c == null) return InspectionResult.Empty;

                        if (s.EnableOcr)
                        {
                            OcrResult? result = await RunOcrAsync(c.Bitmap, ct).ConfigureAwait(false);
                            if (result != null)
                            {
                                string nearest = NearestText(result, c.CursorX, c.CursorY);
                                if (nearest.Length > 0) return new InspectionResult("Text: " + EnsureSentence(nearest), "OCR");
                            }
                        }

                        if (s.EnableColorFallback)
                        {
                            ct.ThrowIfCancellationRequested();
                            string color = DescribeColor(c);
                            if (color.Length > 0) return new InspectionResult(color, "Color");
                        }

                        return InspectionResult.Empty;
                    }
                }
            }
            finally
            {
                owned?.Dispose();
            }
        }

        // ------------------------------------------------------------------ Tier 1: UI Automation

        private async Task<string?> DescribeUiaAsync(int x, int y, CancellationToken ct)
        {
            IntPtr overlay = _overlayHandle();
            Task<string?> work = Task.Run(() => DescribeUiaCore(x, y, overlay), ct);
            Task finished = await Task.WhenAny(work, Task.Delay(UiaTimeout, ct)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (finished != work)
            {
                // Unresponsive provider: observe the abandoned task's eventual exception and move to the next tier.
                _ = work.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                return null;
            }
            return await work.ConfigureAwait(false);
        }

        /// <summary>
        /// Describes the control that has keyboard focus ("Save button", "Name edit, John"), for reading focus after a voice
        /// key press when no screen reader is running. Returns null after <paramref name="timeout"/> or if nothing is named.
        /// </summary>
        public static async Task<string?> DescribeFocusAsync(TimeSpan timeout)
        {
            Task<string?> work = Task.Run(() =>
            {
                try
                {
                    AutomationElement? element = AutomationElement.FocusedElement;
                    return element == null ? null : DescribeElement(element, IntPtr.Zero, skipContainers: false);
                }
                catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or ArgumentException
                                               or System.Runtime.InteropServices.COMException or TimeoutException or UnauthorizedAccessException)
                {
                    return null;
                }
            });
            Task finished = await Task.WhenAny(work, Task.Delay(timeout)).ConfigureAwait(false);
            if (finished != work)
            {
                _ = work.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                return null;
            }
            return await work.ConfigureAwait(false);
        }

        /// <summary>The UI Automation description at a point, or null within <paramref name="timeout"/> (used to name click targets).</summary>
        public static async Task<string?> QuickDescribeAtAsync(int x, int y, IntPtr overlay, TimeSpan timeout)
        {
            Task<string?> work = Task.Run(() => DescribeUiaCore(x, y, overlay));
            Task finished = await Task.WhenAny(work, Task.Delay(timeout)).ConfigureAwait(false);
            if (finished != work)
            {
                _ = work.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                return null;
            }
            return await work.ConfigureAwait(false);
        }

        private static string? DescribeUiaCore(int x, int y, IntPtr overlay)
        {
            try
            {
                AutomationElement? element = AutomationElement.FromPoint(new System.Windows.Point(x, y));
                return element == null ? null : DescribeElement(element, overlay, skipContainers: true);
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or ArgumentException
                                           or System.Runtime.InteropServices.COMException or TimeoutException
                                           or UnauthorizedAccessException)
            {
                return null;
            }
        }

        private static string? DescribeElement(AutomationElement element, IntPtr overlay, bool skipContainers)
        {
            try
            {
                AutomationElement.AutomationElementInformation info = element.Current;
                if (overlay != IntPtr.Zero && info.NativeWindowHandle == overlay.ToInt32()) return null;

                ControlType type = info.ControlType;
                if (skipContainers && (type == ControlType.Pane || type == ControlType.Window || type == ControlType.Document)) return null;

                string name = Shorten(info.Name, 150);
                string typeName = (info.LocalizedControlType ?? string.Empty).Trim();
                string value = string.Empty;

                if (!info.IsPassword && element.TryGetCurrentPattern(ValuePattern.Pattern, out object? vp) && vp is ValuePattern valuePattern)
                {
                    value = Shorten(valuePattern.Current.Value, 150);
                }

                string state = string.Empty;
                if (element.TryGetCurrentPattern(TogglePattern.Pattern, out object? tp) && tp is TogglePattern toggle)
                {
                    state = toggle.Current.ToggleState switch
                    {
                        ToggleState.On => "checked",
                        ToggleState.Off => "not checked",
                        _ => "partially checked"
                    };
                }

                if (name.Length == 0 && value.Length == 0) return null;

                var sb = new StringBuilder();
                if (type == ControlType.Text)
                {
                    sb.Append(name.Length > 0 ? name : value);
                }
                else
                {
                    sb.Append(name.Length > 0 ? name : value);
                    if (typeName.Length > 0) sb.Append(' ').Append(typeName);
                    if (name.Length > 0 && value.Length > 0 && !string.Equals(name, value, StringComparison.Ordinal))
                    {
                        sb.Append(", ").Append(value);
                    }
                }
                if (state.Length > 0) sb.Append(", ").Append(state);

                return EnsureSentence(sb.ToString());
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or ArgumentException
                                           or System.Runtime.InteropServices.COMException or TimeoutException
                                           or UnauthorizedAccessException)
            {
                return null;
            }
        }

        // ------------------------------------------------------------------ Tier 2: OCR

        private async Task<OcrResult?> RunOcrAsync(SKBitmap bitmap, CancellationToken ct)
        {
            if (_ocrFailed) return null;
            await _ocrGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_disposed) return null;
                if (_ocr == null && !_ocrFailed)
                {
                    _ocr = await Task.Run(CreateOcrEngine, ct).ConfigureAwait(false);
                    if (_ocr == null) _ocrFailed = true;
                }
                RapidOcr? engine = _ocr;
                if (engine == null) return null;

                return await Task.Run(() =>
                {
                    try
                    {
                        return engine.Detect(bitmap, RapidOcrOptions.Default, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        // Native inference failure on one frame: skip OCR for this frame only.
                        return null;
                    }
                }, ct).ConfigureAwait(false);
            }
            finally
            {
                _ocrGate.Release();
            }
        }

        private static RapidOcr? CreateOcrEngine()
        {
            RapidOcr? engine = null;
            try
            {
                engine = new RapidOcr();
                engine.InitModels();
                RapidOcr ok = engine;
                engine = null;
                return ok;
            }
            catch (Exception)
            {
                // Missing native runtime or models (e.g. unsupported CPU): OCR is disabled for this session.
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
            return Shorten(best, 160);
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

            return Shorten(string.Join(" ", ordered), 400);
        }

        // ------------------------------------------------------------------ Tier 3: color and contrast

        private static string DescribeColor(ScreenCrop crop)
        {
            int sampleSize = Math.Max(8, Math.Min(crop.Bitmap.Width, crop.Bitmap.Height) / 3);
            using SKBitmap? center = ScreenCaptureService.CropCentered(crop.Bitmap, crop.CursorX, crop.CursorY, sampleSize);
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

        private static string NameColor(int r, int g, int b)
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

        // ------------------------------------------------------------------ helpers

        private static string Shorten(string? text, int max)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            string t = string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return t.Length <= max ? t : t[..max].TrimEnd() + "â€¦";
        }

        public static string EnsureSentence(string text)
        {
            string t = text.Trim();
            if (t.Length == 0) return t;
            char last = t[^1];
            return last is '.' or '!' or '?' or 'â€¦' or ':' ? t : t + ".";
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            // Wait briefly for any in-flight OCR frame so the native session is never freed mid-inference.
            bool acquired = _ocrGate.Wait(TimeSpan.FromSeconds(3));
            try
            {
                _ocr?.Dispose();
                _ocr = null;
            }
            finally
            {
                if (acquired) _ocrGate.Release();
            }
            if (acquired) _ocrGate.Dispose();
        }
    }
}

