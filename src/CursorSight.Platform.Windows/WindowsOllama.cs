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

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using CursorSight.Core.Platform;
using CursorSight.Core.Vision;
using Microsoft.Win32;

namespace CursorSight.Platform.Windows;

/// <summary>Runs Ollama's own installer, which needs no administrator rights, with the options Ollama's install script uses.</summary>
internal sealed class WindowsOllama : IOllamaProgram
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{44E83376-CE68-45EB-8FC1-393500EB558C}_is1";
    private const string ModelsVariable = "OLLAMA_MODELS";

    /// <summary>
    /// The files of a program started by a Store app land in that app's private folder, where nothing else finds them.
    /// Windows 11 lets a package name exceptions, and Packaging/Package.appxmanifest does that for Ollama.
    /// </summary>
    private static readonly bool CanInstall = !Win32.HasPackageIdentity() || (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) && ManifestAllowsOllama());

    private static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ollama");

    public OllamaPackage? Package => !CanInstall ? null
        : new(new Uri(OllamaPackage.Release + "OllamaSetup.exe"), 2109369192, "c9863bd8abebee1edc956b10513ee80e553e8a9e23c23b3b2ba342e9d4ffcd66", InstalledGb: 5);

    private static bool ManifestAllowsOllama()
    {
        try { return File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "AppxManifest.xml")).Contains(@"$(KnownFolder:LocalAppData)\Programs\Ollama<", StringComparison.Ordinal); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public bool CanUpdate => Package != null;
    public bool CanChooseFolder => true;
    public string InstallNote => "Ollama may open its own window. You can close it.";

    public string? Find()
    {
        string? registered = null;
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(UninstallKey);
            registered = key?.GetValue("InstallLocation") as string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return new[] { registered, DefaultFolder }.Where(f => !string.IsNullOrWhiteSpace(f) && Path.IsPathFullyQualified(f))
            .SelectMany(f => new[] { Path.Combine(f!, "ollama app.exe"), Path.Combine(f!, "ollama.exe") }).FirstOrDefault(File.Exists);
    }

    public bool Start(string program)
    {
        bool server = Path.GetFileNameWithoutExtension(program) == "ollama";
        ProcessStartInfo start = server ? new(program, ["serve"]) { CreateNoWindow = true } : new(program) { UseShellExecute = true };
        try
        {
            using Process? p = Process.Start(start);
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException) { return false; }
    }

    public OllamaPlace Recommend(double neededGb)
    {
        var usual = new OllamaPlace(DefaultFolder, OllamaVisionService.ModelsFolder(), Path.Combine(Path.GetTempPath(), "CursorSight"));
        bool ownModels = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ModelsVariable));
        double free = OllamaVisionService.FreeSpaceGb(DefaultFolder);
        if (ownModels || free < 0 || free >= neededGb) return usual;
        try
        {
            DriveInfo? roomy = DriveInfo.GetDrives().Where(d => d is { DriveType: DriveType.Fixed, IsReady: true }).MaxBy(d => d.AvailableFreeSpace);
            return roomy != null && roomy.AvailableFreeSpace / Math.Pow(1024, 3) >= neededGb ? In(roomy.RootDirectory.FullName) : usual;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return usual; }
    }

    public OllamaPlace In(string folder) => new(Path.Combine(folder, "Ollama"), Path.Combine(folder, "OllamaModels"), Path.Combine(folder, "CursorSightDownload"));

    public async Task<string?> InstallAsync(string package, OllamaPlace place, CancellationToken ct)
    {
        try
        {
            if (!string.Equals(place.Models, OllamaVisionService.ModelsFolder(), StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(place.Models);
                // For Ollama from now on, and for the one that the installer starts.
                Environment.SetEnvironmentVariable(ModelsVariable, place.Models, EnvironmentVariableTarget.User);
                Environment.SetEnvironmentVariable(ModelsVariable, place.Models);
            }
            using Process installer = Process.Start(new ProcessStartInfo(package, Arguments(place)) { UseShellExecute = false })!;
            await installer.WaitForExitAsync(ct).ConfigureAwait(false);
            return installer.ExitCode == 0 ? null : $"Its installer reported error {installer.ExitCode}.";
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return "Windows did not allow it: " + ex.Message;
        }
    }

    internal static string Arguments(OllamaPlace place)
    {
        const string Quiet = "/VERYSILENT /NORESTART /SUPPRESSMSGBOXES";
        // Without a folder, an update stays where Ollama already is.
        return place.Program.Length == 0 || place.Program == DefaultFolder ? Quiet : $"{Quiet} /DIR=\"{place.Program.TrimEnd('\\')}\"";
    }
}
