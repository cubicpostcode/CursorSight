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

using System.Runtime.InteropServices;
using CursorSight.Core.Platform;

namespace CursorSight.Platform.Linux.Audio;

/// <summary>
/// Plays the generated sounds through the PulseAudio client library, which both PulseAudio and PipeWire systems provide.
/// A new sound replaces one that is waiting, so ticks never pile up.
/// </summary>
internal sealed unsafe partial class PulseAudioPlayer : IAudioPlayer
{
    private const int WavHeaderBytes = 44;
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private nint _stream;
    private byte[]? _next;
    private volatile bool _stop;

    private PulseAudioPlayer(nint stream)
    {
        _stream = stream;
        _thread = new Thread(Run) { IsBackground = true, Name = "Sounds" };
        _thread.Start();
    }

    public static PulseAudioPlayer? TryOpen()
    {
        try
        {
            nint s = Open();
            return s == 0 ? null : new PulseAudioPlayer(s);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private static nint Open()
    {
        var format = new SampleSpec { Format = 3, Rate = 44100, Channels = 2 };
        // About 40 ms of buffer: short sounds must start at once.
        var buffer = new BufferAttributes { MaxLength = uint.MaxValue, TargetLength = 44100 * 4 / 25, PreBuffer = 0, MinRequest = uint.MaxValue, FragmentSize = uint.MaxValue };
        return pa_simple_new(null, "CursorSight", 1, null, "Position sounds", &format, 0, &buffer, out _);
    }

    public void Play(byte[] wav)
    {
        if (_stop || wav.Length <= WavHeaderBytes) return;
        Interlocked.Exchange(ref _next, wav);
        _wake.Set();
    }

    private void Run()
    {
        while (_wake.WaitOne() && !_stop)
        {
            if (Interlocked.Exchange(ref _next, null) is not { } wav) continue;
            // The sound server may have been restarted since the last sound.
            if (_stream == 0) _stream = Open();
            if (_stream == 0) continue;
            _ = pa_simple_flush(_stream, out _);
            fixed (byte* p = wav)
            {
                if (pa_simple_write(_stream, p + WavHeaderBytes, (nuint)(wav.Length - WavHeaderBytes), out _) >= 0) continue;
            }
            pa_simple_free(_stream);
            _stream = 0;
        }
        if (_stream != 0) pa_simple_free(_stream);
    }

    public void Dispose()
    {
        if (_stop) return;
        _stop = true;
        _wake.Set();
        _thread.Join(500);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SampleSpec { public int Format; public uint Rate; public byte Channels; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BufferAttributes { public uint MaxLength, TargetLength, PreBuffer, MinRequest, FragmentSize; }

    private const string Pulse = "libpulse-simple.so.0";
    [LibraryImport(Pulse, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint pa_simple_new(string? server, string name, int direction, string? device, string streamName, SampleSpec* spec, nint channelMap, BufferAttributes* attributes, out int error);
    [LibraryImport(Pulse)] private static partial int pa_simple_write(nint s, byte* data, nuint bytes, out int error);
    [LibraryImport(Pulse)] private static partial int pa_simple_flush(nint s, out int error);
    [LibraryImport(Pulse)] private static partial void pa_simple_free(nint s);
}
