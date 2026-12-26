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

using System.Collections.Concurrent;
using CursorSight.Core.Geometry;
using CursorSight.Core.Inspection;
using CursorSight.Core.Platform;
using CursorSight.Core.Settings;
using CursorSight.Core.Speech;
using SkiaSharp;

namespace CursorSight.Tests;

internal sealed class FakePointer(params MonitorInfo[] monitors) : IPointer
{
    public PixelPoint Position = new(100, 100);
    public PixelPoint? GetPosition() => Position;
    public bool MoveTo(int x, int y)
    {
        // Real systems hold the pointer inside the desktop.
        PixelRect s = (new ScreenLayout(monitors).ScreenAt(x, y) ?? default).Bounds;
        Position = new PixelPoint(Math.Clamp(x, s.Left, s.Right - 1), Math.Clamp(y, s.Top, s.Bottom - 1));
        return true;
    }
    public bool IsButtonDown() => false;
    public IReadOnlyList<MonitorInfo> GetMonitors() => monitors;
}

internal sealed class FakeCapture(SKColor color) : IScreenCapture
{
    public int Captures;
    public SKBitmap? Capture(PixelRect region)
    {
        Interlocked.Increment(ref Captures);
        var b = new SKBitmap(new SKImageInfo(region.Width, region.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        b.Erase(color);
        return b;
    }
}

/// <summary>A drawn screen with a blue circle and the words "Save changes".</summary>
internal sealed class DrawnCapture : IScreenCapture
{
    public SKBitmap? Capture(PixelRect region)
    {
        var b = new SKBitmap(new SKImageInfo(region.Width, region.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(b);
        using var blue = new SKPaint { Color = SKColors.Blue, IsAntialias = true };
        using var black = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        using var font = new SKFont(TestFont.Typeface, 40);
        canvas.Clear(SKColors.White);
        canvas.DrawCircle(region.Width / 2f, region.Height / 2f, 90, blue);
        canvas.DrawText("Save changes", 60, 80, font, black);
        return b;
    }
}

internal sealed class FakeAccessibility : IAccessibilityProbe
{
    public AccessibleElement? Element, Focused;
    public TimeSpan Delay;
    public async Task<AccessibleElement?> AtPointAsync(int x, int y, CancellationToken ct)
    {
        // Ignores the token on purpose: some apps really do hang.
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, CancellationToken.None);
        return Element;
    }
    public Task<AccessibleElement?> FocusedAsync(CancellationToken ct) => Task.FromResult(Focused);
    public bool IsScreenReaderRunning() => false;
}

internal sealed class FakeOcr(string? text = "") : ITextRecognizer
{
    public int Calls;
    public bool IsAvailable => true;
    public Task<string?> NearestTextAsync(ScreenCrop crop, CancellationToken ct) { Interlocked.Increment(ref Calls); return Task.FromResult(text); }
    public Task<string?> AllTextAsync(ScreenCrop crop, CancellationToken ct) => NearestTextAsync(crop, ct);
    public void Dispose() { }
}

internal sealed class FakeSpeech : ISpeechOutput
{
    private readonly BlockingCollection<string> _said = [];
    public bool IsAvailable => true;
    public bool IsSpeaking => false;
    public IReadOnlyList<string> GetVoiceNames() => [];
    public void Apply(AppSettings settings) { }
    public void Speak(Utterance u) => _said.Add(Phrases.ToPlainText(u));
    public void Enqueue(string text) => _said.Add(text);
    public void Stop() { }
    public void Dispose() { }

    /// <summary>The next thing said, failing the test if nothing is said in time.</summary>
    public string Next() => _said.TryTake(out string? s, TimeSpan.FromSeconds(5)) ? s : throw new TimeoutException("Nothing was spoken.");
    public bool TryNext(TimeSpan wait, out string? said) => _said.TryTake(out said, wait);
    public bool IsQuietFor(int ms) => !_said.TryTake(out _, ms);
}

internal sealed class FakeInput : IInputController
{
    public ForegroundWindow Window = new("Notes", true, false, false);
    public List<string> Log = [];
    public bool Click(PointerButton button, int clicks) { Log.Add($"{button}x{clicks}"); return true; }
    public bool PressKey(string keyId, int count) { Log.Add($"{keyId}x{count}"); return true; }
    public ForegroundWindow GetForegroundWindow() => Window;
}

/// <summary>A font with letters. On some GNU/Linux systems the default one has none, and the tests would draw blank pictures.</summary>
internal static class TestFont
{
    public static readonly SKTypeface Typeface = SKFontManager.Default.MatchCharacter('S') ?? SKTypeface.Default;
}
