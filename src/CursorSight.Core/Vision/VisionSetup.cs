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

using CursorSight.Core.Engine;
using CursorSight.Core.Settings;
using CursorSight.Core.Speech;

namespace CursorSight.Core.Vision;

/// <summary>What the guided setup needs from the app around it.</summary>
public interface IVisionSetupHost
{
    /// <summary>Asks a yes or no question. <paramref name="yes"/> is the button that goes on.</summary>
    Task<bool> AskAsync(string title, string question, string yes);

    /// <summary>The installed Ollama program, or null.</summary>
    string? FindOllama();
    bool StartOllama(string program);
    void OpenDownloadPage();
}

/// <summary>
/// One guided path from nothing to a working description, for people who have never used local AI: find or start Ollama,
/// check its version, choose a model for this computer, let Ollama download it with spoken progress, load it, then
/// describe what is under the pointer. Nothing is started or downloaded without a yes.
/// </summary>
public sealed class VisionSetup(CursorSightEngine engine, IVisionSetupHost host) : IDisposable
{
    private const string Later = "choose Set Up Vision AI again, or say set up vision.";
    private readonly Lock _lock = new();
    private CancellationTokenSource? _running;
    private bool _disposed;

    private OllamaVisionService Vision => engine.Vision;
    private AppSettings S => engine.Settings;

    /// <summary>How often a starting Ollama is asked whether it is ready, 40 times at most.</summary>
    public TimeSpan StartInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Free gigabytes where Ollama keeps its models, or -1 if unknown.</summary>
    public Func<double> FreeSpaceGb { get; init; } = OllamaVisionService.FreeSpaceGb;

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
    public async Task RunAsync()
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
            bool stop = await host.AskAsync("Vision AI Setup", "Vision AI setup is still running. Stop it? A download continues where it stopped when you start again.", "_Stop Setup").ConfigureAwait(false);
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
            await SetUpAsync(mine.Token).ConfigureAwait(false);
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

    /// <summary>Asks whether to set up vision AI now, because it was needed and is not ready.</summary>
    public async Task OfferAsync(string reason)
    {
        if (IsRunning) engine.Say("Vision AI setup is still running.");
        else if (await host.AskAsync("Set Up Vision AI", reason + " Set it up now? CursorSight guides you through every step.", "_Set Up Now").ConfigureAwait(false)) await RunAsync().ConfigureAwait(false);
    }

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
            if (status.IsRunning && OllamaVisionService.IsInstalled(status.Models, S.OllamaModel)) await Vision.WarmUpAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OllamaUnavailableException or HttpRequestException or IOException)
        {
            // The user hears about it when they ask for a description.
        }
    }

    // ------------------------------------------------------------------ steps

    private async Task SetUpAsync(CancellationToken ct)
    {
        engine.Say("Setting up local vision AI. Checking for Ollama.");
        OllamaStatus status = await Vision.CheckStatusAsync(ct).ConfigureAwait(false);
        if (!status.IsRunning)
        {
            if (await StartOllamaAsync(ct).ConfigureAwait(false) is not { } started) return;
            status = started;
        }

        if (await Vision.GetVersionAsync(ct).ConfigureAwait(false) is { } version && version < OllamaVisionService.MinimumVersion)
        {
            engine.Say($"Your Ollama version {version} is too old for the vision models. Update Ollama from ollama.com, then {Later}");
            return;
        }

        string model = ChooseModel(status.Models);
        if (!OllamaVisionService.IsInstalled(status.Models, model))
        {
            if (!await DownloadAsync(model, ct).ConfigureAwait(false)) return;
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

    private async Task<OllamaStatus?> StartOllamaAsync(CancellationToken ct)
    {
        if (host.FindOllama() is not { } program)
        {
            if (await host.AskAsync("Get Ollama",
                    "Vision AI needs Ollama, free software that runs AI on this computer, without sending your screen anywhere. Open the Ollama download page in your web browser?",
                    "_Open Download Page").ConfigureAwait(false))
            {
                host.OpenDownloadPage();
                engine.Say($"When Ollama is installed, {Later} CursorSight does the rest.");
            }
            return null;
        }
        if (!await host.AskAsync("Start Ollama", "Ollama is installed but not running. Start it now?", "_Start Ollama").ConfigureAwait(false)) return null;

        ct.ThrowIfCancellationRequested();
        engine.Say("Starting Ollama.");
        if (host.StartOllama(program))
        {
            using var busy = new Timer(_ => engine.PlayWorking(), null, 1500, 1500);
            for (int i = 0; i < 40; i++)
            {
                await Task.Delay(StartInterval, ct).ConfigureAwait(false);
                if (await Vision.CheckStatusAsync(ct).ConfigureAwait(false) is { IsRunning: true } status) return status;
            }
        }
        engine.Say($"Ollama did not start. Start it yourself, then {Later}");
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

    private async Task<bool> DownloadAsync(string model, CancellationToken ct)
    {
        string size = AppSettingsModels.DownloadSize(model) ?? "several gigabytes";
        double free = FreeSpaceGb();
        if (free >= 0 && free < AppSettingsModels.DownloadGb(model) + 1.5)
        {
            engine.Say($"There is not enough free disk space. The vision model needs about {size}, and the drive has {free:0.#} gigabytes free.");
            return false;
        }
        if (!await host.AskAsync("Download Vision Model",
                $"Let Ollama download the vision model {model}, about {size}? It downloads once, then runs on this computer without internet. It can take 5 to 20 minutes or more, and CursorSight tells you the progress.",
                $"_Download ({size})").ConfigureAwait(false)) return false;

        ct.ThrowIfCancellationRequested();
        engine.Say("Downloading the vision model. You can go on using CursorSight. To stop, choose Set Up Vision AI again.");
        await Vision.PullModelAsync(model, new Milestones(this), ct).ConfigureAwait(false);
        Report(string.Empty);
        Vision.ClearModelCache();
        engine.Say("Download finished.");
        return true;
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
    private sealed class Milestones(VisionSetup setup) : IProgress<int>
    {
        private int _next = 25;

        public void Report(int percent)
        {
            setup.Report($"Downloading vision model: {percent}%");
            if (percent < _next || percent >= 100) return;
            _next = percent / 25 * 25;
            setup.SayProgress($"Download {_next} percent.");
            _next += 25;
        }
    }

    private void SayProgress(string text) => engine.Say(text);
}
