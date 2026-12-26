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
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using CursorSight.Core.Diagnostics;
using CursorSight.Core.Platform;
using CursorSight.Core.Settings;
using CursorSight.Core.Speech;

namespace CursorSight.Platform.Linux.Speech;

/// <summary>
/// Speech through Speech Dispatcher, the service Orca uses, over its local socket (the SSIP protocol). The user's own
/// voices and synthesizers are used, offline.
/// </summary>
internal sealed class SpeechDispatcherOutput : ISpeechOutput
{
    private readonly Socket _socket;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private readonly Channel<Func<Task>> _work = Channel.CreateUnbounded<Func<Task>>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Channel<(int Code, List<string> Lines)> _replies = Channel.CreateUnbounded<(int, List<string>)>();
    private readonly Task _worker;
    private IReadOnlyList<string> _voices = [];
    private string _voice = string.Empty;
    private int _generation;
    private volatile bool _enabled = true, _speaking, _broken;
    private int _disposed;

    private SpeechDispatcherOutput(Socket socket)
    {
        _socket = socket;
        var stream = new NetworkStream(socket, ownsSocket: true);
        var utf8 = new UTF8Encoding(false);
        _reader = new StreamReader(stream, utf8);
        _writer = new StreamWriter(stream, utf8) { NewLine = "\r\n", AutoFlush = false };
        _ = Task.Run(ReadAsync);
        _worker = Task.Run(WorkAsync);
    }

    public static string DefaultSocketPath()
    {
        if (Environment.GetEnvironmentVariable("SPEECHD_ADDRESS") is { } a && a.StartsWith("unix_socket:", StringComparison.Ordinal)) return a[12..];
        string runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } r
            ? r : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
        return Path.Combine(runtime, "speech-dispatcher", "speechd.sock");
    }

    /// <summary>Connects, starting the service if it is installed but not running. Null if speech is not available.</summary>
    public static async Task<SpeechDispatcherOutput?> TryConnectAsync(string? path = null)
    {
        string socketPath = path ?? DefaultSocketPath();
        SpeechDispatcherOutput? speech = await OpenAsync(socketPath).ConfigureAwait(false);
        if (speech == null && path == null && Spawn())
        {
            for (int i = 0; i < 20 && speech == null; i++)
            {
                await Task.Delay(100).ConfigureAwait(false);
                speech = await OpenAsync(socketPath).ConfigureAwait(false);
            }
        }
        return speech;
    }

    private static async Task<SpeechDispatcherOutput?> OpenAsync(string path)
    {
        if (!File.Exists(path)) return null;
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(path)).ConfigureAwait(false);
        }
        catch (SocketException)
        {
            socket.Dispose();
            return null;
        }
        var speech = new SpeechDispatcherOutput(socket);
        try
        {
            await speech.SendAsync("SET self CLIENT_NAME user:CursorSight:main").WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            await speech.SendAsync("SET self SSML_MODE on").ConfigureAwait(false);
            await speech.SendAsync("SET self NOTIFICATION ALL on").ConfigureAwait(false);
            (int code, List<string> lines) = await speech.SendAsync("LIST SYNTHESIS_VOICES").WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            if (code < 300) speech._voices = lines.Select(l => l.Split('\t')[0]).Where(v => v.Length > 0).Distinct().ToList();
            return speech;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or ChannelClosedException)
        {
            speech.Dispose();
            return null;
        }
    }

    private static bool Spawn()
    {
        try
        {
            using Process? p = Process.Start(new ProcessStartInfo("speech-dispatcher", "--spawn") { RedirectStandardError = true, RedirectStandardOutput = true });
            return p != null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    public bool IsAvailable => !_broken;
    public bool IsSpeaking => _speaking;
    public IReadOnlyList<string> GetVoiceNames() => _voices;

    // ------------------------------------------------------------------ protocol

    /// <summary>Replies are "NNN-data" lines ended by "NNN text"; 7xx lines are events that may arrive between them.</summary>
    private async Task ReadAsync()
    {
        try
        {
            var lines = new List<string>();
            while (await _reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (line.Length < 4 || !int.TryParse(line.AsSpan(0, 3), out int code)) continue;
                bool last = line[3] != '-';
                if (code is >= 700 and < 800)
                {
                    if (last) _speaking = code is 701 or 700 or 705;
                }
                else if (last)
                {
                    _replies.Writer.TryWrite((code, lines));
                    lines = [];
                }
                else
                {
                    lines.Add(line[4..]);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The service stopped or CursorSight is closing.
        }
        _broken = true;
        _speaking = false;
        _replies.Writer.TryComplete();
    }

    private async Task<(int Code, List<string> Lines)> SendAsync(string command)
    {
        await _writer.WriteLineAsync(command).ConfigureAwait(false);
        await _writer.FlushAsync().ConfigureAwait(false);
        return await _replies.Reader.ReadAsync().ConfigureAwait(false);
    }

    private async Task WorkAsync()
    {
        await foreach (Func<Task> job in _work.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                await job().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ChannelClosedException or ObjectDisposedException)
            {
                if (!_broken) ErrorLog.Write(ex);
                _broken = true;
            }
        }
    }

    /// <summary>Message text is one line, so nothing in it can end the message early or act as a command.</summary>
    internal static string ToMessageLine(string ssml)
    {
        string line = string.Join(' ', ssml.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        return line.StartsWith('.') ? "." + line : line;
    }

    private async Task SpeakNowAsync(string ssml)
    {
        (int code, _) = await SendAsync("SPEAK").ConfigureAwait(false);
        if (code != 230) return;
        await _writer.WriteLineAsync(ToMessageLine(ssml)).ConfigureAwait(false);
        await SendAsync(".").ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ ISpeechOutput

    public void Apply(AppSettings settings)
    {
        _enabled = settings.EnableSpeech;
        int rate = Math.Clamp(settings.SpeechRate, -5, 5) * 12, volume = Math.Clamp(settings.SpeechVolume, 0, 100) * 2 - 100;
        string voice = settings.VoiceName;
        _work.Writer.TryWrite(async () =>
        {
            await SendAsync($"SET self RATE {rate}").ConfigureAwait(false);
            await SendAsync($"SET self VOLUME {volume}").ConfigureAwait(false);
            if (voice != _voice && _voices.Contains(voice))
            {
                _voice = voice;
                await SendAsync($"SET self SYNTHESIS_VOICE \"{voice}\"").ConfigureAwait(false);
            }
        });
        if (!_enabled) Stop();
    }

    public void Speak(Utterance utterance)
    {
        if (!_enabled || Phrases.ToPlainText(utterance).Length == 0) return;
        int mine = Interlocked.Increment(ref _generation);
        _work.Writer.TryWrite(async () =>
        {
            // Something newer is already waiting: go straight to that.
            if (mine != Volatile.Read(ref _generation)) return;
            await SendAsync("CANCEL self").ConfigureAwait(false);
            await SpeakNowAsync(Phrases.ToSsml(utterance)).ConfigureAwait(false);
        });
    }

    public void Enqueue(string text)
    {
        if (!_enabled || string.IsNullOrWhiteSpace(text)) return;
        int mine = Volatile.Read(ref _generation);
        _work.Writer.TryWrite(async () =>
        {
            if (mine == Volatile.Read(ref _generation)) await SpeakNowAsync(Phrases.ToSsml(new Utterance(text))).ConfigureAwait(false);
        });
    }

    public void Stop()
    {
        Interlocked.Increment(ref _generation);
        _work.Writer.TryWrite(async () => await SendAsync("CANCEL self").ConfigureAwait(false));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _work.Writer.TryWrite(async () => await SendAsync("QUIT").ConfigureAwait(false));
        _work.Writer.TryComplete();
        _worker.Wait(1000);
        _broken = true;
        _socket.Dispose();
    }
}
