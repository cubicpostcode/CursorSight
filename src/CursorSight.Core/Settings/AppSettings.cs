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
using System.Text.Json.Serialization;

namespace CursorSight.Core.Settings;

/// <summary>Which normalized coordinates are spoken before the inspected content.</summary>
public enum CoordinateClueMode
{
    Both,
    XOnly,
    YOnly,
    Off
}

/// <summary>
/// High-contrast color presets for the visual rulers and crosshair. <see cref="AxisColors"/> (the default) color-codes the
/// axes with the color-blind-safe Okabe–Ito pair: orange for X (vertical lines, X labels), sky blue for Y (horizontal lines, Y labels). <see cref="Yellow"/> is kept
/// only so older settings files still load; it is shown and applied as <see cref="AxisColors"/>.
/// </summary>
public enum RulerColorPreset
{
    Yellow,
    AxisColors,
    Cyan,
    Lime,
    White,
    Magenta
}

/// <summary>How the microphone is used for voice commands.</summary>
public enum MicrophoneMode
{
    /// <summary>No microphone use at all.</summary>
    Off,
    /// <summary>Listens for one command after the talk shortcut is pressed (default: Ctrl+Alt+Space).</summary>
    PushToTalk,
    /// <summary>Listens continuously. Best with a headset in a quiet room.</summary>
    AlwaysListening
}

/// <summary>Whether pushing the pointer past the outer edge of the desktop brings it back on the opposite side.</summary>
public enum EdgeWrapMode
{
    Off,
    LeftRight,
    AllEdges
}

/// <summary>
/// The local vision models CursorSight offers, chosen for people who have never used local AI: each one runs fully on
/// this PC through Ollama, reads on-screen text and interface elements, and answers without slow "thinking" steps.
/// </summary>
public static class AppSettingsModels
{
    /// <summary>Default: Qwen3-VL 4B instruct, about a 3.3 GB download. Fast and accurate on screens and text.</summary>
    public const string Recommended = "qwen3-vl:4b-instruct";

    /// <summary>For PCs with less than 8 GB of memory: Qwen3-VL 2B instruct, about 1.9 GB.</summary>
    public const string Light = "qwen3-vl:2b-instruct";

    /// <summary>Qwen3-VL 8B instruct, about 6.2 GB. Needs 8 GB+ of graphics memory to be quick (half on the CPU with 6 GB: 3-4 s).</summary>
    public const string Detailed = "qwen3-vl:8b-instruct";

    /// <summary>Alternative family: Google Gemma 4 E4B, about 6.6 GB. Very quick (about 0.5 s), shorter and less exact descriptions.</summary>
    public const string Alternative = "gemma4:e4b";

    public static readonly string[] Presets = { Recommended, Light, Detailed, Alternative };

    /// <summary>Approximate download size, spoken before a download starts.</summary>
    /// <summary>
    /// Manifest digests of the preset versions CursorSight 1.0 was tested with (December 2026). A different digest is
    /// not an error: Ollama may publish newer files under the same tag. It only means that version was not tested.
    /// </summary>
    public static string? TestedDigest(string model) => model switch
    {
        Recommended => "84f7ed8042fa7cdbd902f7dcb7d0370e032095047cc3244179f263b77b5bc318",
        Light => "afc393e3572c07db0bc84aa460d928a16c75f3fbb9ca9e0dccc4fbd2dafb573e",
        Detailed => "70e58e37beb15464e19aa903dedb2cba828b89c0fb186f75ff2738c7347b96eb",
        Alternative => "dc35e8d9c6061baa6f0fa870975ab6932e2542b579b13ea0f199fa4bb7300c9c",
        _ => null
    };

    public static string? DownloadSize(string model) => model switch
    {
        Recommended => "3.3 gigabytes",
        Light => "1.9 gigabytes",
        Detailed => "6.2 gigabytes",
        Alternative => "6.6 gigabytes",
        _ => null
    };

    /// <summary>Approximate download size in gigabytes, used for the free-space check.</summary>
    public static double DownloadGb(string model) => model switch
    {
        Recommended => 3.3,
        Light => 1.9,
        Detailed => 6.2,
        Alternative => 6.6,
        _ => 7
    };

    /// <summary>A one-line spoken and visible explanation of each preset.</summary>
    public static string Describe(string model) => model switch
    {
        Recommended => "Recommended. Fast, reads screen text well. 3.3 GB download.",
        Light => "Lighter and faster, for PCs with less than 8 GB of memory. 1.9 GB download.",
        Detailed => "Larger. Needs a graphics card with 8 GB of memory or more; slower without one. 6.2 GB download.",
        Alternative => "Google Gemma 4: very quick, shorter descriptions. 6.6 GB download.",
        _ => "A model you chose. It must be a vision model that runs on this PC."
    };
}

/// <summary>Strongly-typed, JSON-persisted user settings with safe defaults.</summary>
public sealed class AppSettings
{
    public const string DefaultOllamaEndpoint = "http://localhost:11434";
    public const string DefaultOllamaModel = AppSettingsModels.Recommended;

    public static readonly string[] PresetOllamaModels = AppSettingsModels.Presets;

    // ---- Tracking & Input ----
    public MicrophoneMode Microphone { get; set; } = MicrophoneMode.Off;
    public EdgeWrapMode EdgeWrap { get; set; } = EdgeWrapMode.Off;
    public int DwellMs { get; set; } = 250;
    public int CaptureBoxPx { get; set; } = 250;
    /// <summary>Percentage (1-50) of sampled cells that must change before a stationary cursor is re-inspected.</summary>
    public int PixelDiffThreshold { get; set; } = 8;
    public int PollIntervalMs { get; set; } = 50;

    // ---- Rulers & Clues ----
    public bool ShowRulers { get; set; } = true;
    public bool ShowCrosshair { get; set; } = true;
    public CoordinateClueMode ClueMode { get; set; } = CoordinateClueMode.Both;
    public int GridStepPercent { get; set; } = 10;
    public double LineThickness { get; set; } = 2.0;
    public double Opacity { get; set; } = 0.7;
    public RulerColorPreset RulerColor { get; set; } = RulerColorPreset.AxisColors;
    /// <summary>
    /// Keeps the rulers out of screen captures so text recognition never reads them. Turn off only if the rulers do not
    /// appear in a magnifier or screen-sharing view that you rely on.
    /// </summary>
    public bool HideRulersFromCapture { get; set; } = true;

    // ---- Audio & Speech ----
    public bool EnableSpeech { get; set; } = true;
    /// <summary>Read only from settings files written before version 1.0; replaced by <see cref="Microphone"/>.</summary>
    [JsonPropertyName("EnableVoiceCommands")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyEnableVoiceCommands { get; set; }
    public string VoiceName { get; set; } = string.Empty;
    public int SpeechRate { get; set; } = 0;
    public int SpeechVolume { get; set; } = 100;
    public bool PitchMapYAxis { get; set; } = true;
    public bool AudioTicks { get; set; } = true;
    public int TickVolume { get; set; } = 40;

    // ---- Vision Tiers ----
    public bool EnableUia { get; set; } = true;
    public bool EnableOcr { get; set; } = true;
    public bool EnableColorFallback { get; set; } = true;
    public bool EnableOllama { get; set; } = false;
    public bool AutoDescribeOnLongDwell { get; set; } = false;
    public int LongDwellMs { get; set; } = 1200;
    public string OllamaEndpoint { get; set; } = DefaultOllamaEndpoint;
    public string OllamaModel { get; set; } = DefaultOllamaModel;

    /// <summary>
    /// True for an http(s) address on this computer (localhost, 127.x.x.x or ::1) with no user name or password in it.
    /// The only kind of Ollama address CursorSight accepts.
    /// </summary>
    public static bool IsLocalEndpoint(string? endpoint)
    {
        if (!Uri.TryCreate((endpoint ?? string.Empty).Trim(), UriKind.Absolute, out Uri? uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        if (uri.UserInfo.Length > 0) return false;
        return uri.IsLoopback || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Clamps every value into its valid range so corrupted or hand-edited files never break the app.</summary>
    public void Normalize()
    {
        DwellMs = Math.Clamp(DwellMs, 100, 2000);
        CaptureBoxPx = Math.Clamp(CaptureBoxPx, 100, 768);
        PixelDiffThreshold = Math.Clamp(PixelDiffThreshold, 1, 50);
        PollIntervalMs = Math.Clamp(PollIntervalMs, 20, 200);

        if (!Enum.IsDefined(ClueMode)) ClueMode = CoordinateClueMode.Both;
        if (GridStepPercent != 5 && GridStepPercent != 10 && GridStepPercent != 20 && GridStepPercent != 25) GridStepPercent = 10;
        LineThickness = double.IsFinite(LineThickness) ? Math.Clamp(LineThickness, 1.0, 8.0) : 2.0;
        Opacity = double.IsFinite(Opacity) ? Math.Clamp(Opacity, 0.1, 1.0) : 0.7;
        if (!Enum.IsDefined(RulerColor) || RulerColor == RulerColorPreset.Yellow) RulerColor = RulerColorPreset.AxisColors;

        VoiceName ??= string.Empty;
        SpeechRate = Math.Clamp(SpeechRate, -5, 5);
        SpeechVolume = Math.Clamp(SpeechVolume, 0, 100);
        TickVolume = Math.Clamp(TickVolume, 0, 100);

        LongDwellMs = Math.Clamp(LongDwellMs, 600, 5000);
        if (string.IsNullOrWhiteSpace(OllamaEndpoint)) OllamaEndpoint = DefaultOllamaEndpoint;
        OllamaEndpoint = OllamaEndpoint.Trim().TrimEnd('/');
        // Imported or hand-edited files cannot point vision at another computer.
        if (!IsLocalEndpoint(OllamaEndpoint)) OllamaEndpoint = DefaultOllamaEndpoint;
        if (string.IsNullOrWhiteSpace(OllamaModel)) OllamaModel = DefaultOllamaModel;
        OllamaModel = OllamaModel.Trim();

        if (!Enum.IsDefined(Microphone)) Microphone = MicrophoneMode.Off;
        if (!Enum.IsDefined(EdgeWrap)) EdgeWrap = EdgeWrapMode.Off;
        if (LegacyEnableVoiceCommands == true && Microphone == MicrophoneMode.Off) Microphone = MicrophoneMode.PushToTalk;
        LegacyEnableVoiceCommands = null;
    }

    /// <summary>Copies every value from <paramref name="other"/> into this live instance.</summary>
    public void CopyFrom(AppSettings other)
    {
        ArgumentNullException.ThrowIfNull(other);
        Microphone = other.Microphone;
        EdgeWrap = other.EdgeWrap;
        DwellMs = other.DwellMs;
        CaptureBoxPx = other.CaptureBoxPx;
        PixelDiffThreshold = other.PixelDiffThreshold;
        PollIntervalMs = other.PollIntervalMs;
        ShowRulers = other.ShowRulers;
        ShowCrosshair = other.ShowCrosshair;
        ClueMode = other.ClueMode;
        GridStepPercent = other.GridStepPercent;
        LineThickness = other.LineThickness;
        Opacity = other.Opacity;
        RulerColor = other.RulerColor;
        HideRulersFromCapture = other.HideRulersFromCapture;
        EnableSpeech = other.EnableSpeech;
        VoiceName = other.VoiceName;
        SpeechRate = other.SpeechRate;
        SpeechVolume = other.SpeechVolume;
        PitchMapYAxis = other.PitchMapYAxis;
        AudioTicks = other.AudioTicks;
        TickVolume = other.TickVolume;
        EnableUia = other.EnableUia;
        EnableOcr = other.EnableOcr;
        EnableColorFallback = other.EnableColorFallback;
        EnableOllama = other.EnableOllama;
        AutoDescribeOnLongDwell = other.AutoDescribeOnLongDwell;
        LongDwellMs = other.LongDwellMs;
        OllamaEndpoint = other.OllamaEndpoint;
        OllamaModel = other.OllamaModel;
    }
}
