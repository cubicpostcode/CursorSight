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

namespace CursorSight.Core.Platform;

/// <summary>What a feature needs from the operating system.</summary>
public enum Capability
{
    PointerTracking,
    PointerControl,
    ScreenCapture,
    AccessibleObjects,
    FocusReading,
    KeyboardInput,
    GlobalShortcuts,
    Overlay,
    SpeechOutput,
    VoiceCommands,
    AudioCues,
    EdgeWrap,
    VisionInstall
}

public enum SupportLevel
{
    /// <summary>Not available here. <see cref="CapabilityStatus.Detail"/> says why.</summary>
    Unavailable,
    /// <summary>Works with a restriction the user should know about.</summary>
    Limited,
    Available
}

/// <summary>Whether a feature works on this computer right now, with a plain-language reason when it does not fully work.</summary>
public sealed record CapabilityStatus(SupportLevel Level, string Detail = "")
{
    public static readonly CapabilityStatus Available = new(SupportLevel.Available);
    public static CapabilityStatus Limited(string detail) => new(SupportLevel.Limited, detail);
    public static CapabilityStatus Unavailable(string detail) => new(SupportLevel.Unavailable, detail);
}

/// <summary>
/// The honest feature list for this computer. Anything a platform does not mention is reported as unavailable, so a
/// missing implementation can never look like a working one.
/// </summary>
public sealed class CapabilityReport(IReadOnlyDictionary<Capability, CapabilityStatus> known)
{
    private static readonly CapabilityStatus Missing = CapabilityStatus.Unavailable("Not implemented on this system yet.");

    public CapabilityStatus this[Capability c] => known.TryGetValue(c, out CapabilityStatus? s) ? s : Missing;

    public bool Works(Capability c) => this[c].Level != SupportLevel.Unavailable;

    public IEnumerable<(Capability Capability, CapabilityStatus Status)> All =>
        Enum.GetValues<Capability>().Select(c => (c, this[c]));

    public static string Name(Capability c) => c switch
    {
        Capability.PointerTracking => "Pointer position",
        Capability.PointerControl => "Moving and clicking the pointer",
        Capability.ScreenCapture => "Reading the screen (text, color and vision)",
        Capability.AccessibleObjects => "Naming the control under the pointer",
        Capability.FocusReading => "Reading the focused control",
        Capability.KeyboardInput => "Pressing keys for you",
        Capability.GlobalShortcuts => "Shortcuts that work in every app",
        Capability.Overlay => "On-screen rulers and crosshair",
        Capability.SpeechOutput => "Speech",
        Capability.VoiceCommands => "Voice commands",
        Capability.AudioCues => "Sounds",
        Capability.VisionInstall => "Installing vision AI for you",
        _ => "Edge wrap"
    };
}
