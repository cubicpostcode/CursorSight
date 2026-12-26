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
using CursorSight.Platform.Linux.AtSpi;
using CursorSight.Platform.Linux.Audio;
using CursorSight.Platform.Linux.Speech;
using CursorSight.Platform.Linux.Voice;
using CursorSight.Platform.Linux.Wayland;
using CursorSight.Platform.Linux.X11;

namespace CursorSight.Platform.Linux;

/// <summary>Finds out what this GNU/Linux session offers and builds the matching services.</summary>
public static class LinuxPlatform
{
    /// <summary>
    /// On Wayland an X server is usually present too (Xwayland), but it only sees the pointer over X11 windows. Using it
    /// would look as if CursorSight worked and then go wrong, so the session type decides.
    /// </summary>
    public static bool IsWaylandSession() =>
        Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") is { Length: > 0 } type
            ? type.Equals("wayland", StringComparison.OrdinalIgnoreCase)
            : Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is { Length: > 0 };

    /// <param name="ask">
    /// False only finds out what is possible. Otherwise, on Wayland, the desktop asks the user for permission here, before
    /// CursorSight's window opens. After the first yes, it does not ask again.
    /// </param>
    public static async Task<PlatformServices> CreateAsync(bool ask = true)
    {
        bool wayland = IsWaylandSession();
        X11Connection? x = wayland ? null : X11Connection.TryOpen();
        X11Desktop? desktop = x != null ? new X11Desktop(x) : null;
        X11Events? events = x != null && X11Connection.TryOpen() is { } second ? new X11Events(second) : null;

        AtSpiProbe? probe = null;
        if (await AtSpiBus.TryConnectAsync().ConfigureAwait(false) is { } bus)
        {
            probe = new AtSpiProbe(bus, x);
            try { await probe.StartAsync().ConfigureAwait(false); }
            catch (Tmds.DBus.Protocol.DBusExceptionBase) { /* Points still work without focus events. */ }
        }
        SpeechDispatcherOutput? speech = await SpeechDispatcherOutput.TryConnectAsync().ConfigureAwait(false);
        PulseAudioPlayer? audio = PulseAudioPlayer.TryOpen();
        WaylandAccess? access = null;
        if (wayland)
        {
            access = new WaylandAccess(await Portals.DetectAsync().ConfigureAwait(false), ask);
            // Without AT-SPI, a password field could not be recognised, so the screen is left alone.
            if (ask && access.Portals.CanShareScreen && probe != null) await access.AskAsync(probe, speech).ConfigureAwait(false);
        }
        WaylandDesktop? shared = access?.Desktop;

        return new PlatformServices
        {
            Name = wayland ? "GNU/Linux, Wayland" : x != null ? "GNU/Linux, X11" : "GNU/Linux, no display",
            Capabilities = Report(access, x != null, desktop is { CanShowOverlay: true }, events, probe != null, speech != null, audio != null),
            Pointer = desktop ?? (IPointer?)shared, Capture = desktop ?? (IScreenCapture?)shared,
            Input = desktop ?? (shared is { CanControl: true } ? shared : (IInputController?)null), Overlay = desktop,
            Shortcuts = events ?? (IGlobalShortcuts?)access?.Shortcuts, Motion = events is { HasRawMotion: true } ? events : null,
            Accessibility = probe, Speech = speech, Audio = audio,
            Voice = VoskModel.IsShipped ? new VoskVoiceRecognizer(() => speech is { IsSpeaking: true }, PulseMicrophone.Problem, PulseMicrophone.TryOpen) : null,
            Ollama = new LinuxOllama(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify))
        };
    }

    internal static CapabilityReport Report(WaylandAccess? wayland, bool x11, bool canShowOverlay, X11Events? events, bool atSpi, bool speech, bool audio)
    {
        const string NoDisplay = "No X11 display was found.", NoAtSpi = "The AT-SPI accessibility service is not running.";
        CapabilityStatus Display(Func<WaylandAccess, CapabilityStatus> onWayland) =>
            x11 ? CapabilityStatus.Available : wayland == null ? CapabilityStatus.Unavailable(NoDisplay)
            : !atSpi ? CapabilityStatus.Unavailable(NoAtSpi + " Without it, CursorSight cannot recognize password fields, so it does not look at the screen.")
            : onWayland(wayland);
        CapabilityStatus screen = Display(w => w.Screen), control = Display(w => w.Control);
        bool sees = screen.Level != SupportLevel.Unavailable;

        return new CapabilityReport(new Dictionary<Capability, CapabilityStatus>
        {
            [Capability.PointerTracking] = screen,
            [Capability.PointerControl] = control,
            [Capability.ScreenCapture] = sees && !x11 ? CapabilityStatus.Limited((screen.Detail + " While a password field has the focus, nothing on the screen is read.").Trim()) : screen,
            [Capability.KeyboardInput] = control,
            [Capability.GlobalShortcuts] = x11 ? CapabilityStatus.Available : wayland?.Keys ?? CapabilityStatus.Unavailable(NoDisplay),
            [Capability.Overlay] = x11 && !canShowOverlay ? CapabilityStatus.Unavailable("This desktop has no compositor, so the rulers would cover the screen in black.")
                : x11 ? CapabilityStatus.Limited("The area around the pointer stays clear, so text recognition never reads the rulers.")
                : CapabilityStatus.Unavailable(wayland != null ? "CursorSight cannot draw over the whole screen on Wayland yet." : NoDisplay),
            [Capability.EdgeWrap] = events is { HasRawMotion: true } ? CapabilityStatus.Available
                : CapabilityStatus.Unavailable(wayland != null ? "Wayland does not tell apps that the pointer is pushed against an edge." : x11 ? "The X server has no XInput 2." : NoDisplay),
            [Capability.AccessibleObjects] = !atSpi ? CapabilityStatus.Unavailable(NoAtSpi)
                : x11 ? CapabilityStatus.Available
                : CapabilityStatus.Unavailable("Wayland does not tell apps which control is under the pointer. CursorSight reads the text there instead, and can still read the focused control."),
            [Capability.FocusReading] = atSpi ? CapabilityStatus.Available : CapabilityStatus.Unavailable(NoAtSpi),
            [Capability.SpeechOutput] = speech ? CapabilityStatus.Available : CapabilityStatus.Unavailable("Speech Dispatcher is not installed or not running."),
            [Capability.AudioCues] = audio ? CapabilityStatus.Available : CapabilityStatus.Unavailable("No PulseAudio or PipeWire sound server was found."),
            [Capability.VisionInstall] = sees ? CapabilityStatus.Available : CapabilityStatus.Unavailable("Vision AI needs to read the screen, which does not work here."),
            [Capability.VoiceCommands] = !VoskModel.IsShipped ? CapabilityStatus.Unavailable("This copy of CursorSight has no speech recognizer.")
                : x11 || (sees && control.Level != SupportLevel.Unavailable) ? CapabilityStatus.Available
                : CapabilityStatus.Limited("CursorSight can listen, but commands that use the pointer, the keyboard or the screen do not work here.")
        });
    }
}
