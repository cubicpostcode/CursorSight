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

public sealed class VisionSetupTests : IDisposable, IVisionSetupHost
{
    private static readonly MonitorInfo Screen = new(new PixelRect(0, 0, 1000, 1000), true);
    private readonly FakeSpeech _speech = new();
    private readonly AppSettings _settings = new();
    private readonly CursorSightEngine _engine;
    private readonly VisionSetup _setup;
    private readonly List<string> _asked = [];
    private FakeOllama? _server;
    private Func<string, bool> _answer = _ => true;
    private string? _program;
    private bool _pageOpened;
    private double _free = 100;

    public VisionSetupTests()
    {
        _engine = new CursorSightEngine(new PlatformServices
        {
            Name = "Test",
            Capabilities = new CapabilityReport(new Dictionary<Capability, CapabilityStatus> { [Capability.PointerTracking] = CapabilityStatus.Available }),
            Pointer = new FakePointer(Screen), Capture = new FakeCapture(SKColors.Red), Speech = _speech
        }, _settings, _ => { }, new FakeOcr());
        _setup = new VisionSetup(_engine, this) { StartInterval = TimeSpan.FromMilliseconds(20), FreeSpaceGb = () => _free };
        _settings.OllamaEndpoint = "http://127.0.0.1:9";
    }

    public void Dispose() { _setup.Dispose(); _engine.Dispose(); _server?.Dispose(); }

    Task<bool> IVisionSetupHost.AskAsync(string title, string question, string yes) { lock (_asked) _asked.Add(title); return Task.FromResult(_answer(title)); }
    string? IVisionSetupHost.FindOllama() => _program;
    bool IVisionSetupHost.StartOllama(string program) { StartServer(); return true; }
    void IVisionSetupHost.OpenDownloadPage() => _pageOpened = true;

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
    public async Task From_a_stopped_Ollama_to_the_first_description()
    {
        _program = "ollama";
        await _setup.RunAsync();
        Assert.Equal(["Start Ollama", "Download Vision Model"], _asked);
        foreach (string s in new[] { "Checking for Ollama", "Starting Ollama", "Downloading", "Download 25 percent", "Download 75 percent", "Download finished", "is ready", "A red square" }) Hear(s);
        Assert.True(_settings.EnableOllama);
        Assert.Contains(_settings.OllamaModel, _server!.Models);
        Assert.False(_setup.IsRunning);
        Assert.Empty(_setup.Progress);
    }

    [Fact]
    public async Task Without_Ollama_only_the_download_page_is_offered()
    {
        await _setup.RunAsync();
        Assert.True(_pageOpened);
        Assert.Equal(["Get Ollama"], _asked);
        Assert.False(_settings.EnableOllama);
    }

    [Theory]
    [InlineData("Start Ollama"), InlineData("Download Vision Model")]
    public async Task A_no_starts_nothing_and_changes_nothing(string no)
    {
        _program = "ollama";
        _answer = title => title != no;
        string before = _settings.OllamaModel;
        await _setup.RunAsync();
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
            Capabilities = new CapabilityReport(new Dictionary<Capability, CapabilityStatus> { [Capability.PointerTracking] = CapabilityStatus.Available }),
            Pointer = new FakePointer(Screen) { Position = new PixelPoint(500, 500) }, Capture = new DrawnCapture(), Speech = speech
        }, settings, _ => { }, new FakeOcr());
        _answer = _ => false;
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
