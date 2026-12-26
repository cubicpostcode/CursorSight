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
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using CursorSight.Core.Platform;
using CursorSight.Core.Vision;

namespace CursorSight.Platform.Linux;

/// <summary>
/// Puts Ollama's official GNU/Linux archive into ~/.local, where programs of one user belong. That needs no administrator
/// password. CursorSight starts it when vision AI is on. NVIDIA's CUDA software in the archive is not free software and is left
/// out. Graphics cards are used through Vulkan instead, which only the x64 archive has.
/// </summary>
internal sealed class LinuxOllama(string home) : IOllamaProgram
{
    private string Local => Path.Combine(home, ".local");
    private string Own => Path.Combine(Local, "bin", "ollama");

    public OllamaPackage? Package => RuntimeInformation.OSArchitecture switch
    {
        Architecture.X64 => new(new Uri(OllamaPackage.Release + "ollama-linux-amd64.tar.zst"), 1757318934, "af4d3fd9162092b20626fcf1c28903d45fffe4b32a58a10343121467122a802d", InstalledGb: 0.5),
        Architecture.Arm64 => new(new Uri(OllamaPackage.Release + "ollama-linux-arm64.tar.zst"), 1822722683, "9be76f2e6c315b9d60b4a4bdcf6620e91bb742ab238f0daffb71a4c8e110aaaa", InstalledGb: 0.5),
        _ => null
    };

    /// <summary>An Ollama that came with the system is updated by the system.</summary>
    public bool CanUpdate => false;
    public bool CanChooseFolder => false;
    public string InstallNote => !File.Exists("/proc/driver/nvidia/version") ? string.Empty
        : "NVIDIA's own software is left out, because it is not free software. " + (RuntimeInformation.OSArchitecture == Architecture.X64
            ? "Your NVIDIA card is used through Vulkan, if its driver offers that. Otherwise, descriptions take longer."
            : "Your NVIDIA card is then not used, and descriptions take longer.");

    // Full paths from PATH only: an entry such as "." must not run a program from the current folder.
    public string? Find() => (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(':').Where(Path.IsPathRooted)
        .Append("/usr/local/bin").Select(d => Path.Combine(d, "ollama")).Append(Own).FirstOrDefault(File.Exists);

    public bool Start(string program)
    {
        try
        {
            // In its own session, so that it does not end with the terminal CursorSight was started from.
            string log = Path.Combine(CacheFolder(), "ollama.log");
            Directory.CreateDirectory(CacheFolder());
            using Process? p = Process.Start(new ProcessStartInfo("/bin/sh", ["-c", "exec setsid \"$0\" serve >\"$1\" 2>&1 </dev/null", program, log]));
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException) { return false; }
    }

    public OllamaPlace Recommend(double neededGb) => new(Local, OllamaVisionService.ModelsFolder(), CacheFolder());

    public OllamaPlace In(string folder) => Recommend(0);

    private string CacheFolder()
    {
        string? cache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        return Path.Combine(Path.IsPathRooted(cache) ? cache! : Path.Combine(home, ".cache"), "CursorSight");
    }

    /// <summary>The folders cuda_v12, cuda_v13 and mlx_cuda_v13, which hold NVIDIA's libraries and what only works with them.</summary>
    internal static bool IsNonfree(string name) => name.Split('/').Any(part => part.Contains("cuda", StringComparison.OrdinalIgnoreCase));

    private static async Task UnpackAsync(Stream archive, string folder, CancellationToken ct)
    {
        string Inside(string name) => Path.GetFullPath(Path.Combine(folder, name)) is { } full && full.StartsWith(folder + "/", StringComparison.Ordinal)
            ? full : throw new InvalidDataException("The archive has a file outside its folder: " + name);

        await using var tar = new TarReader(archive);
        while (await tar.GetNextEntryAsync(cancellationToken: ct).ConfigureAwait(false) is { } entry)
        {
            if (entry.EntryType is TarEntryType.Directory or TarEntryType.GlobalExtendedAttributes || IsNonfree(entry.Name)) continue;
            string path = Inside(entry.Name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            switch (entry.EntryType)
            {
                case TarEntryType.SymbolicLink:
                    _ = Inside(Path.Combine(Path.GetDirectoryName(entry.Name)!, entry.LinkName));
                    File.CreateSymbolicLink(path, entry.LinkName);
                    break;
                case TarEntryType.HardLink:
                    File.Copy(Inside(entry.LinkName), path);
                    break;
                default:
                    await entry.ExtractToFileAsync(path, overwrite: true, ct).ConfigureAwait(false);
                    break;
            }
        }
    }

    public async Task<string?> InstallAsync(string package, OllamaPlace place, CancellationToken ct)
    {
        // Unpacked beside its place and moved there complete, so that a stop half way never leaves a broken Ollama.
        string fresh = Path.Combine(place.Program, ".ollama-new"), library = Path.Combine(place.Program, "lib", "ollama");
        try
        {
            if (Directory.Exists(fresh)) Directory.Delete(fresh, recursive: true);
            Directory.CreateDirectory(fresh);
            await using (FileStream file = File.OpenRead(package))
            await using (var plain = new ZstandardStream(file, CompressionMode.Decompress))
            {
                await UnpackAsync(plain, fresh, ct).ConfigureAwait(false);
            }
            Directory.CreateDirectory(Path.Combine(place.Program, "bin"));
            Directory.CreateDirectory(Path.Combine(place.Program, "lib"));
            if (Directory.Exists(library)) Directory.Delete(library, recursive: true);
            Directory.Move(Path.Combine(fresh, "lib", "ollama"), library);
            File.Move(Path.Combine(fresh, "bin", "ollama"), Path.Combine(place.Program, "bin", "ollama"), overwrite: true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return ex.Message;
        }
        finally
        {
            try { if (Directory.Exists(fresh)) Directory.Delete(fresh, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Core.Diagnostics.ErrorLog.Write(ex); }
        }
    }
}
