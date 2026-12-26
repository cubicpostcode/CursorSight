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

namespace CursorSight.Platform.Windows;

public static class WindowsPlatform
{
    public static PlatformServices Create()
    {
        var desktop = new WindowsDesktop();
        var messages = new WindowsMessageThread();
        SapiSpeechOutput? speech = SapiSpeechOutput.TryCreate();
        bool voice = SapiVoiceRecognizer.IsInstalled();

        var report = Enum.GetValues<Capability>().ToDictionary(c => c, _ => CapabilityStatus.Available);
        if (speech == null) report[Capability.SpeechOutput] = CapabilityStatus.Unavailable("No Windows voice or audio output was found.");
        if (!voice) report[Capability.VoiceCommands] = CapabilityStatus.Unavailable("No Windows speech recognizer is installed.");

        var ollama = new WindowsOllama();
        if (ollama.Package == null) report[Capability.VisionInstall] = CapabilityStatus.Limited("On Windows 10, the Store version cannot install Ollama itself. It opens the download page, and does the rest after that.");

        return new PlatformServices
        {
            Name = "Windows",
            Capabilities = new CapabilityReport(report),
            Pointer = desktop, Capture = desktop, Input = desktop, Overlay = desktop,
            Accessibility = new UiAutomationProbe(desktop),
            Speech = speech, Voice = voice ? new SapiVoiceRecognizer(speech) : null,
            Ollama = ollama, Audio = new WindowsAudioPlayer(), Shortcuts = messages, Motion = messages
        };
    }
}
