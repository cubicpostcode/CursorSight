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

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CursorSight.Core.Settings;

/// <summary>
/// Loads, saves, imports and exports settings as JSON. The format is the one CursorSight 1.0 uses, so existing settings
/// carry over.
/// </summary>
public sealed class SettingsStore(string folder)
{
    public const string DefaultExportFileName = "CursorSight-settings.json";
    private const long MaxImportBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly HashSet<string> KnownNames = typeof(AppSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .SelectMany(p => new[] { p.Name, p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name })
        .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

    private readonly Lock _lock = new();

    public string Folder { get; } = folder;
    public string FilePath { get; } = Path.Combine(folder, "settings.json");

    /// <summary>
    /// %LocalAppData%\CursorSight on Windows (as in 1.0), $XDG_CONFIG_HOME/CursorSight on GNU/Linux, and
    /// ~/Library/Application Support/CursorSight on macOS.
    /// </summary>
    public static string DefaultFolder() => Path.Combine(
        Environment.GetFolderPath(
            OperatingSystem.IsWindows() ? Environment.SpecialFolder.LocalApplicationData : Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolderOption.DoNotVerify),
        "CursorSight");

    /// <summary>Loads settings. A missing, unreadable or damaged file gives safe defaults.</summary>
    public AppSettings Load()
    {
        lock (_lock)
        {
            if (File.Exists(FilePath) && TryRead(FilePath, out AppSettings? loaded, out _)) return loaded!;
            var defaults = new AppSettings();
            defaults.Normalize();
            return defaults;
        }
    }

    public bool Save(AppSettings settings) => Export(settings, FilePath, out _);

    /// <summary>Writes atomically (temporary file, then replace) so a crash never leaves half a file.</summary>
    public bool Export(AppSettings settings, string path, out string? error)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_lock)
        {
            try
            {
                settings.Normalize();
                string full = Path.GetFullPath(path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                string temp = full + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(settings, JsonOptions));
                File.Move(temp, full, overwrite: true);
                error = null;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    /// <summary>
    /// Reads and checks a settings file. Unknown properties are ignored, missing ones keep their defaults and every value
    /// is clamped into range. Returns false with a readable reason for anything that is not CursorSight settings.
    /// </summary>
    public static bool TryRead(string path, out AppSettings? settings, out string? error)
    {
        settings = null;
        error = null;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) error = "The file does not exist.";
            else if (info.Length is 0 or > MaxImportBytes) error = "The file is empty or too large to be a CursorSight settings file.";
            if (error != null) return false;

            string json = File.ReadAllText(path);
            using (JsonDocument doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }))
            {
                // At least one known setting, so an unrelated JSON file is not silently "imported" as defaults.
                if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.EnumerateObject().Any(p => KnownNames.Contains(p.Name)))
                {
                    error = "The file does not contain any CursorSight settings.";
                    return false;
                }
            }
            settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            settings?.Normalize();
            return settings != null;
        }
        catch (JsonException)
        {
            error = "The file is damaged or is not valid JSON.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            error = ex.Message;
        }
        return false;
    }
}
