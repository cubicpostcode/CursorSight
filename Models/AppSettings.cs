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
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CursorSight.Models
{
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
    /// axes with the color-blind-safe Okabeâ€“Ito pair: orange for X (vertical lines, X labels), sky blue for Y (horizontal lines, Y labels). <see cref="Yellow"/> is kept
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

    /// <summary>Loads, saves and resets <see cref="AppSettings"/> in %LocalAppData%\CursorSight\settings.json.</summary>
    public static class SettingsManager
    {
        private static readonly object FileLock = new();

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            Converters = { new JsonStringEnumConverter() }
        };

        public static string SettingsFolder { get; } =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CursorSight");

        public static string SettingsPath { get; } = Path.Combine(SettingsFolder, "settings.json");

        /// <summary>
        /// Where the settings folder really is on disk, for showing and opening it. Installed from the Store (MSIX), Windows
        /// silently redirects the app's writes in AppData to %LocalAppData%\Packages\&lt;package&gt;\LocalCache\Local, so the
        /// normal path would point File Explorer at an empty or unrelated folder. Unpackaged, it is the normal path.
        /// </summary>
        public static string VisibleFolder { get; } = ResolveVisibleFolder();

        /// <summary>The settings file as File Explorer sees it (see <see cref="VisibleFolder"/>).</summary>
        public static string VisiblePath => Path.Combine(VisibleFolder, "settings.json");

        private static string ResolveVisibleFolder()
        {
            try
            {
                int length = 0;
                // APPMODEL_ERROR_NO_PACKAGE (15700) when not running from a package; ERROR_INSUFFICIENT_BUFFER (122) when packaged.
                if (GetCurrentPackageFamilyName(ref length, null) != 122 || length <= 0) return SettingsFolder;
                var name = new StringBuilder(length);
                if (GetCurrentPackageFamilyName(ref length, name) != 0) return SettingsFolder;
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(local, "Packages", name.ToString(), "LocalCache", "Local", "CursorSight");
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
            {
                return SettingsFolder;
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetCurrentPackageFamilyName(ref int packageFamilyNameLength, StringBuilder? packageFamilyName);

        /// <summary>Loads settings; any missing, unreadable or corrupted file yields safe defaults.</summary>
        public static AppSettings Load()
        {
            lock (FileLock)
            {
                try
                {
                    if (File.Exists(SettingsPath))
                    {
                        string json = File.ReadAllText(SettingsPath);
                        AppSettings? loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                        if (loaded != null)
                        {
                            loaded.Normalize();
                            return loaded;
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
                {
                    // Fall through to defaults.
                }

                var defaults = new AppSettings();
                defaults.Normalize();
                return defaults;
            }
        }

        /// <summary>Atomically writes settings (temp file + replace) so a crash never leaves a half-written file.</summary>
        public static bool Save(AppSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            lock (FileLock)
            {
                try
                {
                    settings.Normalize();
                    Directory.CreateDirectory(SettingsFolder);
                    string json = JsonSerializer.Serialize(settings, JsonOptions);
                    string tempPath = SettingsPath + ".tmp";
                    File.WriteAllText(tempPath, json);
                    File.Move(tempPath, SettingsPath, overwrite: true);
                    return true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    return false;
                }
            }
        }

        /// <summary>Suggested file name for exported settings; the user can type any other name in the Save dialog.</summary>
        public const string DefaultExportFileName = "CursorSight-settings.json";

        /// <summary>File dialog filter for the settings file format (JSON, identical to settings.json).</summary>
        public const string ExportFileFilter = "CursorSight settings (*.json)|*.json|All files (*.*)|*.*";

        private const long MaxImportBytes = 1024 * 1024;

        /// <summary>Writes the current settings to <paramref name="path"/> in the same JSON format as settings.json.</summary>
        public static bool ExportTo(AppSettings settings, string path, out string? error)
        {
            ArgumentNullException.ThrowIfNull(settings);
            error = null;
            try
            {
                settings.Normalize();
                string fullPath = Path.GetFullPath(path);
                string json = JsonSerializer.Serialize(settings, JsonOptions);
                string? folder = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
                string tempPath = fullPath + ".tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, fullPath, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Reads and validates a settings file. Unknown properties are ignored, missing ones keep their defaults, and
        /// every value is clamped into range. Returns false with a readable reason for files that are not CursorSight settings.
        /// </summary>
        public static bool TryImportFrom(string path, out AppSettings? imported, out string? error)
        {
            imported = null;
            error = null;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                {
                    error = "The file does not exist.";
                    return false;
                }
                if (info.Length == 0 || info.Length > MaxImportBytes)
                {
                    error = "The file is empty or too large to be a CursorSight settings file.";
                    return false;
                }

                string json = File.ReadAllText(path);
                using (JsonDocument doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    {
                        error = "The file is not a CursorSight settings file.";
                        return false;
                    }

                    // Require at least one recognized setting so an unrelated JSON file is not silently "imported" as defaults.
                    var known = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (System.Reflection.PropertyInfo p in typeof(AppSettings).GetProperties())
                    {
                        known.Add(p.Name);
                        if (System.Reflection.CustomAttributeExtensions.GetCustomAttribute<JsonPropertyNameAttribute>(p) is { } named) known.Add(named.Name);
                    }
                    bool any = false;
                    foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
                    {
                        if (known.Contains(prop.Name))
                        {
                            any = true;
                            break;
                        }
                    }
                    if (!any)
                    {
                        error = "The file does not contain any CursorSight settings.";
                        return false;
                    }
                }

                AppSettings? loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded == null)
                {
                    error = "The file is not a CursorSight settings file.";
                    return false;
                }
                loaded.Normalize();
                imported = loaded;
                return true;
            }
            catch (JsonException)
            {
                error = "The file is damaged or is not valid JSON.";
                return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>Restores defaults into the live instance and persists them.</summary>
        public static void Reset(AppSettings live)
        {
            ArgumentNullException.ThrowIfNull(live);
            var defaults = new AppSettings();
            defaults.Normalize();
            live.CopyFrom(defaults);
            Save(live);
        }
    }

    /// <summary>
    /// Remembers which exact files (manifest digest) each vision model had when CursorSight last looked, so Feature Status
    /// can say when a later download replaced them. Kept in its own small file next to settings.json, not in the settings,
    /// so exporting settings never carries one PC's model record to another. Any problem with the file is ignored.
    /// </summary>
    public static class ModelProvenance
    {
        private sealed record Seen(string Digest, DateTime Since);

        private static readonly object FileLock = new();
        private static string FilePath => Path.Combine(SettingsManager.SettingsFolder, "model-provenance.json");

        /// <summary>
        /// Records the digest for the model and returns a note when it differs from the one recorded before
        /// (empty when unchanged or first seen).
        /// </summary>
        public static string Check(string model, string digest)
        {
            if (string.IsNullOrWhiteSpace(model) || string.IsNullOrWhiteSpace(digest)) return string.Empty;
            lock (FileLock)
            {
                Dictionary<string, Seen> all = Load();
                string key = model.Trim().ToLowerInvariant();
                string note = string.Empty;
                if (all.TryGetValue(key, out Seen? old) && string.Equals(old.Digest, digest, StringComparison.OrdinalIgnoreCase)) return string.Empty;
                if (old != null)
                {
                    note = $"Its files changed since {old.Since.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}: " +
                           $"a different version was downloaded (before: {Short(old.Digest)}).";
                }
                all[key] = new Seen(digest, DateTime.Now.Date);
                try
                {
                    Directory.CreateDirectory(SettingsManager.SettingsFolder);
                    File.WriteAllText(FilePath, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Only informational.
                }
                return note;
            }
        }

        private static string Short(string digest) => digest.Length > 12 ? digest[..12] : digest;

        private static Dictionary<string, Seen> Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var loaded = JsonSerializer.Deserialize<Dictionary<string, Seen>>(File.ReadAllText(FilePath));
                    if (loaded != null) return new Dictionary<string, Seen>(loaded, StringComparer.OrdinalIgnoreCase);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
                // Start a fresh record.
            }
            return new Dictionary<string, Seen>(StringComparer.OrdinalIgnoreCase);
        }
    }
}

