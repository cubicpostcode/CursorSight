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

using CursorSight.Core.Engine;
using CursorSight.Core.Geometry;
using CursorSight.Core.Inspection;
using CursorSight.Core.Platform;
using CursorSight.Core.Settings;
using CursorSight.Core.Vision;
using SkiaSharp;

namespace CursorSight.Tests;

/// <summary>A drawn face with a hat, with the fine noise of a photo, at a fixed place on a flat page.</summary>
internal sealed class FaceCapture : IScreenCapture
{
    public static readonly PixelRect Place = new(200, 200, 500, 500);
    private readonly SKBitmap _screen = new(new SKImageInfo(1000, 1000, SKColorType.Bgra8888, SKAlphaType.Opaque));
    public PixelRect Last;

    public FaceCapture()
    {
        using var canvas = new SKCanvas(_screen);
        canvas.Clear(SKColors.White);
        void Oval(float x, float y, float w, float h, SKColor c) { using var p = new SKPaint { Color = c, IsAntialias = true }; canvas.DrawOval(x, y, w, h, p); }
        void Box(float x, float y, float w, float h, SKColor c) { using var p = new SKPaint { Color = c }; canvas.DrawRect(x, y, w, h, p); }
        Box(200, 200, 500, 500, new SKColor(120, 170, 210));                             // sky
        Box(330, 600, 240, 100, new SKColor(60, 90, 60));                                // shoulders
        Oval(450, 480, 110, 145, new SKColor(224, 172, 140));                            // face
        Oval(410, 460, 17, 10, SKColors.White); Oval(490, 460, 17, 10, SKColors.White);  // eyes
        Oval(410, 460, 7, 7, new SKColor(60, 40, 20)); Oval(490, 460, 7, 7, new SKColor(60, 40, 20));
        Oval(450, 505, 12, 18, new SKColor(200, 145, 115));                              // nose
        Oval(450, 560, 38, 11, new SKColor(170, 60, 60));                                // mouth
        Box(360, 250, 180, 130, new SKColor(110, 60, 30));                               // hat
        Box(300, 370, 300, 26, new SKColor(90, 45, 20));
        var random = new Random(1);
        for (int y = Place.Top; y < Place.Bottom; y++)
        {
            for (int x = Place.Left; x < Place.Right; x++)
            {
                SKColor c = _screen.GetPixel(x, y);
                byte N(byte v) => (byte)Math.Clamp(v + random.Next(-7, 8), 0, 255);
                _screen.SetPixel(x, y, new SKColor(N(c.Red), N(c.Green), N(c.Blue)));
            }
        }
    }

    public SKBitmap? Capture(PixelRect r)
    {
        Last = r;
        return FrameTools.Crop(_screen, SKRectI.Create(r.Left, r.Top, r.Width, r.Height));
    }
}

public sealed class PictureTests : IDisposable
{
    private readonly FakePointer _pointer = new(new MonitorInfo(new PixelRect(0, 0, 1000, 1000), true)) { Position = new PixelPoint(450, 480) };
    private readonly FaceCapture _capture = new();
    private readonly FakeAccessibility _accessibility = new() { Element = new AccessibleElement("photo.jpg", "graphic", IsPicture: true, Bounds: FaceCapture.Place) };
    private readonly FakeSpeech _speech = new();
    private readonly FakeOllama _server = new();
    private readonly AppSettings _settings = new() { EnableOllama = true };
    private readonly CursorSightEngine _engine;

    public PictureTests()
    {
        _settings.OllamaEndpoint = $"http://127.0.0.1:{_server.Port}";
        _engine = new CursorSightEngine(new PlatformServices
        {
            Name = "Test",
            Capabilities = new CapabilityReport(new Dictionary<Capability, CapabilityStatus> { [Capability.PointerTracking] = CapabilityStatus.Available }),
            Pointer = _pointer, Capture = _capture, Accessibility = _accessibility, Speech = _speech
        }, _settings, _ => { }, new FakeOcr("caption"));
    }

    public void Dispose() { _engine.Dispose(); _server.Dispose(); }

    [Fact]
    public void Resting_on_a_picture_describes_all_of_it_once()
    {
        _engine.Start();
        Assert.Contains("photo.jpg graphic.", _speech.Next(), StringComparison.Ordinal);
        Assert.Equal("A red square.", _speech.Next());
        Assert.Equal(FaceCapture.Place, _capture.Last);

        _pointer.Position = new PixelPoint(600, 300); // another part of the same picture
        Assert.Contains("photo.jpg graphic.", _speech.Next(), StringComparison.Ordinal);
        Assert.True(_speech.IsQuietFor(1500));
    }

    [Fact]
    public void A_photo_without_any_accessibility_is_recognized()
    {
        _accessibility.Element = null;
        _engine.WhatsHere();
        Assert.Equal("Picture.", _speech.Next());
        Assert.Equal("A red square.", _speech.Next());
    }

    [Fact]
    public void A_photo_inside_a_link_is_described_after_its_name()
    {
        _accessibility.Element = new AccessibleElement("Read more", "link", Bounds: FaceCapture.Place);
        _engine.WhatsHere();
        Assert.Equal("Read more link.", _speech.Next());
        Assert.Equal("A red square.", _speech.Next());
    }

    [Fact]
    public void Moving_on_does_not_stop_the_model_from_loading()
    {
        var loaded = new TaskCompletionSource();
        (_server.Loaded, _server.ChatGate) = (false, loaded.Task);
        _engine.WhatsHere();
        Assert.Equal("photo.jpg graphic.", _speech.Next());
        Assert.StartsWith("Loading the vision model", _speech.Next(), StringComparison.Ordinal);
        _pointer.Position = new PixelPoint(600, 300);
        _engine.WhatsHere();
        Assert.Equal("photo.jpg graphic.", _speech.Next());
        Assert.True(_speech.IsQuietFor(300));
        loaded.SetResult();
        Assert.Equal("A red square.", _speech.Next());
        Assert.Equal(2, _server.Requests.Count(r => r == "/api/chat")); // one load, one description
    }

    [Fact]
    public void Without_vision_AI_the_way_to_it_is_said()
    {
        _settings.EnableOllama = false;
        _engine.WhatsHere();
        Assert.Equal("photo.jpg graphic.", _speech.Next());
        Assert.Contains("Set Up Vision AI", _speech.Next(), StringComparison.Ordinal);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void A_password_field_over_a_photo_stays_private()
    {
        _accessibility.Element = new AccessibleElement("Password", "edit", IsProtected: true, IsPicture: true, Bounds: FaceCapture.Place);
        _engine.WhatsHere();
        Assert.Contains("not read", _speech.Next(), StringComparison.Ordinal);
        Assert.True(_speech.IsQuietFor(800));
        Assert.Equal(default, _capture.Last);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void Text_flat_areas_and_gradients_are_not_photos()
    {
        using var bitmap = new SKBitmap(new SKImageInfo(250, 250, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var crop = new ScreenCrop(bitmap, 125, 125);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        Assert.False(PictureDetector.LooksLikePhoto(crop, wide: true));
        using var font = new SKFont(SKTypeface.Default, 14);
        using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        for (int y = 14; y < 250; y += 17) canvas.DrawText("The quick brown fox jumps over the lazy dog", 0, y, font, ink);
        Assert.False(PictureDetector.LooksLikePhoto(crop, wide: true));
        using var shade = new SKPaint { Shader = SKShader.CreateLinearGradient(default, new SKPoint(0, 250), [SKColors.Navy, SKColors.SkyBlue], SKShaderTileMode.Clamp) };
        canvas.DrawRect(0, 0, 250, 250, shade);
        Assert.False(PictureDetector.LooksLikePhoto(crop, wide: true));
    }

    /// <summary>Only by hand, with the owner's consent, like the test in VisionSetupTests.</summary>
    [Fact]
    public void Real_Ollama_sees_a_face_with_a_hat()
    {
        string model = Environment.GetEnvironmentVariable("CURSORSIGHT_REAL_OLLAMA") ?? string.Empty;
        Assert.SkipWhen(model.Length == 0, "Needs CURSORSIGHT_REAL_OLLAMA");
        (_settings.OllamaEndpoint, _settings.OllamaModel) = (AppSettings.DefaultOllamaEndpoint, model);
        string all = string.Empty;
        foreach (PixelPoint p in new[] { new PixelPoint(450, 490), new PixelPoint(450, 300) })
        {
            _pointer.Position = p;
            _engine.WhatsHere();
            string heard = string.Empty;
            // Its name, perhaps a word about loading, then the description.
            bool described = false;
            while (_speech.TryNext(TimeSpan.FromSeconds(described ? 4 : 90), out string? said))
            {
                heard += said + " ";
                described = !said!.Contains("graphic", StringComparison.Ordinal) && !said.StartsWith("Loading", StringComparison.Ordinal);
            }
            TestContext.Current.TestOutputHelper?.WriteLine($"{p}: {heard}");
            all += heard;
        }
        // On a page that says nothing about its pictures.
        _accessibility.Element = null;
        _engine.WhatsHere();
        while (_speech.TryNext(TimeSpan.FromSeconds(8), out string? said)) TestContext.Current.TestOutputHelper?.WriteLine("Unnamed: " + said);
        Assert.Contains("hat", all, StringComparison.OrdinalIgnoreCase);
    }
}
