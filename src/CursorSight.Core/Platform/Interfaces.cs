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

using CursorSight.Core.Settings;
using CursorSight.Core.Speech;
using SkiaSharp;

namespace CursorSight.Core.Platform;

/// <summary>Pointer position and the connected screens, in physical pixels.</summary>
public interface IPointer
{
    /// <summary>Null when the position cannot be read (a secure screen, or a system that does not allow it).</summary>
    PixelPoint? GetPosition();

    /// <summary>Moves the pointer and returns true if the system accepted it.</summary>
    bool MoveTo(int x, int y);

    bool IsButtonDown();

    IReadOnlyList<MonitorInfo> GetMonitors();
}

public interface IScreenCapture
{
    /// <summary>An opaque BGRA copy of a screen region, held only in memory, or null if capture is not possible.</summary>
    SKBitmap? Capture(PixelRect region);
}

/// <summary>What accessibility says about a control.</summary>
/// <param name="IsProtected">A password field. Its content is never read, and no other tier may look at it either.</param>
/// <param name="IsContainer">A window, pane or document: too general to be a useful answer for a point.</param>
/// <param name="IsPicture">An image or icon: its name, if it has one, says little about what it shows.</param>
/// <param name="Bounds">Where it is on the screen, if known.</param>
public sealed record AccessibleElement(
    string Name, string Role, string Value = "", string State = "", bool IsProtected = false, bool IsContainer = false, bool IsPlainText = false,
    bool IsPicture = false, PixelRect? Bounds = null);

public interface IAccessibilityProbe
{
    /// <summary>The control at a point, or null when nothing useful is known. Never throws for an unresponsive app.</summary>
    Task<AccessibleElement?> AtPointAsync(int x, int y, CancellationToken ct);

    Task<AccessibleElement?> FocusedAsync(CancellationToken ct);

    /// <summary>True when a screen reader is running, so CursorSight does not talk over it.</summary>
    bool IsScreenReaderRunning();
}

public enum PointerButton { Left, Right }

/// <summary>The window that will receive keys.</summary>
/// <param name="CanReceive">False when the system will not deliver CursorSight's input to it.</param>
/// <param name="IsDesktop">The desktop or taskbar, where the close shortcut would do something else.</param>
public readonly record struct ForegroundWindow(string Title, bool CanReceive, bool IsDesktop, bool IsOwn);

public interface IInputController
{
    bool Click(PointerButton button, int clicks);

    /// <summary>Presses a key named as in <see cref="VoiceGrammar.KeyPhrases"/> values, or "close window".</summary>
    bool PressKey(string keyId, int count);

    ForegroundWindow GetForegroundWindow();
}

/// <summary>One thing to say. <see cref="Coordinates"/> is spoken first, optionally with pitch following Y.</summary>
public sealed record Utterance(string Text, string? Coordinates = null, int YPercent = 50, bool PitchMap = false);

public interface ISpeechOutput : IDisposable
{
    bool IsAvailable { get; }
    bool IsSpeaking { get; }
    IReadOnlyList<string> GetVoiceNames();
    void Apply(AppSettings settings);

    /// <summary>Speaks now, cancelling anything still being said.</summary>
    void Speak(Utterance utterance);

    /// <summary>Speaks after whatever is being said now.</summary>
    void Enqueue(string text);

    void Stop();
}

/// <summary>Offline recognition of the fixed command grammar. Audio never leaves the computer.</summary>
public interface IVoiceRecognizer : IDisposable
{
    event Action<VoiceCommand>? CommandRecognized;
    event Action<bool>? ListeningChanged;
    event Action<string>? Failed;

    bool IsRunning { get; }
    bool IsListening { get; }

    /// <summary>Switches the microphone mode; Off releases the microphone. Returns false with a reason if unavailable.</summary>
    bool SetMode(MicrophoneMode mode, out string? error);

    /// <summary>Push to talk: opens or closes the listening window. Always listening: mutes or unmutes.</summary>
    bool Toggle();

    /// <summary>In push-to-talk mode, listens as soon as the current speech ends (for yes/no questions).</summary>
    void ListenAfterSpeech();
}

public interface IAudioPlayer : IDisposable
{
    /// <summary>Starts playing a WAV file from memory, replacing any sound still playing. Never throws.</summary>
    void Play(byte[] wav);
}

public enum GlobalShortcut { Talk, WhatsHere, Pause }

/// <summary>System-wide shortcuts: Control+Alt with Space, Enter and Escape, unless the system needs other keys.</summary>
public interface IGlobalShortcuts : IDisposable
{
    event Action<GlobalShortcut>? Pressed;

    /// <summary>The talk shortcut that was actually registered, for example "Control+Alt+Space".</summary>
    string TalkKey { get; }
    string WhatsHereKey => "Control+Alt+Enter";
    string PauseKey => "Control+Alt+Escape";

    /// <summary>Shortcuts another app already owns, in words. Empty when everything registered.</summary>
    IReadOnlyList<string> Problems { get; }

    /// <summary>Claims the shortcuts. Call once.</summary>
    void Register();
}

/// <summary>Relative pointer movement, reported even when the pointer is held at a screen edge (needed for edge wrap).</summary>
public interface IPointerMotion : IDisposable
{
    event Action<int, int>? Moved;
    void SetEnabled(bool enabled);
}

/// <summary>Native window changes the UI toolkit does not offer.</summary>
public interface IOverlayHost
{
    /// <summary>False if a transparent window would hide the screen here. May change while running.</summary>
    bool CanShowOverlay => true;

    /// <summary>
    /// True when the system can keep the rulers out of screen captures. When false, the overlay leaves the area around the
    /// pointer empty instead, so text recognition never reads the rulers.
    /// </summary>
    bool CanHideFromCapture { get; }

    /// <summary>Makes a window ignore the mouse, never take focus and stay on top.</summary>
    void MakeClickThrough(nint window, bool hideFromCapture);

    void Place(nint window, PixelRect bounds);
}

/// <summary>One official Ollama download, of exactly the version CursorSight was tested with.</summary>
/// <param name="InstalledGb">Space it takes once installed.</param>
public sealed record OllamaPackage(Uri Address, long Bytes, string Sha256, double InstalledGb)
{
    /// <summary>To move to a newer version, change this and the sizes and SHA-256 sums from its sha256sum.txt.</summary>
    public const string Release = "https://github.com/ollama/ollama/releases/download/v0.40.26/";

    public string FileName => Path.GetFileName(Address.LocalPath);
    public double Gb => Bytes / 1e9;
}

/// <summary>The folders for the Ollama program, its models, and the download on its way there.</summary>
public sealed record OllamaPlace(string Program, string Models, string Download);

/// <summary>Finds, starts and installs Ollama, which runs vision AI. Only used after the user chose vision AI.</summary>
public interface IOllamaProgram
{
    /// <summary>What to install here, or null when CursorSight cannot install Ollama on this system.</summary>
    OllamaPackage? Package { get; }

    /// <summary>True if installing also replaces an older Ollama.</summary>
    bool CanUpdate { get; }
    bool CanChooseFolder { get; }

    /// <summary>What the user should know while it installs, or empty.</summary>
    string InstallNote { get; }

    /// <summary>The installed program, or null.</summary>
    string? Find();
    bool Start(string program);

    /// <summary>The usual folders or, if their drive is too full, the drive with the most space.</summary>
    OllamaPlace Recommend(double neededGb);
    OllamaPlace In(string folder);

    /// <summary>Installs the checked download. Returns null, or what went wrong.</summary>
    Task<string?> InstallAsync(string package, OllamaPlace place, CancellationToken ct);
}

/// <summary>Everything one operating system provides. Null members are features it does not have.</summary>
public sealed class PlatformServices : IDisposable
{
    public required string Name { get; init; }
    public required CapabilityReport Capabilities { get; init; }
    public IPointer? Pointer { get; init; }
    public IScreenCapture? Capture { get; init; }
    public IAccessibilityProbe? Accessibility { get; init; }
    public IInputController? Input { get; init; }
    public ISpeechOutput? Speech { get; init; }
    public IVoiceRecognizer? Voice { get; init; }
    public IAudioPlayer? Audio { get; init; }
    public IGlobalShortcuts? Shortcuts { get; init; }
    public IPointerMotion? Motion { get; init; }
    public IOverlayHost? Overlay { get; init; }
    public IOllamaProgram? Ollama { get; init; }

    public void Dispose()
    {
        object?[] parts = [Shortcuts, Motion, Voice, Speech, Audio, Accessibility, Pointer, Capture, Input, Overlay];
        foreach (IDisposable d in parts.OfType<IDisposable>().Distinct()) d.Dispose();
    }
}
