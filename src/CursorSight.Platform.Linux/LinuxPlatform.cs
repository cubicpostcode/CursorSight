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

    public static async Task<PlatformServices> CreateAsync()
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
        Portals portals = wayland ? await Portals.DetectAsync().ConfigureAwait(false) : new Portals(0, 0, 0);

        return new PlatformServices
        {
            Name = wayland ? "GNU/Linux, Wayland" : x != null ? "GNU/Linux, X11" : "GNU/Linux, no display",
            Capabilities = Report(wayland, x != null, desktop is { CanShowOverlay: true }, events, probe != null, speech != null, audio != null, portals),
            Pointer = desktop, Capture = desktop, Input = desktop, Overlay = desktop,
            Shortcuts = events, Motion = events is { HasRawMotion: true } ? events : null,
            Accessibility = probe, Speech = speech, Audio = audio,
            Voice = VoskModel.IsShipped ? new VoskVoiceRecognizer(() => speech is { IsSpeaking: true }, PulseMicrophone.Problem, PulseMicrophone.TryOpen) : null,
            Ollama = new LinuxOllama(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify))
        };
    }

    internal static CapabilityReport Report(bool wayland, bool x11, bool canShowOverlay, X11Events? events, bool atSpi, bool speech, bool audio, Portals portals)
    {
        CapabilityStatus Display(string portal, uint version) =>
            x11 ? CapabilityStatus.Available
            : !wayland ? CapabilityStatus.Unavailable("No X11 display was found.")
            : CapabilityStatus.Unavailable("Wayland does not let apps do this directly. " + (version > 0
                ? $"Your desktop offers the {portal} portal, which CursorSight does not use yet. An X11 session works today."
                : $"Your desktop does not offer the {portal} portal. An X11 session works today."));

        return new CapabilityReport(new Dictionary<Capability, CapabilityStatus>
        {
            [Capability.PointerTracking] = Display("ScreenCast", portals.ScreenCast),
            [Capability.PointerControl] = Display("RemoteDesktop", portals.RemoteDesktop),
            [Capability.ScreenCapture] = Display("ScreenCast", portals.ScreenCast),
            [Capability.KeyboardInput] = Display("RemoteDesktop", portals.RemoteDesktop),
            [Capability.GlobalShortcuts] = Display("GlobalShortcuts", portals.GlobalShortcuts),
            [Capability.Overlay] = x11 && !canShowOverlay ? CapabilityStatus.Unavailable("This desktop has no compositor, so the rulers would cover the screen in black.")
                : x11 ? CapabilityStatus.Limited("The area around the pointer stays clear, so text recognition never reads the rulers.")
                : CapabilityStatus.Unavailable(wayland ? "Wayland does not let apps place a window over the whole screen." : "No X11 display was found."),
            [Capability.EdgeWrap] = events is { HasRawMotion: true } ? CapabilityStatus.Available
                : CapabilityStatus.Unavailable(wayland ? "Wayland does not let apps move the pointer." : x11 ? "The X server has no XInput 2." : "No X11 display was found."),
            [Capability.AccessibleObjects] = !atSpi ? CapabilityStatus.Unavailable("The AT-SPI accessibility service is not running.")
                : x11 ? CapabilityStatus.Available
                : CapabilityStatus.Unavailable("Wayland does not tell apps where the pointer is. The focused control can still be read."),
            [Capability.FocusReading] = atSpi ? CapabilityStatus.Available : CapabilityStatus.Unavailable("The AT-SPI accessibility service is not running."),
            [Capability.SpeechOutput] = speech ? CapabilityStatus.Available : CapabilityStatus.Unavailable("Speech Dispatcher is not installed or not running."),
            [Capability.AudioCues] = audio ? CapabilityStatus.Available : CapabilityStatus.Unavailable("No PulseAudio or PipeWire sound server was found."),
            [Capability.VisionInstall] = x11 ? CapabilityStatus.Available : CapabilityStatus.Unavailable("Vision AI needs to read the screen, which does not work here."),
            [Capability.VoiceCommands] = !VoskModel.IsShipped ? CapabilityStatus.Unavailable("This copy of CursorSight has no speech recognizer.")
                : x11 ? CapabilityStatus.Available
                : CapabilityStatus.Limited("CursorSight can listen, but commands that use the pointer, the keyboard or the screen do not work here.")
        });
    }
}
