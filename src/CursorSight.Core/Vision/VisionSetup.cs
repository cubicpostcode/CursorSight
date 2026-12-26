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

using System.Text;
using CursorSight.Core.Engine;
using CursorSight.Core.Platform;
using CursorSight.Core.Settings;
using CursorSight.Core.Speech;

namespace CursorSight.Core.Vision;

public enum SetupAnswer { No, Yes, OtherFolder }

/// <summary>What the guided setup needs from the app around it.</summary>
public interface IVisionSetupHost
{
    /// <summary>Asks a question. <paramref name="yes"/> is the button that goes on and has the focus.</summary>
    Task<SetupAnswer> AskAsync(string title, string question, string yes, bool canChooseFolder = false);
    Task<string?> PickFolderAsync(string title);
    void OpenDownloadPage();
}

/// <summary>
/// One guided path from nothing to a working description, for people who have never used local AI: see what is already
/// here, recommend what is missing and where to put it, and after a single OK install, download, load and describe.
/// Nothing is downloaded or installed without that OK, and there is never a second question.
/// </summary>
public sealed class VisionSetup(CursorSightEngine engine, IVisionSetupHost host) : IDisposable
{
    private const string Later = "choose Set Up Vision AI again, or say set up vision.";
    private readonly Lock _lock = new();
    private CancellationTokenSource? _running;
    private bool _disposed;

    private OllamaVisionService Vision => engine.Vision;
    private IOllamaProgram? Ollama => engine.Platform.Ollama;
    private AppSettings S => engine.Settings;

    /// <summary>How often a starting Ollama is asked whether it is ready, 40 times at most.</summary>
    public TimeSpan StartInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Free gigabytes on the drive of a folder, or -1 if unknown.</summary>
    public Func<string, double> FreeSpaceGb { get; init; } = OllamaVisionService.FreeSpaceGb;

    /// <summary>Text for the status line, such as "Downloading vision model: 40%", or empty.</summary>
    public string Progress { get; private set; } = string.Empty;
    public event Action? ProgressChanged;

    public bool IsRunning { get { lock (_lock) return _running != null; } }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _running?.Cancel();
        }
    }

    /// <summary>Runs the setup. When it is already running, offers to stop it: a download can take long or cost money.</summary>
    /// <param name="reason">Why CursorSight brings it up by itself. Then it always asks before doing anything.</param>
    public async Task RunAsync(string? reason = null)
    {
        var mine = new CancellationTokenSource();
        CancellationTokenSource? other;
        lock (_lock)
        {
            if (_disposed) return;
            other = _running;
            _running ??= mine;
        }
        if (other != null)
        {
            mine.Dispose();
            bool stop = await host.AskAsync("Vision AI Setup", "Vision AI setup is still running. Stop it? A download continues where it stopped when you start again.", "_Stop Setup").ConfigureAwait(false) == SetupAnswer.Yes;
            lock (_lock)
            {
                if (!stop || !ReferenceEquals(_running, other)) return;
                other.Cancel();
            }
            engine.Say("Vision AI setup stopped.");
            return;
        }

        try
        {
            await SetUpAsync(reason, mine.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stopped by the user, or closing.
        }
        catch (OllamaUnavailableException ex)
        {
            if (!mine.IsCancellationRequested) engine.Say("Vision AI setup stopped. " + engine.VisionProblem(ex));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            if (!mine.IsCancellationRequested) engine.Say("Vision AI setup stopped. The connection to Ollama was lost.");
        }
        finally
        {
            lock (_lock) _running = null;
            mine.Dispose();
            Report(string.Empty);
        }
    }

    /// <summary>Offers the setup because vision AI was needed and is not ready.</summary>
    public async Task OfferAsync(string reason)
    {
        if (IsRunning) engine.Say("Vision AI setup is still running." + (Progress.Length > 0 ? $" {Progress}." : string.Empty));
        else await RunAsync(reason).ConfigureAwait(false);
    }

    /// <summary>Once, when CursorSight starts for the first time. Not where pictures could not be described anyway.</summary>
    public Task WelcomeAsync() => engine.Capabilities.Works(Capability.ScreenCapture) && Ollama != null && !S.EnableOllama
        ? OfferAsync("Welcome to CursorSight.") : Task.CompletedTask;

    /// <summary>After vision AI was switched on by hand: offers the setup if it cannot work yet.</summary>
    public async Task CheckReadyAsync()
    {
        if (IsRunning) return;
        OllamaStatus status = await Vision.CheckStatusAsync(CancellationToken.None).ConfigureAwait(false);
        if (!status.IsRunning) await OfferAsync("Ollama, which runs vision AI, is not running.").ConfigureAwait(false);
        else if (!OllamaVisionService.IsInstalled(status.Models, S.OllamaModel)) await OfferAsync($"The vision model {S.OllamaModel} is not downloaded yet.").ConfigureAwait(false);
    }

    /// <summary>Loads the model in the background so that the first description is quick. Does nothing when vision AI is off.</summary>
    public async Task WarmUpQuietlyAsync()
    {
        try
        {
            if (!S.EnableOllama) return;
            OllamaStatus status = await Vision.CheckStatusAsync(CancellationToken.None).ConfigureAwait(false);
            // Ollama does not start with every system by itself.
            if (!status.IsRunning && Ollama?.Find() is { } program && Ollama.Start(program)) status = await WaitForOllamaAsync(40, CancellationToken.None).ConfigureAwait(false) ?? status;
            if (status.IsRunning && OllamaVisionService.IsInstalled(status.Models, S.OllamaModel)) await Vision.WarmUpAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OllamaUnavailableException or HttpRequestException or IOException)
        {
            // The user hears about it when they ask for a description.
        }
    }

    // ------------------------------------------------------------------ steps

    private async Task SetUpAsync(string? reason, CancellationToken ct)
    {
        if (reason == null) engine.Say("Setting up vision AI. Checking what is already on this computer.");
        OllamaStatus status = await Vision.CheckStatusAsync(ct).ConfigureAwait(false);
        string? program = status.IsRunning ? null : Ollama?.Find();
        // The user chose the setup, so an installed Ollama is simply started. After that it can say what it has.
        if (program != null && reason == null)
        {
            if (await StartAsync(program, ct).ConfigureAwait(false) is not { } started) return;
            (status, program) = (started, null);
        }

        Version? version = status.IsRunning ? await Vision.GetVersionAsync(ct).ConfigureAwait(false) : null;
        bool old = version != null && version < OllamaVisionService.MinimumVersion; // Without a version, "<" would say yes.
        OllamaPackage? install = (!status.IsRunning && program == null) || (old && Ollama is { CanUpdate: true }) ? Ollama?.Package : null;
        if (old && install == null)
        {
            engine.Say($"Your Ollama version {version} is too old for the vision models. Update Ollama from ollama.com, then {Later}");
            return;
        }
        if (!status.IsRunning && program == null && install == null)
        {
            await OfferPageAsync(reason).ConfigureAwait(false);
            return;
        }

        string model = ChooseModel(status.Models);
        bool download = !OllamaVisionService.IsInstalled(status.Models, model);
        // A stopped Ollama cannot say which models it has, so nothing is ruled out for lack of space yet.
        double modelGb = download && program == null ? AppSettingsModels.DownloadGb(model) + 1.5 : 0;
        double programGb = install == null ? 0 : install.Gb + install.InstalledGb;
        OllamaPlace place = install != null && !old ? Ollama!.Recommend(programGb + modelGb) : new(string.Empty, OllamaVisionService.ModelsFolder(), Path.Combine(Path.GetTempPath(), "CursorSight"));
        if (Shortage(place, programGb, modelGb) is { } shortage)
        {
            engine.Say(shortage);
            return;
        }

        while (reason != null || install != null || download)
        {
            string question = Question(reason, status.IsRunning ? version : null, program != null, old, install, download ? model : null, place);
            bool choose = install != null && !old && Ollama!.CanChooseFolder;
            string yes = install != null ? "_OK, Install" : download ? "_OK, Download" : "_OK";
            SetupAnswer answer = await host.AskAsync("Set Up Vision AI", question, yes, choose).ConfigureAwait(false);
            if (answer == SetupAnswer.Yes) break;
            if (answer == SetupAnswer.No)
            {
                engine.Say("Vision AI is not set up. To do it later, choose Set Up Vision AI in the Vision menu.");
                return;
            }
            if (await host.PickFolderAsync("Folder for Ollama and its models").ConfigureAwait(false) is not { } folder) continue;
            OllamaPlace other = Ollama!.In(folder);
            if (Shortage(other, programGb, modelGb) is { } problem) engine.Say(problem);
            else place = other;
        }
        ct.ThrowIfCancellationRequested();

        if (install != null)
        {
            if (await InstallAsync(install, place, download, ct).ConfigureAwait(false) is not { } installed) return;
            status = installed;
        }
        else if (program != null)
        {
            if (await StartAsync(program, ct).ConfigureAwait(false) is not { } started) return;
            status = started;
            // An installed Ollama that was not running can have a vision model already.
            model = ChooseModel(status.Models);
        }
        if (!OllamaVisionService.IsInstalled(status.Models, model))
        {
            engine.Say((install != null ? "Step 2 of 2: downloading" : "Downloading") + " the vision model. You can go on using CursorSight. To stop, choose Set Up Vision AI again.");
            await Vision.PullModelAsync(model, new Milestones(this, "Downloading vision model"), ct).ConfigureAwait(false);
            Report(string.Empty);
            Vision.ClearModelCache();
            engine.Say("Download finished.");
        }
        ct.ThrowIfCancellationRequested();

        if (!(await Vision.GetModelInfoAsync(model, ct).ConfigureAwait(false)).SupportsVision)
        {
            engine.Say($"The model {model} cannot see images. Choose {AppSettingsModels.Recommended} in Settings, More Settings, then try again.");
            return;
        }

        // Only now, so that a setup that stops half way leaves the settings as they were.
        S.OllamaModel = model;
        S.EnableOllama = true;
        engine.ApplySettings();
        await LoadAsync(ct).ConfigureAwait(false);
        engine.Say("Vision AI is ready. Press Control+D in this window or say describe this, any time. Here is what is under your pointer.");
        engine.DescribeHere(interrupt: false);
    }

    /// <summary>One text with everything to agree to: what is here, what is missing, how much it is, and where it goes.</summary>
    private string Question(string? reason, Version? version, bool stopped, bool old, OllamaPackage? install, string? model, OllamaPlace place)
    {
        var text = new StringBuilder(reason == null ? string.Empty : reason + " ");
        text.Append("CursorSight can tell you what pictures show, with AI that runs on this computer. It is free, and your screen is never sent anywhere.\n\n");
        if (stopped)
        {
            text.Append($"Ollama, which runs the AI, is already installed. CursorSight starts it, and downloads the vision model if it is missing: {Size(model!)}, in {place.Models}.");
            return text.ToString();
        }
        if (install == null) text.Append(version != null ? $"Already installed: Ollama {version}, which runs the AI.\n" : "Already installed: Ollama, which runs the AI.\n");
        if (install == null && model == null) return text.Append("The vision model is here too. Turn vision AI on?").ToString();
        text.Append(install != null ? "Recommended installation:\n" : "Still needed:\n");
        if (old) text.Append($"• A newer Ollama, because version {version} is too old: {install!.Gb:0.#} gigabytes. Your models are kept.\n");
        else if (install != null) text.Append($"• Ollama, which runs the AI: {install.Gb:0.#} gigabytes, in {place.Program}\n");
        if (model != null) text.Append($"• The vision model {model}: {Size(model)}, in {place.Models}\n");
        double free = FreeSpaceGb(place.Models);
        if (free >= 0) text.Append($"There is enough space: {free:0} gigabytes are free.\n");
        return text.Append("\nThe downloads come from Ollama. How long they take depends on your internet connection. CursorSight does everything else and tells you the progress.").ToString();
    }

    private static string Size(string model) => AppSettingsModels.DownloadSize(model) is { } size ? "about " + size : "several gigabytes";

    private string? Shortage(OllamaPlace place, double programGb, double modelGb)
    {
        // One drive must hold both. Where drives cannot be told apart by name, that is assumed.
        bool together = programGb > 0 && string.Equals(Path.GetPathRoot(place.Program), Path.GetPathRoot(place.Models), StringComparison.OrdinalIgnoreCase);
        return Check(place.Models, modelGb + (together ? programGb : 0)) ?? (programGb > 0 && !together && place.Program.Length > 0 ? Check(place.Program, programGb) : null);

        string? Check(string folder, double needed)
        {
            double free = FreeSpaceGb(folder);
            return needed <= 0 || free < 0 || free >= needed ? null
                : $"There is not enough free disk space for vision AI. It needs about {Math.Ceiling(needed):0} gigabytes, and the drive of {folder} has {free:0.#} gigabytes free.";
        }
    }

    private async Task OfferPageAsync(string? reason)
    {
        if (await host.AskAsync("Set Up Vision AI", (reason == null ? string.Empty : reason + " ") +
                "To describe pictures, CursorSight needs Ollama, free software that runs AI on this computer, without sending your screen anywhere. Open the Ollama download page in your web browser?",
                "_Open Download Page").ConfigureAwait(false) != SetupAnswer.Yes) return;
        host.OpenDownloadPage();
        engine.Say($"When Ollama is installed, {Later} CursorSight does the rest.");
    }

    private async Task<OllamaStatus?> InstallAsync(OllamaPackage package, OllamaPlace place, bool modelToo, CancellationToken ct)
    {
        string step = modelToo ? "Step 1 of 2: " : string.Empty;
        string file = Path.Combine(place.Download, package.FileName);
        engine.Say(step + "downloading Ollama. You can go on using CursorSight. To stop, choose Set Up Vision AI again.");
        try
        {
            await VerifiedDownload.SaveAsync(package.Address, file, package.Bytes, package.Sha256, new Milestones(this, "Downloading Ollama"), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException)
        {
            engine.Say($"Ollama could not be downloaded. {ex.Message} To go on, {Later}");
            return null;
        }

        Report("Installing Ollama");
        engine.Say($"Installing Ollama. This can take a few minutes. {Ollama!.InstallNote}".TrimEnd());
        using var busy = new Timer(_ => engine.PlayWorking(), null, 1500, 1500);
        if (await Ollama.InstallAsync(file, place, ct).ConfigureAwait(false) is { } problem)
        {
            engine.Say($"Ollama could not be installed. {problem} You can install it yourself from ollama.com. Then {Later}");
            return null;
        }
        try
        {
            File.Delete(file);
            if (!Directory.EnumerateFileSystemEntries(place.Download).Any()) Directory.Delete(place.Download);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Diagnostics.ErrorLog.Write(ex); }

        // Some installers start it, some do not.
        OllamaStatus? status = await WaitForOllamaAsync(8, ct).ConfigureAwait(false);
        if (status == null && Ollama.Find() is { } program) status = await StartAsync(program, ct).ConfigureAwait(false);
        else if (status == null) engine.Say($"Ollama was installed, but cannot be found. Restart the computer, then {Later}");
        Report(string.Empty);
        Vision.ClearModelCache();
        return status;
    }

    private async Task<OllamaStatus?> StartAsync(string program, CancellationToken ct)
    {
        engine.Say("Starting Ollama.");
        using var busy = new Timer(_ => engine.PlayWorking(), null, 1500, 1500);
        if (Ollama!.Start(program) && await WaitForOllamaAsync(40, ct).ConfigureAwait(false) is { } status) return status;
        engine.Say($"Ollama did not start. Start it yourself, then {Later}");
        return null;
    }

    private async Task<OllamaStatus?> WaitForOllamaAsync(int tries, CancellationToken ct)
    {
        for (int i = 0; i < tries; i++)
        {
            await Task.Delay(StartInterval, ct).ConfigureAwait(false);
            if (await Vision.CheckStatusAsync(ct).ConfigureAwait(false) is { IsRunning: true } status) return status;
        }
        return null;
    }

    /// <summary>
    /// A model name the user typed is respected. A preset that is not downloaded gives way to one that is, or else to the
    /// best fit for this computer's memory, so that the first download is the right one.
    /// </summary>
    private string ChooseModel(IReadOnlyList<string> installed)
    {
        string model = S.OllamaModel.Trim();
        bool preset = AppSettingsModels.Presets.Contains(model, StringComparer.OrdinalIgnoreCase);
        bool usable = model.Length > 0 && !OllamaVisionService.IsCloudModel(model) && (!preset || OllamaVisionService.IsInstalled(installed, model));
        return usable ? model : AppSettingsModels.Presets.FirstOrDefault(p => OllamaVisionService.IsInstalled(installed, p)) ?? OllamaVisionService.RecommendedModel();
    }

    /// <summary>The very first load can take one or two minutes. Silence for that long sounds like a crash, so say what is going on.</summary>
    private async Task LoadAsync(CancellationToken ct)
    {
        // Also in the status line, because moving the pointer replaces what is said.
        Report("Loading the vision model");
        engine.Say("Getting the vision model ready. The first time can take a minute or two.");
        using var busy = new Timer(_ => engine.PlayWorking(), null, 1500, 1500);
        using var calm = new Timer(_ => engine.Say("Still loading. The first start is the slowest. After this, it is usually much quicker."), null, 30_000, 45_000);
        await Vision.WarmUpAsync(ct).ConfigureAwait(false);
        Report(string.Empty);
    }

    private void Report(string text)
    {
        if (text == Progress) return;
        Progress = text;
        ProgressChanged?.Invoke();
    }

    /// <summary>Shows every percent, but says only the quarters. Runs on the download's own thread, so the order is right.</summary>
    private sealed class Milestones(VisionSetup setup, string what) : IProgress<int>
    {
        private int _next = 25;

        public void Report(int percent)
        {
            setup.Report($"{what}: {percent}%");
            if (percent < _next || percent >= 100) return;
            _next = percent / 25 * 25;
            setup.SayProgress($"Download {_next} percent.");
            _next += 25;
        }
    }

    private void SayProgress(string text) => engine.Say(text);
}
