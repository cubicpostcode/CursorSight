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

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using CursorSight.Core.Engine;
using CursorSight.Core.Geometry;
using CursorSight.Core.Platform;
using CursorSight.Core.Settings;
using CursorSight.Core.Vision;
using SkiaSharp;

namespace CursorSight.Tests;

/// <summary>A small HTTP server that answers like Ollama, on a free port. Tests never talk to a real Ollama.</summary>
internal sealed class FakeOllama : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    public ConcurrentQueue<string> Requests { get; } = [];
    public List<string> Models { get; } = [];
    public string Version = "0.40.0", Capabilities = "\"completion\",\"vision\"";
    public bool HoldDownload;
    /// <summary>The installer. The first connection breaks off half way.</summary>
    public readonly byte[] Program = Enumerable.Range(0, 300_000).Select(i => (byte)(i * 7 % 251)).ToArray();
    private int _breaks = 1;
    public Task ChatGate = Task.CompletedTask;
    public volatile bool Loaded = true;
    public readonly TaskCompletionSource DownloadDropped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int Port { get; }

    public FakeOllama()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(async () =>
        {
            try { while (true) _ = ServeAsync(await _listener.AcceptTcpClientAsync()); }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
        });
    }

    public void Dispose() => _listener.Dispose();

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        try
        {
            NetworkStream stream = client.GetStream();
            var data = new List<byte>();
            var buffer = new byte[65536];
            int head;
            while ((head = Encoding.ASCII.GetString(data.ToArray()).IndexOf("\r\n\r\n", StringComparison.Ordinal)) < 0) await ReadMore();
            string header = Encoding.ASCII.GetString(data.ToArray(), 0, head);
            string? length = header.Split("\r\n").FirstOrDefault(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))?[15..];
            while (data.Count < head + 4 + int.Parse(length ?? "0", System.Globalization.CultureInfo.InvariantCulture)) await ReadMore();
            string path = header.Split(' ')[1], body = Encoding.UTF8.GetString(data.ToArray(), head + 4, data.Count - head - 4);
            Requests.Enqueue(path);
            if (path == "/OllamaSetup")
            {
                string? range = header.Split("\r\n").FirstOrDefault(l => l.StartsWith("Range:", StringComparison.OrdinalIgnoreCase));
                int from = range == null ? 0 : int.Parse(range.Split('=')[1].TrimEnd('-'), System.Globalization.CultureInfo.InvariantCulture);
                if (from > 0) Requests.Enqueue("continued");
                await Send($"HTTP/1.1 {(from > 0 ? 206 : 200)} OK\r\nContent-Length: {Program.Length - from}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(Program.AsMemory(from, Interlocked.Decrement(ref _breaks) == 0 ? Program.Length / 2 : Program.Length - from));
                await stream.FlushAsync();
                await Task.Delay(50);
                return;
            }

            await Send("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n");
            switch (path)
            {
                case "/api/tags": await Send("{\"models\":[" + string.Join(",", Models.Select(m => $"{{\"name\":\"{m}\",\"digest\":\"sha256:ab\",\"size\":1}}")) + "]}"); break;
                case "/api/ps": await Send(Loaded ? "{\"models\":[{\"name\":\"qwen3-vl:4b-instruct\"}]}" : "{\"models\":[]}"); break;
                case "/api/version": await Send($"{{\"version\":\"{Version}\"}}"); break;
                case "/api/show": await Send($"{{\"capabilities\":[{Capabilities}]}}"); break;
                case "/api/pull":
                    foreach (int done in new[] { 10, 30, 80 }) await Send($"{{\"status\":\"pulling\",\"digest\":\"a\",\"total\":100,\"completed\":{done}}}\n");
                    if (HoldDownload)
                    {
                        try { if (await stream.ReadAsync(buffer) == 0) DownloadDropped.TrySetResult(); }
                        catch (IOException) { DownloadDropped.TrySetResult(); }
                        return;
                    }
                    Models.Add(System.Text.Json.Nodes.JsonNode.Parse(body)!["model"]!.GetValue<string>());
                    await Send("{\"status\":\"success\"}\n");
                    break;
                case "/api/chat":
                    await ChatGate;
                    Loaded = true;
                    await Send("{\"message\":{\"role\":\"assistant\",\"content\":\"A red square.\"},\"done\":true}\n"); break;
            }

            async Task ReadMore()
            {
                int n = await stream.ReadAsync(buffer);
                if (n == 0) throw new IOException("closed");
                data.AddRange(buffer.AsSpan(0, n));
            }
            async Task Send(string text) => await stream.WriteAsync(Encoding.UTF8.GetBytes(text));
        }
        catch (IOException) { }
    }
}

public sealed class VisionSetupTests : IDisposable, IVisionSetupHost, IOllamaProgram
{
    private static readonly MonitorInfo Screen = new(new PixelRect(0, 0, 1000, 1000), true);
    private readonly FakeSpeech _speech = new();
    private readonly AppSettings _settings = new();
    private readonly CursorSightEngine _engine;
    private readonly VisionSetup _setup;
    private readonly List<string> _asked = [];
    private FakeOllama? _server;
    private Func<string, SetupAnswer> _answer = _ => SetupAnswer.Yes;
    private readonly string _downloads = Path.Combine(Path.GetTempPath(), "cursorsight-test-" + Guid.NewGuid().ToString("N"));
    private FakeOllama? _web;
    private string? _installed, _pickedFolder, _installProblem;
    private OllamaPlace? _place;
    private string? _program;
    private bool _pageOpened;
    private double _free = 100;

    public VisionSetupTests()
    {
        _engine = new CursorSightEngine(new PlatformServices
        {
            Name = "Test",
            Capabilities = new CapabilityReport(new Dictionary<Capability, CapabilityStatus> { [Capability.PointerTracking] = CapabilityStatus.Available, [Capability.ScreenCapture] = CapabilityStatus.Available }),
            Pointer = new FakePointer(Screen), Capture = new FakeCapture(SKColors.Red), Speech = _speech, Ollama = this
        }, _settings, _ => { }, new FakeOcr());
        _setup = new VisionSetup(_engine, this) { StartInterval = TimeSpan.FromMilliseconds(20), FreeSpaceGb = _ => _free };
        _settings.OllamaEndpoint = "http://127.0.0.1:9";
    }

    public void Dispose() { _setup.Dispose(); _engine.Dispose(); _server?.Dispose(); _web?.Dispose(); if (Directory.Exists(_downloads)) Directory.Delete(_downloads, true); }

    Task<SetupAnswer> IVisionSetupHost.AskAsync(string title, string question, string yes, bool canChooseFolder)
    {
        lock (_asked) _asked.Add(question);
        TestContext.Current.TestOutputHelper?.WriteLine("ASKED: " + question);
        return Task.FromResult(_answer(question));
    }
    Task<string?> IVisionSetupHost.PickFolderAsync(string title) => Task.FromResult(_pickedFolder);
    void IVisionSetupHost.OpenDownloadPage() => _pageOpened = true;

    OllamaPackage? IOllamaProgram.Package => _web == null ? null
        : new(new Uri($"http://127.0.0.1:{_web.Port}/OllamaSetup"), _web.Program.Length, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(_web.Program)), 5);
    bool IOllamaProgram.CanUpdate => true;
    bool IOllamaProgram.CanChooseFolder => true;
    string IOllamaProgram.InstallNote => string.Empty;
    string? IOllamaProgram.Find() => _program;
    bool IOllamaProgram.Start(string program) { StartServer(_onDisk); return true; }
    OllamaPlace IOllamaProgram.Recommend(double neededGb) => new("/usual/program", "/usual/models", _downloads);
    OllamaPlace IOllamaProgram.In(string folder) => new(folder + "/Ollama", folder + "/OllamaModels", _downloads);
    Task<string?> IOllamaProgram.InstallAsync(string package, OllamaPlace place, CancellationToken ct)
    {
        Assert.Equal(_web!.Program, File.ReadAllBytes(package));
        (_installed, _place) = (package, place);
        if (_installProblem == null) _program = "ollama";
        if (_server != null) _server.Version = "0.40.26";
        else if (_installerStartsIt && _installProblem == null) StartServer();
        return Task.FromResult(_installProblem);
    }
    private string[] _onDisk = [];
    private bool _installerStartsIt = true;

    private FakeOllama StartServer(params string[] models)
    {
        _server = new FakeOllama();
        _server.Models.AddRange(models);
        _settings.OllamaEndpoint = $"http://127.0.0.1:{_server.Port}";
        return _server;
    }

    private void Hear(string part)
    {
        var heard = new List<string>();
        for (int i = 0; i < 12; i++)
        {
            heard.Add(_speech.Next());
            if (heard[^1].Contains(part, StringComparison.OrdinalIgnoreCase)) return;
        }
        Assert.Fail($"Did not hear '{part}', but: {string.Join(" | ", heard)}");
    }

    [Fact]
    public async Task One_OK_goes_from_an_empty_computer_to_the_first_description()
    {
        VerifiedDownload.Pause = TimeSpan.FromMilliseconds(50);
        _web = new FakeOllama();
        _installerStartsIt = false;
        await _setup.WelcomeAsync();
        string question = Assert.Single(_asked);
        foreach (string s in new[] { "Welcome", "/usual/program", "/usual/models", AppSettingsModels.DownloadSize(OllamaVisionService.RecommendedModel())!, OllamaVisionService.RecommendedModel() }) Assert.Contains(s, question, StringComparison.Ordinal);
        foreach (string s in new[] { "Step 1 of 2: downloading Ollama", "Installing Ollama", "Step 2 of 2", "Download finished", "is ready", "A red square" }) Hear(s);
        Assert.Contains("continued", _web.Requests);
        Assert.False(File.Exists(_installed));
        Assert.True(_settings.EnableOllama);
        Assert.Contains(_settings.OllamaModel, _server!.Models);
    }

    [Fact]
    public async Task Another_folder_is_used_for_both()
    {
        VerifiedDownload.Pause = TimeSpan.FromMilliseconds(50);
        _web = new FakeOllama();
        _pickedFolder = "/other";
        _answer = q => q.Contains("/usual/", StringComparison.Ordinal) ? SetupAnswer.OtherFolder : SetupAnswer.Yes;
        await _setup.RunAsync();
        Assert.Equal(2, _asked.Count);
        Assert.Contains("/other/OllamaModels", _asked[1], StringComparison.Ordinal);
        Assert.Equal("/other/Ollama", _place!.Program);
    }

    [Fact]
    public async Task A_failed_installation_says_why_and_changes_nothing()
    {
        VerifiedDownload.Pause = TimeSpan.FromMilliseconds(50);
        _web = new FakeOllama();
        _installProblem = "Error 5.";
        await _setup.RunAsync();
        Hear("could not be installed. Error 5.");
        Assert.False(_settings.EnableOllama);
        Assert.Null(_server);
    }

    [Fact]
    public async Task A_changed_download_is_never_run()
    {
        using var web = new FakeOllama();
        string file = Path.Combine(_downloads, "setup");
        VerifiedDownload.Pause = TimeSpan.FromMilliseconds(50);
        IOException ex = await Assert.ThrowsAsync<IOException>(() => VerifiedDownload.SaveAsync(new Uri($"http://127.0.0.1:{web.Port}/OllamaSetup"), file, web.Program.Length, new string('0', 64), new Progress<int>(), TestContext.Current.CancellationToken));
        Assert.Contains("damaged", ex.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_downloads));
        await Assert.ThrowsAsync<ArgumentException>(() => VerifiedDownload.SaveAsync(new Uri("http://example.com/x"), file, 1, "", new Progress<int>(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task An_old_Ollama_is_updated_with_the_same_OK()
    {
        VerifiedDownload.Pause = TimeSpan.FromMilliseconds(50);
        _web = new FakeOllama();
        StartServer().Version = "0.5.0";
        await _setup.RunAsync();
        Assert.Contains("0.5.0 is too old", Assert.Single(_asked), StringComparison.Ordinal);
        Assert.NotNull(_installed);
        Assert.True(_settings.EnableOllama);
    }

    [Fact]
    public async Task From_a_stopped_Ollama_only_the_model_is_asked_for()
    {
        _program = "ollama";
        await _setup.RunAsync();
        Assert.Contains("Still needed", Assert.Single(_asked), StringComparison.Ordinal);
        foreach (string s in new[] { "what is already on this computer", "Starting Ollama", "Downloading", "Download 25 percent", "Download 75 percent", "Download finished", "is ready", "A red square" }) Hear(s);
        Assert.True(_settings.EnableOllama);
        Assert.False(_setup.IsRunning);
        Assert.Empty(_setup.Progress);
    }

    [Fact]
    public async Task The_first_start_asks_once_even_when_everything_is_there()
    {
        (_program, _onDisk) = ("ollama", [AppSettingsModels.Recommended]);
        await _setup.WelcomeAsync();
        Assert.Single(_asked);
        Assert.True(_settings.EnableOllama);
        Assert.DoesNotContain("/api/pull", _server!.Requests);
        await _setup.WelcomeAsync(); // Already on.
        Assert.Single(_asked);
    }

    [Fact]
    public async Task Where_it_cannot_be_installed_the_download_page_is_offered()
    {
        await _setup.RunAsync();
        Assert.True(_pageOpened);
        Assert.Contains("download page", Assert.Single(_asked), StringComparison.Ordinal);
        Assert.False(_settings.EnableOllama);
    }

    [Theory]
    [InlineData(true), InlineData(false)]
    public async Task A_no_installs_nothing_and_changes_nothing(bool ollamaIsThere)
    {
        _web = new FakeOllama();
        if (ollamaIsThere) StartServer();
        _answer = _ => SetupAnswer.No;
        string before = _settings.OllamaModel;
        await _setup.RunAsync();
        Assert.Single(_asked);
        Assert.Empty(_web.Requests);
        Assert.True(_server == null || !_server.Requests.Contains("/api/pull"));
        Assert.Equal((false, before), (_settings.EnableOllama, _settings.OllamaModel));
    }

    [Fact]
    public async Task A_model_that_is_already_there_is_used_without_a_download()
    {
        FakeOllama server = StartServer(AppSettingsModels.Alternative);
        await _setup.RunAsync();
        Assert.Empty(_asked);
        Assert.DoesNotContain("/api/pull", server.Requests);
        Assert.Equal(AppSettingsModels.Alternative, _settings.OllamaModel);
    }

    [Fact]
    public async Task A_full_drive_stops_before_the_download()
    {
        FakeOllama server = StartServer();
        _free = 2;
        await _setup.RunAsync();
        Hear("not enough free disk space");
        Assert.Empty(_asked);
        Assert.DoesNotContain("/api/pull", server.Requests);
    }

    [Fact]
    public async Task An_old_Ollama_or_a_blind_model_stops_with_a_reason()
    {
        FakeOllama server = StartServer(AppSettingsModels.Recommended);
        server.Version = "0.5.0";
        await _setup.RunAsync();
        Hear("too old");
        server.Version = "0.40.0";
        server.Capabilities = "\"completion\"";
        await _setup.RunAsync();
        Hear("cannot see images");
        Assert.False(_settings.EnableOllama);
    }

    [Fact]
    public async Task A_running_download_can_be_stopped()
    {
        FakeOllama server = StartServer();
        server.HoldDownload = true;
        Task first = _setup.RunAsync();
        Hear("Download 75 percent");
        Assert.Equal("Downloading vision model: 80%", _setup.Progress);
        await _setup.RunAsync();
        await first.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await server.DownloadDropped.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Hear("setup stopped");
        Assert.False(_settings.EnableOllama);
        Assert.False(_setup.IsRunning);
    }

    /// <summary>
    /// Only by hand, and only with the owner's consent: set CURSORSIGHT_REAL_OLLAMA to an installed model. Every question
    /// is answered with no, so nothing is started or downloaded, and the picture is drawn, not taken from the screen.
    /// </summary>
    [Fact]
    public async Task Real_Ollama_describes_a_drawn_picture()
    {
        string model = Environment.GetEnvironmentVariable("CURSORSIGHT_REAL_OLLAMA") ?? string.Empty;
        Assert.SkipWhen(model.Length == 0, "Needs CURSORSIGHT_REAL_OLLAMA");
        var settings = new AppSettings { OllamaModel = model };
        var speech = new FakeSpeech();
        using var engine = new CursorSightEngine(new PlatformServices
        {
            Name = "Test",
            Capabilities = new CapabilityReport(new Dictionary<Capability, CapabilityStatus> { [Capability.PointerTracking] = CapabilityStatus.Available, [Capability.ScreenCapture] = CapabilityStatus.Available }),
            Pointer = new FakePointer(Screen) { Position = new PixelPoint(500, 500) }, Capture = new DrawnCapture(), Speech = speech
        }, settings, _ => { }, new FakeOcr());
        _answer = _ => SetupAnswer.No;
        using var setup = new VisionSetup(engine, this);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        ITestOutputHelper? output = TestContext.Current.TestOutputHelper;
        Task run = setup.RunAsync();
        bool ready = false;
        string description = string.Empty;
        while (speech.TryNext(ready ? TimeSpan.FromSeconds(description.Length > 0 ? 3 : 60) : TimeSpan.FromSeconds(100), out string? said))
        {
            output?.WriteLine($"{clock.Elapsed.TotalSeconds:0.0} s: {said}");
            if (ready) description += said + " ";
            ready |= said!.Contains("Vision AI is ready", StringComparison.Ordinal);
            if (!ready && said.Contains("stopped", StringComparison.Ordinal)) break;
        }
        await run;
        Assert.Empty(_asked);
        Assert.Contains("blue", description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Describing_without_vision_AI_offers_the_setup()
    {
        var offered = new TaskCompletionSource<UiRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        _engine.UiRequested += r => offered.TrySetResult(r);
        _engine.DescribeHere();
        Assert.Equal(UiRequest.OfferVision, await offered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.NotEmpty(_engine.VisionReason);
    }
}
