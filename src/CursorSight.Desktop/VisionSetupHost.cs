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

using System.Diagnostics;
using CursorSight.Core.Vision;

namespace CursorSight.Desktop;

/// <summary>Finds and starts Ollama on each system. Only ever called after the user said yes.</summary>
internal sealed class VisionSetupHost(Func<string, string, string, Task<bool>> ask) : IVisionSetupHost
{
    public Task<bool> AskAsync(string title, string question, string yes) => ask(title, question, yes);

    public string? FindOllama() => Candidates().FirstOrDefault(p => File.Exists(p) || Directory.Exists(p));

    private static IEnumerable<string> Candidates()
    {
        if (OperatingSystem.IsWindows())
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ollama");
            return [Path.Combine(folder, "ollama app.exe"), Path.Combine(folder, "ollama.exe")];
        }
        if (OperatingSystem.IsMacOS()) return ["/Applications/Ollama.app"];
        // Full paths from PATH only: an entry such as "." must not run a program from the current folder.
        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(':').Where(Path.IsPathRooted).Append("/usr/local/bin").Select(d => Path.Combine(d, "ollama"));
    }

    public bool StartOllama(string program)
    {
        try
        {
            ProcessStartInfo start = OperatingSystem.IsMacOS() ? new("open", ["-a", program])
                : Path.GetFileNameWithoutExtension(program) == "ollama" ? new(program, ["serve"]) { CreateNoWindow = true }
                : new(program) { UseShellExecute = true };
            using Process? p = Process.Start(start);
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    public void OpenDownloadPage()
    {
        try { Process.Start(new ProcessStartInfo("https://ollama.com/download") { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { Core.Diagnostics.ErrorLog.Write(ex); }
    }
}
