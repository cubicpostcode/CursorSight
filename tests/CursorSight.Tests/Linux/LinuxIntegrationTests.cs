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

using System.Diagnostics;
using CursorSight.Core.Geometry;
using CursorSight.Core.Platform;
using CursorSight.Core.Settings;
using CursorSight.Core.Speech;
using CursorSight.Platform.Linux;
using SkiaSharp;

namespace CursorSight.Tests.Linux;

/// <summary>
/// Checks the GNU/Linux layer against a real X server, window manager, AT-SPI bus and GTK app. Run through
/// tests/linux/run-integration.sh; skipped everywhere else.
/// </summary>
[Collection("Linux desktop")]
public sealed class LinuxIntegrationTests : IAsyncLifetime
{
    // The sample window is at 100,100 and its controls start at 20,20 with a step of 80.
    private PixelRect _window;
    private PlatformServices _p = null!;

    public async ValueTask InitializeAsync()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("CURSORSIGHT_INTEGRATION") == "1", "Needs tests/linux/run-integration.sh");
        _p = await LinuxPlatform.CreateAsync();
        string[] parts = Run("xdotool", "search --name ^CursorSight.sample$ getwindowgeometry --shell").Split('\n');
        int Value(string key) => int.Parse(parts.First(l => l.StartsWith(key + "=", StringComparison.Ordinal))[(key.Length + 1)..]);
        _window = new PixelRect(Value("X"), Value("Y"), Value("WIDTH"), Value("HEIGHT"));
    }

    public ValueTask DisposeAsync()
    {
        _p?.Dispose();
        return ValueTask.CompletedTask;
    }

    private static string Run(string file, string arguments)
    {
        using Process p = Process.Start(new ProcessStartInfo(file, arguments) { RedirectStandardOutput = true })!;
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return output;
    }

    private PixelPoint Control(int index) => new(_window.Left + 60, _window.Top + 50 + index * 80);
    private static string Log() => File.ReadAllText(Environment.GetEnvironmentVariable("CURSORSIGHT_SAMPLE_LOG")!);

    private async Task<AccessibleElement?> At(int index)
    {
        PixelPoint c = Control(index);
        Assert.True(_p.Pointer!.MoveTo(c.X, c.Y));
        return await _p.Accessibility!.AtPointAsync(c.X, c.Y, CancellationToken.None);
    }

    private static async Task Eventually(Func<bool> condition, string what)
    {
        for (int i = 0; i < 50; i++)
        {
            if (condition()) return;
            await Task.Delay(100);
        }
        Assert.Fail("Timed out waiting for: " + what);
    }

    [Fact]
    public void Everything_is_available_on_x11()
    {
        Assert.Equal("GNU/Linux, X11", _p.Name);
        // Without a compositor the rulers would cover the screen in black, so they must be reported as unavailable.
        bool compositor = Environment.GetEnvironmentVariable("CURSORSIGHT_COMPOSITOR") == "1";
        Assert.Equal(compositor, _p.Overlay!.CanShowOverlay);
        Capability[] missing = compositor ? [] : [Capability.Overlay];
        Assert.Equal(missing, _p.Capabilities.All.Where(c => c.Status.Level == SupportLevel.Unavailable).Select(c => c.Capability));
    }

    [Fact]
    public void Pointer_and_screens()
    {
        Assert.Equal(new PixelRect(0, 0, 1280, 800), Assert.Single(_p.Pointer!.GetMonitors()).Bounds);
        Assert.True(_p.Pointer.MoveTo(640, 200));
        Assert.Equal(new PixelPoint(640, 200), _p.Pointer.GetPosition());
        Assert.False(_p.Pointer.IsButtonDown());
    }

    [Fact]
    public async Task Empty_desktop_has_no_control_and_no_error()
    {
        _p.Pointer!.MoveTo(1200, 750);
        Assert.Null(await _p.Accessibility!.AtPointAsync(1200, 750, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Controls_under_the_pointer_are_named()
    {
        Assert.StartsWith("Save ", Phrases.Element((await At(0))!));
        AccessibleElement name = (await At(1))!;
        Assert.Equal(("Name", "John"), (name.Name, name.Value));
        AccessibleElement check = (await At(3))!;
        Assert.Equal(("Wrap text", "checked"), (check.Name, check.State));
    }

    [Fact]
    public async Task A_real_password_field_is_protected()
    {
        AccessibleElement e = (await At(2))!;
        Assert.True(e.IsProtected);
        Assert.Equal(string.Empty, e.Value);
        Assert.DoesNotContain("hunter2", Phrases.Element(e));
    }

    [Fact]
    public async Task Clicks_and_keys_reach_the_app_and_focus_is_read()
    {
        Assert.Equal("CursorSight sample", _p.Input!.GetForegroundWindow().Title);
        await At(0);
        Assert.True(_p.Input.Click(PointerButton.Left, 1));
        await Eventually(() => Log().Contains("clicked"), "the click");
        Assert.True(_p.Input.PressKey("tab", 1));
        await Eventually(() => Log().TrimEnd().EndsWith("focus 1", StringComparison.Ordinal), "focus on the name field");
        await Task.Delay(300);
        Assert.Equal("Name", (await _p.Accessibility!.FocusedAsync(CancellationToken.None))?.Name);
        Assert.True(_p.Input.PressKey("shift tab", 1));
        await Eventually(() => Log().TrimEnd().EndsWith("focus 0", StringComparison.Ordinal), "focus back on the button");
    }

    [Fact]
    public void Screen_capture_returns_real_pixels()
    {
        using SKBitmap window = _p.Capture!.Capture(new PixelRect(_window.Left, _window.Top, 200, 200))!;
        Assert.Equal((200, 200), (window.Width, window.Height));
        Assert.True(window.Pixels.Distinct().Count() > 5);
        Assert.All(window.Pixels.Take(50), p => Assert.Equal(255, p.Alpha));
        Assert.Null(_p.Capture.Capture(new PixelRect(1200, 700, 200, 200)));
    }

    [Fact]
    public async Task Global_shortcuts_fire()
    {
        var pressed = new List<GlobalShortcut>();
        _p.Shortcuts!.Pressed += pressed.Add;
        _p.Shortcuts.Register();
        Assert.Empty(_p.Shortcuts.Problems);
        Assert.Equal("Control+Alt+P", _p.Shortcuts.PauseKey);
        Run("xdotool", "key ctrl+alt+Return");
        Run("xdotool", "key ctrl+alt+space");
        Run("xdotool", "key ctrl+alt+p");
        await Eventually(() => pressed.Count == 3, "three shortcuts");
        Assert.Equal([GlobalShortcut.WhatsHere, GlobalShortcut.Talk, GlobalShortcut.Pause], pressed);
        if (Environment.GetEnvironmentVariable("CURSORSIGHT_DESKTOP") == "gnome") return; // GNOME uses Escape itself.
        Run("xdotool", "key ctrl+alt+Escape");
        await Eventually(() => pressed.Count == 4, "the second key for pause");
    }

    /// <summary>Says something into the test microphone, with a synthetic voice.</summary>
    private static void SayAloud(string text)
    {
        string file = Path.GetTempFileName();
        using (Process p = Process.Start(new ProcessStartInfo("espeak-ng", ["-v", "en-gb", "-s", "140", "-w", file, text]))!) p.WaitForExit();
        Run("paplay", "--device=mouth " + file);
        File.Delete(file);
    }

    [Fact]
    public async Task Spoken_commands_are_understood()
    {
        IVoiceRecognizer voice = _p.Voice!;
        var heard = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var problems = new List<string>();
        voice.CommandRecognized += c => heard.Enqueue(c.Phrase);
        voice.Failed += problems.Add;

        // Push to talk: one command for each press, and the microphone closes by itself.
        Assert.True(voice.SetMode(MicrophoneMode.PushToTalk, out string? error), error);
        Assert.False(voice.IsListening);
        Assert.True(voice.Toggle());
        await Eventually(() => voice.IsListening, "the microphone to open");
        SayAloud("go to x thirty y seventy");
        await Eventually(() => !voice.IsListening && !heard.IsEmpty, "the first command");
        Assert.Equal("go to x thirty y seventy", Assert.Single(heard));
        SayAloud("tab");
        await Task.Delay(700);
        Assert.Single(heard);

        // A spoken question: listens only after CursorSight has finished asking.
        heard.Clear();
        _p.Speech!.Apply(new AppSettings());
        bool early = false;
        voice.ListeningChanged += on => early |= on && _p.Speech.IsSpeaking;
        _p.Speech.Speak(new Utterance("Exit CursorSight? Say yes or no."));
        voice.ListenAfterSpeech();
        Assert.False(voice.IsListening);
        await Eventually(() => voice.IsListening, "listening for the answer");
        SayAloud("yes");
        await Eventually(() => !heard.IsEmpty, "the answer");
        Assert.Equal("yes", Assert.Single(heard));
        Assert.False(early);
        await Eventually(() => !voice.IsListening, "the microphone to close");

        // Always listening: every command, but nothing from ordinary talk or from CursorSight's own voice.
        heard.Clear();
        Assert.True(voice.SetMode(MicrophoneMode.AlwaysListening, out error), error);
        await Eventually(() => voice.IsListening, "the microphone to open");
        SayAloud("please send the report to my manager before lunch");
        await Task.Delay(2000);   // Without a pause, talk and command are one sentence, which is ignored.
        SayAloud("move right twenty pixels");
        await Eventually(() => heard.Count == 1, "the move");
        SayAloud("press back space");
        await Eventually(() => heard.Count == 2, "backspace");
        _p.Speech.Speak(new Utterance("This is a long sentence from CursorSight itself, which goes on for quite some time while the test speaks. It has several parts, so that it does not end too early."));
        await Eventually(() => _p.Speech.IsSpeaking, "CursorSight's voice");
        SayAloud("page down");
        Assert.True(_p.Speech.IsSpeaking);
        await Task.Delay(1000);
        _p.Speech.Stop();
        await Eventually(() => !_p.Speech.IsSpeaking, "silence");
        await Task.Delay(1200);
        SayAloud("where am i");
        await Eventually(() => heard.Count == 3, "the last command");
        Assert.Equal(["move right twenty pixels", "press backspace", "where am i"], heard);

        Assert.False(voice.Toggle());   // Muted.
        await Eventually(() => !voice.IsListening, "the microphone to close");
        Assert.True(voice.SetMode(MicrophoneMode.Off, out _));
        Assert.False(voice.IsRunning);
        Assert.Empty(problems);
    }

    [Fact]
    public void Without_a_microphone_the_reason_is_given()
    {
        // The sound server then offers the sound of the loudspeakers instead.
        Run("pactl", "set-default-source speaker.monitor");
        try
        {
            Assert.False(_p.Voice!.SetMode(MicrophoneMode.PushToTalk, out string? error));
            Assert.Equal("No microphone was found.", error);
            Assert.False(_p.Voice.IsRunning);
        }
        finally { Run("pactl", "set-default-source microphone"); }
        Assert.True(_p.Voice.SetMode(MicrophoneMode.PushToTalk, out _));
    }

    [Fact]
    public async Task Speech_and_sound_are_accepted_by_the_services()
    {
        Assert.NotEmpty(_p.Speech!.GetVoiceNames());
        _p.Speech.Apply(new AppSettings());
        _p.Speech.Speak(new Utterance("This sentence is long enough to still be speaking <&> when it is checked.", "X 1%, Y 99%.", 99, true));
        await Eventually(() => _p.Speech.IsSpeaking, "speech to begin");
        _p.Speech.Stop();
        await Eventually(() => !_p.Speech.IsSpeaking, "speech to stop");
        _p.Audio!.Play(Core.Audio.ToneBuilder.BuildTickWav(50, 50, 40));
        Assert.True(_p.Speech.IsAvailable);
    }
}
