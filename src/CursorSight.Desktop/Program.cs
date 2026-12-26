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

using System.IO.Pipes;
using System.Reflection;
using Avalonia;
using CursorSight.Core.Diagnostics;
using CursorSight.Core.Platform;
using CursorSight.Core.Settings;

namespace CursorSight.Desktop;

internal static class Program
{
    private static string PipeName => "CursorSight.Show." + Environment.UserName;

    public static string Version { get; } =
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "2";

    /// <summary>Set before the window is made.</summary>
    public static SettingsStore Store { get; private set; } = new(SettingsStore.DefaultFolder());

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--version")) { Console.WriteLine($"CursorSight {Version}"); return 0; }
        if (args.Contains("--help"))
        {
            Console.WriteLine("""
                CursorSight tells you what is under the mouse pointer and where the pointer is.

                Usage: CursorSight [option]
                  --settings <folder>   Keep settings and the error log in this folder.
                  --status    Print which features work on this computer, and why others do not.
                  --version   Print the version.
                  --help      Print this help.
                """);
            return 0;
        }
        if (args.Contains("--status")) return PrintStatus();

        int at = Array.IndexOf(args, "--settings");
        if (at >= 0 && at + 1 >= args.Length) { Console.Error.WriteLine("--settings needs a folder."); return 2; }
        var store = new SettingsStore(at >= 0 ? Path.GetFullPath(args[at + 1]) : SettingsStore.DefaultFolder());
        Store = store;
        ErrorLog.FilePath = Path.Combine(store.Folder, "error.log");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception ex) ErrorLog.Write(ex); };
        TaskScheduler.UnobservedTaskException += (_, e) => { ErrorLog.Write(e.Exception); e.SetObserved(); };

        using FileStream? only = TryBecomeOnlyInstance(store.Folder);
        if (only == null)
        {
            ShowOtherInstance();
            return 0;
        }

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect();

    private static int PrintStatus()
    {
        using PlatformServices platform = PlatformFactory.Create(ask: false);
        Console.WriteLine($"CursorSight {Version} on {platform.Name}");
        foreach ((Capability c, CapabilityStatus s) in platform.Capabilities.All)
        {
            Console.WriteLine($"{CapabilityReport.Name(c)}: {s.Level.ToString().ToLowerInvariant()}{(s.Detail.Length > 0 ? ". " + s.Detail : string.Empty)}");
        }
        return 0;
    }

    // ------------------------------------------------------------------ one instance per user

    /// <summary>Holds a lock file for as long as CursorSight runs; the system releases it even after a crash.</summary>
    private static FileStream? TryBecomeOnlyInstance(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            return new FileStream(Path.Combine(folder, "running.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static void ShowOtherInstance()
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(2000);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            // The other instance is still starting or closing.
        }
    }

    /// <summary>Calls <paramref name="show"/> whenever CursorSight is started again. A connection is the whole message.</summary>
    public static async Task ListenForOtherInstancesAsync(Action show, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(ct);
                show();
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ErrorLog.Write(ex);
                return;
            }
        }
    }
}
