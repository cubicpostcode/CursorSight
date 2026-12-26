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

using CursorSight.Core.Geometry;
using CursorSight.Core.Inspection;
using CursorSight.Core.Platform;
using CursorSight.Core.Speech;
using CursorSight.Platform.Linux;
using CursorSight.Platform.Linux.Wayland;

namespace CursorSight.Tests.Linux;

/// <summary>
/// Checks the Wayland layer against real GNOME, its permission questions and PipeWire. Run through tests/linux/run-wayland.sh,
/// where approve.py answers each question once: from the second test on, the remembered permission must be enough.
/// </summary>
[Collection("Linux desktop")]
public sealed class WaylandIntegrationTests : IAsyncLifetime
{
    private PlatformServices _p = null!;

    public async ValueTask InitializeAsync()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("CURSORSIGHT_INTEGRATION") == "wayland", "Needs tests/linux/run-wayland.sh");
        _p = await LinuxPlatform.CreateAsync();
        // This desktop has no mouse and no keyboard until the first event of each. Apps notice them only after that event.
        Assert.True(_p.Pointer!.MoveTo(700, 700));
        Assert.True(((WaylandDesktop)_p.Input!).PressWith([], 0xFFE1));
        await Task.Delay(700);
    }

    public ValueTask DisposeAsync()
    {
        // For whoever has to find out why a test failed.
        if (TestContext.Current.TestState?.Result == TestResult.Failed && Environment.GetEnvironmentVariable("CURSORSIGHT_PICTURES") is { Length: > 0 } folder && _p?.Capture?.Capture(new PixelRect(0, 0, 1280, 800)) is { } screen)
        {
            using FileStream file = File.Create(Path.Combine(folder, TestContext.Current.TestMethod!.MethodName + ".png"));
            screen.Encode(file, SkiaSharp.SKEncodedImageFormat.Png, 90);
            screen.Dispose();
        }
        _p?.Dispose();
        return ValueTask.CompletedTask;
    }

    // The sample window fills the screen. Its controls start at 20,20 with a step of 80.
    private static PixelPoint Control(int index) => new(80, 50 + index * 80);
    private static string Log() => File.ReadAllText(Environment.GetEnvironmentVariable("CURSORSIGHT_SAMPLE_LOG")!);

    private static async Task Eventually(Func<bool> condition, string what)
    {
        for (int i = 0; i < 50; i++)
        {
            if (condition()) return;
            await Task.Delay(100);
        }
        Assert.Fail("Timed out waiting for: " + what);
    }

    private void ClickOn(int control)
    {
        PixelPoint c = Control(control);
        Assert.True(_p.Pointer!.MoveTo(c.X, c.Y));
        Assert.True(_p.Input!.Click(PointerButton.Left, 1));
    }

    [Fact]
    public void What_the_user_allowed_is_available()
    {
        Assert.Equal("GNU/Linux, Wayland", _p.Name);
        foreach ((Capability c, CapabilityStatus s) in _p.Capabilities.All) TestContext.Current.TestOutputHelper!.WriteLine($"{c}: {s.Level} {s.Detail}");
        Capability[] missing = [Capability.AccessibleObjects, Capability.Overlay, Capability.EdgeWrap];
        Assert.Equal(missing, _p.Capabilities.All.Where(c => c.Status.Level == SupportLevel.Unavailable).Select(c => c.Capability));
    }

    [Fact]
    public void Pointer_and_screens()
    {
        Assert.Equal(new PixelRect(0, 0, 1280, 800), Assert.Single(_p.Pointer!.GetMonitors()).Bounds);
        foreach (var p in new PixelPoint[] { new(640, 200), new(0, 0), new(1279, 799), new(333, 444) })
        {
            Assert.True(_p.Pointer.MoveTo(p.X, p.Y));
            Assert.Equal(p, _p.Pointer.GetPosition());
        }
        Assert.False(_p.Pointer.MoveTo(1280, 10));
    }

    [Fact]
    public async Task The_screen_is_captured_in_the_right_place()
    {
        ClickOn(0);
        await Task.Delay(500, TestContext.Current.CancellationToken);
        using var part = new ScreenCrop(_p.Capture!.Capture(new PixelRect(20, 20, 300, 60))!, 150, 30);
        using var ocr = new OcrEngine();
        Assert.Contains("Save", await ocr.AllTextAsync(part, TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Null(_p.Capture.Capture(new PixelRect(5000, 0, 10, 10)));
    }

    [Fact]
    public async Task Clicks_and_keys_arrive()
    {
        int clicks = Log().Split("clicked").Length;
        ClickOn(0);
        await Eventually(() => Log().Split("clicked").Length > clicks, "the click");
        int focus = Log().Split("focus 1").Length;
        Assert.True(_p.Input!.PressKey("tab", 1));
        await Eventually(() => Log().Split("focus 1").Length > focus, "the Tab key");
        Assert.Equal("CursorSight sample", _p.Input.GetForegroundWindow().Title);
    }

    [Fact]
    public async Task Nothing_is_read_while_a_password_field_has_the_focus()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ClickOn(2);
        await Eventually(() => _p.Accessibility!.AtPointAsync(80, 50, ct).GetAwaiter().GetResult() is { IsProtected: true, Value: "" }, "the password field");
        ClickOn(0);
        await Eventually(() => _p.Accessibility!.AtPointAsync(80, 50, ct).GetAwaiter().GetResult() == null, "the other control");
        Assert.StartsWith("Save", Phrases.Element((await _p.Accessibility!.FocusedAsync(ct))!), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Shortcuts_work_in_other_apps()
    {
        Assert.Empty(_p.Shortcuts!.Problems);
        Assert.Equal(["Control+Alt+Space", "Control+Alt+Enter", "Control+Alt+P"], [_p.Shortcuts.TalkKey, _p.Shortcuts.WhatsHereKey, _p.Shortcuts.PauseKey]);
        var pressed = new List<GlobalShortcut>();
        _p.Shortcuts.Pressed += s => { lock (pressed) pressed.Add(s); };
        var desktop = (WaylandDesktop)_p.Input!;
        foreach (int key in new[] { 0x20, 0xFF0D, 0x70 }) Assert.True(desktop.PressWith([0xFFE3, 0xFFE9], key));
        await Eventually(() => { lock (pressed) return pressed.Count == 3; }, "three shortcuts");
        Assert.Equal([GlobalShortcut.Talk, GlobalShortcut.WhatsHere, GlobalShortcut.Pause], pressed);
    }
}

public sealed class WaylandRuleTests
{
    [Theory]
    [InlineData(0u, false, true)]
    [InlineData(1u, false, false)]
    [InlineData(2u, false, false)]
    [InlineData(21845u, true, true)] // GNOME 48
    public void Shortcuts_that_were_bound_count_whatever_the_code_says(uint code, bool listed, bool accepted) => Assert.Equal(accepted, PortalSession.Accepted(code, listed));

    [Fact]
    public void Scaled_screens_keep_their_pixels_and_never_overlap()
    {
        // A laptop screen at 200% with an ordinary screen on its right.
        IReadOnlyList<MonitorInfo> screens = WaylandDesktop.Arrange([(new PixelRect(0, 0, 1440, 900), (2880, 1800)), (new PixelRect(1440, 0, 1920, 1080), (1920, 1080))]);
        Assert.Equal([new MonitorInfo(new PixelRect(0, 0, 2880, 1800), true, 2), new MonitorInfo(new PixelRect(2880, 0, 1920, 1080), false, 1)], screens);
        Assert.Equal(["left screen", "right screen"], new ScreenLayout(screens).Screens.Select(s => s.Name));
    }

    [Theory]
    [InlineData("Press <Control><Alt>space", "Control+Alt+Space")]
    [InlineData("<Super>Return", "Super+Enter")]
    [InlineData("Ctrl+Alt+Space", "Ctrl+Alt+Space")]
    public void Shortcut_names_can_be_spoken(string fromDesktop, string expected) => Assert.Equal(expected, PortalShortcuts.Readable(fromDesktop));

    [Fact]
    public void Without_permission_the_reason_is_given_and_nothing_is_claimed()
    {
        var old = new WaylandAccess(new Portals(4, 1, 0), ask: true);
        CapabilityReport report = LinuxPlatform.Report(old, false, false, null, atSpi: true, speech: true, audio: true);
        Assert.False(report.Works(Capability.PointerTracking));
        Assert.Contains("version 2 of the RemoteDesktop portal", report[Capability.PointerControl].Detail, StringComparison.Ordinal);
        Assert.False(report.Works(Capability.GlobalShortcuts));

        // Password fields could not be recognised.
        report = LinuxPlatform.Report(new WaylandAccess(new Portals(5, 2, 1), ask: false), false, false, null, atSpi: false, speech: true, audio: true);
        Assert.False(report.Works(Capability.ScreenCapture));
    }
}
