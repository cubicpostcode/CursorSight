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

using CursorSight.Core.Platform;
using CursorSight.Core.Settings;
using CursorSight.Core.Speech;
using SkiaSharp;

namespace CursorSight.Core.Inspection;

public enum InspectMode
{
    /// <summary>Tiers 1-3 (accessibility, text recognition, color), each honoring its setting.</summary>
    Standard,

    /// <summary>Text recognition of the whole capture box ("read here").</summary>
    ReadText
}

/// <param name="IsPicture">The pointer is on a picture, which only vision AI can describe.</param>
/// <param name="Area">The whole picture on the screen, if known.</param>
public sealed record InspectionResult(string Text, string Tier, bool IsPicture = false, PixelRect? Area = null)
{
    public static readonly InspectionResult Empty = new(string.Empty, "None");
}

/// <summary>
/// Finds out what is under the pointer: Tier 1 accessibility, Tier 2 text recognition, Tier 3 color and brightness.
/// Tier 4, local vision AI, streams its answer and is run by the engine, which asks for the element first.
/// A password field ends the search: no tier may read it, whichever mode or settings are in use.
/// </summary>
public sealed class InspectionPipeline(IAccessibilityProbe? accessibility, IScreenCapture? capture, ITextRecognizer? ocr, Func<AppSettings> settings)
{
    private const int MaxPictureSide = 896;

    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromMilliseconds(1500);

    public ScreenCrop? CaptureAround(in CursorSnapshot snap, int boxSize)
    {
        if (capture == null) return null;
        PixelRect box = ScreenLayout.BoxAround(snap, boxSize);
        return capture.Capture(box) is { } bitmap ? new ScreenCrop(bitmap, snap.X - box.Left, snap.Y - box.Top) : null;
    }

    /// <summary>
    /// What vision AI gets to see: the whole picture when its place is known, because a square around the pointer could
    /// show no more than a cheek of a face. Otherwise a square of <paramref name="boxSize"/>. Large pictures are made smaller.
    /// </summary>
    public ScreenCrop? CapturePicture(in CursorSnapshot snap, PixelRect? area, int boxSize)
    {
        if (capture == null) return null;
        PixelRect box = ScreenLayout.BoxAround(snap, boxSize);
        if (area is { } a && a.Contains(snap.X, snap.Y))
        {
            int left = Math.Max(a.Left, snap.Screen.Left), top = Math.Max(a.Top, snap.Screen.Top);
            var visible = new PixelRect(left, top, Math.Min(a.Right, snap.Screen.Right) - left, Math.Min(a.Bottom, snap.Screen.Bottom) - top);
            // Small icons need their surroundings; an area as large as the screen is a page, not a picture.
            bool page = (long)visible.Width * visible.Height > (long)snap.Screen.Width * snap.Screen.Height * 9 / 10;
            if (Math.Min(visible.Width, visible.Height) >= 120 && !page) box = visible;
        }
        if (capture.Capture(box) is not { } bitmap) return null;
        int x = snap.X - box.Left, y = snap.Y - box.Top;
        double scale = (double)MaxPictureSide / Math.Max(bitmap.Width, bitmap.Height);
        if (scale >= 1) return new ScreenCrop(bitmap, x, y);
        using (bitmap)
        {
            var size = new SKImageInfo(Math.Max(1, (int)(bitmap.Width * scale)), Math.Max(1, (int)(bitmap.Height * scale)), SKColorType.Bgra8888, SKAlphaType.Opaque);
            return bitmap.Resize(size, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)) is { } small ? new ScreenCrop(small, (int)(x * scale), (int)(y * scale)) : null;
        }
    }

    /// <summary>The control at a point, or null within <paramref name="timeout"/> if its app does not answer.</summary>
    public async Task<AccessibleElement?> ElementAtAsync(int x, int y, TimeSpan timeout, CancellationToken ct)
    {
        if (accessibility == null) return null;
        try
        {
            // The token stops well-behaved probes; WaitAsync also abandons one that is stuck inside an unresponsive app.
            using var limited = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limited.CancelAfter(timeout);
            Task<AccessibleElement?> probe = Task.Run(() => accessibility.AtPointAsync(x, y, limited.Token), ct);
            return await probe.WaitAsync(timeout, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }
    }

    /// <summary>
    /// Inspects the area under the pointer. A <paramref name="crop"/> may be supplied to reuse an existing capture (the
    /// caller keeps ownership); otherwise one is taken when it is needed.
    /// </summary>
    public async Task<InspectionResult> InspectAsync(CursorSnapshot snap, ScreenCrop? crop, InspectMode mode, CancellationToken ct)
    {
        AppSettings s = settings();

        // Asked even when Tier 1 is switched off, because it is the only way to know that a field is protected.
        AccessibleElement? element = await ElementAtAsync(snap.X, snap.Y, ProbeTimeout, ct).ConfigureAwait(false);
        if (element is { IsProtected: true }) return new InspectionResult(Phrases.Element(element), "Accessibility");

        ScreenCrop? owned = null;
        try
        {
            PixelRect? area = element is { IsContainer: false } ? element.Bounds : null;
            bool picture = element is { IsPicture: true };
            if (mode == InspectMode.Standard && s.EnableUia && element is { IsContainer: false })
            {
                string text = Phrases.Element(element);
                if (text.Length > 0)
                {
                    // A link or button can be a photo as well. Only looked at when vision AI is there to describe it.
                    if (!picture && s.EnableOllama && !element.IsPlainText && await CropAsync().ConfigureAwait(false) is { } around) picture = PictureDetector.LooksLikePhoto(around, wide: false);
                    return new InspectionResult(text, "Accessibility", picture, area);
                }
            }

            bool wantText = mode == InspectMode.ReadText || s.EnableOcr;
            if (!wantText && !s.EnableColorFallback && !s.EnableOllama) return InspectionResult.Empty;

            ScreenCrop? c = await CropAsync().ConfigureAwait(false);
            if (mode == InspectMode.ReadText)
            {
                if (c == null) return new InspectionResult("Screen capture is unavailable.", "Text");
                string? all = ocr == null ? null : await ocr.AllTextAsync(c, ct).ConfigureAwait(false);
                return new InspectionResult(all switch
                {
                    null => "Text recognition is unavailable.",
                    "" => "No text found.",
                    _ => "Text: " + Phrases.EnsureSentence(all)
                }, "Text");
            }
            if (c == null) return InspectionResult.Empty;

            picture = picture || PictureDetector.LooksLikePhoto(c, wide: true);
            // Text recognition would read a caption beside the photo, or nonsense inside it.
            if (picture && s.EnableOllama) return new InspectionResult("Picture.", "Picture", true, area);

            if (wantText && ocr != null)
            {
                string? nearest = await ocr.NearestTextAsync(c, ct).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(nearest)) return new InspectionResult("Text: " + Phrases.EnsureSentence(nearest), "Text", picture, area);
            }
            ct.ThrowIfCancellationRequested();
            string color = s.EnableColorFallback ? ColorDescriber.Describe(c) : string.Empty;
            return color.Length > 0 ? new InspectionResult(color, "Color", picture, area) : new InspectionResult(string.Empty, "None", picture, area);
        }
        finally
        {
            owned?.Dispose();
        }

        async Task<ScreenCrop?> CropAsync() => crop ?? (owned ??= await Task.Run(() => CaptureAround(snap, s.CaptureBoxPx), ct).ConfigureAwait(false));
    }
}
