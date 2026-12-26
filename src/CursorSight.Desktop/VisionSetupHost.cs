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

/// <summary>The questions and the web page of the guided vision setup.</summary>
internal sealed class VisionSetupHost(Func<string, string, string, bool, Task<SetupAnswer>> ask, Func<string, Task<string?>> pickFolder) : IVisionSetupHost
{
    public Task<SetupAnswer> AskAsync(string title, string question, string yes, bool canChooseFolder) => ask(title, question, yes, canChooseFolder);

    public Task<string?> PickFolderAsync(string title) => pickFolder(title);

    public void OpenDownloadPage()
    {
        try { Process.Start(new ProcessStartInfo("https://ollama.com/download") { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { Core.Diagnostics.ErrorLog.Write(ex); }
    }
}
