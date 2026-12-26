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
using System.Formats.Tar;
using System.IO.Compression;
using CursorSight.Core.Engine;
using CursorSight.Core.Geometry;
using CursorSight.Core.Platform;
using CursorSight.Core.Settings;
using CursorSight.Core.Vision;
using CursorSight.Platform.Linux;

namespace CursorSight.Tests;

public sealed class OllamaInstallTests : IVisionSetupHost
{
    private int _questions;
    private readonly ITestOutputHelper _output = TestContext.Current.TestOutputHelper!;

    Task<SetupAnswer> IVisionSetupHost.AskAsync(string title, string question, string yes, bool canChooseFolder)
    {
        _output.WriteLine(question);
        _questions++;
        return Task.FromResult(SetupAnswer.Yes);
    }
    Task<string?> IVisionSetupHost.PickFolderAsync(string title) => Task.FromResult<string?>(null);
    void IVisionSetupHost.OpenDownloadPage() => Assert.Fail("Should install by itself.");

    [Fact]
    public async Task The_Linux_archive_goes_into_the_home_folder_and_replaces_an_older_one()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only");
        CancellationToken ct = TestContext.Current.CancellationToken;
        string home = Path.Combine(Path.GetTempPath(), "cursorsight-home-" + Guid.NewGuid().ToString("N")), package = Path.Combine(home, "package.tar.zst");
        Directory.CreateDirectory(Path.Combine(home, ".local", "lib", "ollama"));
        await File.WriteAllTextAsync(Path.Combine(home, ".local", "lib", "ollama", "old"), "old", ct);
        try
        {
            await using (var tar = new TarWriter(new ZstandardStream(File.Create(package), CompressionLevel.Fastest)))
            {
                foreach ((string name, string text, UnixFileMode mode) in new[] { ("bin/ollama", "#!/bin/sh\necho \"$1\" > \"$0.started\"\n", (UnixFileMode)0b111_101_101), ("lib/ollama/new", "new", (UnixFileMode)0b110_100_100),
                             ("lib/ollama/vulkan/free", "free", (UnixFileMode)0b110_100_100), ("lib/ollama/cuda_v13/libcudart.so.13", "nonfree", (UnixFileMode)0b111_101_101), ("lib/ollama/mlx_cuda_v13/libmlx.so", "nonfree", (UnixFileMode)0b111_101_101) })
                {
                    await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, name) { Mode = mode, DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)) }, ct);
                }
                await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.SymbolicLink, "lib/ollama/link") { LinkName = "new" }, ct);
                await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.SymbolicLink, "lib/ollama/cuda_v13/libcudart.so") { LinkName = "libcudart.so.13" }, ct);
            }
            var ollama = new LinuxOllama(home);
            Assert.Null(await ollama.InstallAsync(package, ollama.Recommend(0), ct));
            string library = Path.Combine(home, ".local", "lib", "ollama");
            // Everything is replaced and links stay links, but NVIDIA's nonfree folders are left out.
            Assert.Equal(["link", "new", "vulkan", "vulkan/free"], Directory.GetFileSystemEntries(library, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(library, f)).Order(StringComparer.Ordinal));
            Assert.Equal("new", new FileInfo(Path.Combine(library, "link")).LinkTarget);
            Assert.False(Directory.Exists(Path.Combine(home, ".local", ".ollama-new")));
            string program = Path.Combine(home, ".local", "bin", "ollama");
            Assert.True(ollama.Start(program));
            for (int i = 0; i < 50 && !File.Exists(program + ".started"); i++) await Task.Delay(50, ct);
            Assert.True(File.Exists(program + ".started"));

            await File.WriteAllTextAsync(package, "not an archive", ct);
            Assert.NotNull(await ollama.InstallAsync(package, ollama.Recommend(0), ct));
            Assert.True(File.Exists(program)); // The working one is still there.
        }
        finally { Directory.Delete(home, true); }
    }

#if WINDOWS
    [Fact]
    public void The_Windows_installer_gets_a_folder_only_when_it_is_not_the_usual_one()
    {
        var ollama = new CursorSight.Platform.Windows.WindowsOllama();
        Assert.DoesNotContain("/DIR", CursorSight.Platform.Windows.WindowsOllama.Arguments(ollama.Recommend(0)), StringComparison.Ordinal);
        Assert.EndsWith(@"/DIR=""D:\AI tools\Ollama""", CursorSight.Platform.Windows.WindowsOllama.Arguments(ollama.In(@"D:\AI tools")), StringComparison.Ordinal);
        Assert.DoesNotContain("/DIR", CursorSight.Platform.Windows.WindowsOllama.Arguments(new OllamaPlace("", "", "")), StringComparison.Ordinal);
    }
#endif

    /// <summary>
    /// Really installs Ollama and the model, so it only runs on throwaway computers: never set CURSORSIGHT_REAL_INSTALL on
    /// one that somebody uses. On GitHub, a commit message with [real install] runs it.
    /// </summary>
    [Fact]
    public async Task Real_installation_with_one_OK()
    {
        Assert.SkipWhen(Environment.GetEnvironmentVariable("CURSORSIGHT_REAL_INSTALL") != "yes" || Environment.GetEnvironmentVariable("CI") != "true", "Needs a throwaway computer");
        IOllamaProgram ollama =
#if WINDOWS
            new CursorSight.Platform.Windows.WindowsOllama();
#else
            new LinuxOllama(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
#endif
        Assert.Null(ollama.Find());
        var speech = new FakeSpeech();
        var settings = new AppSettings();
        using var engine = new CursorSightEngine(new PlatformServices
        {
            Name = "Test",
            Capabilities = new CapabilityReport(new Dictionary<Capability, CapabilityStatus> { [Capability.PointerTracking] = CapabilityStatus.Available, [Capability.ScreenCapture] = CapabilityStatus.Available }),
            Pointer = new FakePointer(new MonitorInfo(new PixelRect(0, 0, 1000, 1000), true)) { Position = new PixelPoint(500, 500) }, Capture = new DrawnCapture(), Speech = speech, Ollama = ollama
        }, settings, _ => { }, new FakeOcr());
        using var setup = new VisionSetup(engine, this);
        var clock = Stopwatch.StartNew();
        Task run = setup.WelcomeAsync();
        while (!run.IsCompleted)
        {
            if (speech.TryNext(TimeSpan.FromSeconds(1), out string? said)) _output.WriteLine($"{clock.Elapsed.TotalSeconds:0} s: {said}");
        }
        await run;
        // These computers have no graphics card. A description, or the reason why there is none, must come all the same.
        string last = string.Empty;
        while (speech.TryNext(TimeSpan.FromSeconds(last.Length == 0 || last.StartsWith("Vision AI is ready", StringComparison.Ordinal) ? 330 : 8), out string? said)) _output.WriteLine($"{clock.Elapsed.TotalSeconds:0} s: {last = said!}");
        Assert.False(last.StartsWith("Vision AI is ready", StringComparison.Ordinal), "Silence after that.");
        Assert.Equal(1, _questions);
        Assert.NotNull(ollama.Find());
#if !WINDOWS
        string[] files = Directory.GetFiles(Path.Combine(ollama.Recommend(0).Program, "lib", "ollama"), "*", SearchOption.AllDirectories);
        _output.WriteLine($"{files.Sum(f => new FileInfo(f).Length) / 1e9:0.00} GB: {string.Join(' ', files.Select(f => string.Join('/', f.Split('/')[^2..])))}");
        // CUDA, and the names of NVIDIA's libraries: libcudart, libcublas, libnvrtc, libnvJitLink...
        Assert.DoesNotContain(files, f => f.Contains("cuda", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(f).StartsWith("libcu", StringComparison.Ordinal) || Path.GetFileName(f).StartsWith("libnv", StringComparison.Ordinal));
#endif
        Assert.True(settings.EnableOllama);
    }
}
