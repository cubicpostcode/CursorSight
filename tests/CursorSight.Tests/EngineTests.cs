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
using CursorSight.Core.Speech;
using SkiaSharp;

namespace CursorSight.Tests;

public sealed class EngineTests : IDisposable
{
    private static readonly MonitorInfo Left = new(new PixelRect(0, 0, 1000, 1000), true), Right = new(new PixelRect(1000, 0, 1000, 1000), false);
    private readonly FakePointer _pointer = new(Left, Right);
    private readonly FakeCapture _capture = new(SKColors.Red);
    private readonly FakeAccessibility _accessibility = new();
    private readonly FakeSpeech _speech = new();
    private readonly FakeInput _input = new();
    private readonly FakeOcr _ocr = new();
    private readonly AppSettings _settings = new();
    private readonly CursorSightEngine _engine;

    public EngineTests()
    {
        var platform = new PlatformServices
        {
            Name = "Test",
            Capabilities = new CapabilityReport(new Dictionary<Capability, CapabilityStatus> { [Capability.PointerTracking] = CapabilityStatus.Available }),
            Pointer = _pointer, Capture = _capture, Accessibility = _accessibility, Speech = _speech, Input = _input
        };
        _engine = new CursorSightEngine(platform, _settings, _ => { }, _ocr);
    }

    public void Dispose() => _engine.Dispose();
    private void Command(string words) => _engine.Execute(VoiceGrammar.Parse(words)!);

    // ---- inspection tiers

    [Fact]
    public void Tiers_run_in_order_and_stop_at_the_first_answer()
    {
        _accessibility.Element = new AccessibleElement("Save", "button");
        Command("what's here");
        Assert.Equal("Save button.", _speech.Next());
        Assert.Equal((0, 0), (_ocr.Calls, _capture.Captures));

        _accessibility.Element = new AccessibleElement("Main window", "window", IsContainer: true);
        Command("what's here");
        Assert.Equal("Red area, medium brightness, low contrast.", _speech.Next().Replace("dim", "medium brightness"));
        Assert.Equal(1, _ocr.Calls);
    }

    [Theory]
    [InlineData("what's here"), InlineData("read here"), InlineData("describe this")]
    public void A_password_field_is_never_captured_by_any_command(string words)
    {
        _accessibility.Element = new AccessibleElement("Password", "edit", "hunter2", IsProtected: true);
        _settings.EnableUia = false; // even with Tier 1 switched off
        _settings.EnableOllama = true;
        Command(words);
        string said = _speech.Next();
        Assert.Contains("password field", said);
        Assert.DoesNotContain("hunter2", said);
        Assert.Equal((0, 0), (_ocr.Calls, _capture.Captures));
    }

    [Fact]
    public async Task An_app_that_hangs_is_abandoned_in_time()
    {
        _accessibility.Delay = TimeSpan.FromSeconds(30);
        var pipeline = new InspectionPipeline(_accessibility, _capture, _ocr, () => _settings);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(await pipeline.ElementAtAsync(1, 1, TimeSpan.FromMilliseconds(100), CancellationToken.None));
        Assert.True(watch.ElapsedMilliseconds < 5000);
    }

    // ---- voice moves

    [Fact]
    public void Go_to_uses_bottom_up_percentages_on_the_current_screen()
    {
        Command("go to x thirty y seventy");
        Assert.Equal(new PixelPoint(300, 300), _pointer.Position);
        Assert.StartsWith("X 30%, Y 70%.", _speech.Next());
    }

    [Fact]
    public void Steps_stop_at_the_edge_then_cross_to_the_next_screen()
    {
        _pointer.Position = new PixelPoint(950, 500);
        Command("move right");
        Assert.Equal(999, _pointer.Position.X);
        Assert.StartsWith("X 100%", _speech.Next());
        Command("move right");
        Assert.Equal(1000, _pointer.Position.X);
        Assert.StartsWith("Right screen. X 0%", _speech.Next());
        Command("move up ninety percent");
        _speech.Next();
        Command("move up");
        Assert.Equal("Top edge of the right screen.", _speech.Next());
    }

    [Fact]
    public void Screens_can_be_reached_by_name()
    {
        Command("next screen");
        Assert.Equal(1100, _pointer.Position.X, 1.0);
        _speech.Next();
        Command("main screen");
        Assert.Equal(100, _pointer.Position.X, 1.0);
        _speech.Next();
        Command("screen six");
        Assert.StartsWith("There is no screen six. This computer has 2 screens", _speech.Next());
    }

    // ---- keys, clicks, confirmation

    [Fact]
    public void Keys_are_not_sent_to_windows_that_cannot_receive_them()
    {
        Command("press tab twice");
        Assert.Equal(["tabx2"], _input.Log);
        _input.Window = _input.Window with { CanReceive = false };
        Command("enter");
        Assert.Single(_input.Log);
        Assert.Contains("can't receive keys", _speech.Next());
    }

    [Fact]
    public void Clicks_say_what_was_clicked()
    {
        _accessibility.Element = new AccessibleElement("Save", "button");
        Command("double click");
        Assert.Equal("Double-clicked Save button.", _speech.Next());
        Assert.Equal(["Leftx2"], _input.Log);
    }

    [Fact]
    public void Closing_never_touches_the_desktop_and_exit_needs_yes()
    {
        var requests = new List<UiRequest>();
        _engine.UiRequested += requests.Add;
        _input.Window = _input.Window with { IsDesktop = true };
        Command("close window");
        Assert.Equal("There is no window to close.", _speech.Next());
        Assert.Empty(_input.Log);

        Command("exit cursor sight");
        Command("no");
        Command("yes");
        Assert.DoesNotContain(UiRequest.Exit, requests);
        Command("exit cursor sight");
        Command("yes");
        Assert.Contains(UiRequest.Exit, requests);
    }

    [Fact]
    public void Without_a_pointer_whats_here_reads_the_focus()
    {
        var speech = new FakeSpeech();
        using var engine = new CursorSightEngine(new PlatformServices
        {
            Name = "No pointer", Capabilities = new CapabilityReport(new Dictionary<Capability, CapabilityStatus>()),
            Accessibility = new FakeAccessibility { Focused = new AccessibleElement("OK", "button") }, Speech = speech
        }, new AppSettings(), _ => { }, new FakeOcr());
        engine.WhatsHere();
        Assert.Equal("OK button.", speech.Next());
        engine.WhereAmI();
        Assert.Contains("not available", speech.Next());
        engine.TalkNow();
        Assert.Equal("Not implemented on this system yet.", speech.Next());
    }

    [Fact]
    public void Tracking_announces_once_when_the_pointer_rests()
    {
        _settings.PollIntervalMs = 20;
        _settings.DwellMs = 100;
        _accessibility.Element = new AccessibleElement("Save", "button");
        _engine.Start();
        Assert.Equal("X 10%, Y 90%. Save button.", _speech.Next());
        Assert.True(_speech.IsQuietFor(900));
    }

    // ---- tracker rules

    [Fact]
    public void Tracker_reports_dwell_recheck_ticks_and_own_moves()
    {
        var layout = new ScreenLayout([Left, Right]);
        CursorSnapshot At(int x) => layout.Snapshot(new PixelPoint(x, 500))!.Value;
        var t = new PointerTracker();
        var s = new AppSettings();
        Assert.Equal(TrackerSignals.Moved, t.Update(At(100), 0, s, false));
        Assert.Equal(TrackerSignals.None, t.Update(At(100), 200, s, false));
        Assert.Equal(TrackerSignals.Dwell, t.Update(At(100), 250, s, false));
        Assert.Equal(TrackerSignals.None, t.Update(At(100), 700, s, false));
        Assert.Equal(TrackerSignals.Recheck, t.Update(At(100), 750, s, false));
        Assert.True(t.Update(At(100), 1250, s, false).HasFlag(TrackerSignals.LongDwell));
        Assert.Equal(TrackerSignals.Moved | TrackerSignals.Tick, t.Update(At(210), 1300, s, false));
        Assert.True(t.Update(At(1210), 1350, s, false).HasFlag(TrackerSignals.CrossedScreen));
        Assert.Equal(TrackerSignals.Moved, t.Update(At(500), 1400, s, true));
        Assert.Equal(TrackerSignals.None, t.Update(At(500), 1700, s, false));
    }
}
