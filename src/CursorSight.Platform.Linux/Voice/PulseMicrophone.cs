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

namespace CursorSight.Platform.Linux.Voice;

/// <summary>Sound at 16 kHz, 16 bit, one channel.</summary>
internal interface IMicrophone : IDisposable
{
    /// <summary>Waits until the buffer is full. False if the microphone is gone.</summary>
    bool Read(byte[] buffer);
}

/// <summary>The default microphone of PulseAudio or PipeWire.</summary>
internal sealed unsafe partial class PulseMicrophone : IMicrophone
{
    private nint _stream;

    private PulseMicrophone(nint stream) => _stream = stream;

    /// <summary>Null if a microphone can be used, otherwise the reason why not.</summary>
    public static string? Problem()
    {
        try
        {
            string? source = DefaultSource();
            if (source == null) return "No PulseAudio or PipeWire sound server was found.";
            // Without a microphone, the server offers what the loudspeakers play. CursorSight would then listen to itself.
            return source.Length == 0 || source.EndsWith(".monitor", StringComparison.Ordinal) ? "No microphone was found." : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return "The PulseAudio library is not installed.";
        }
    }

    public static PulseMicrophone? TryOpen()
    {
        if (Problem() != null) return null;
        var format = new SampleSpec { Format = 3, Rate = 16000, Channels = 1 };
        var buffer = new BufferAttributes { MaxLength = uint.MaxValue, TargetLength = uint.MaxValue, PreBuffer = uint.MaxValue, MinRequest = uint.MaxValue, FragmentSize = 3200 };
        nint s = pa_simple_new(null, "CursorSight", 2, null, "Voice commands", &format, 0, &buffer, out _);
        return s == 0 ? null : new PulseMicrophone(s);
    }

    public bool Read(byte[] buffer)
    {
        fixed (byte* p = buffer) return _stream != 0 && pa_simple_read(_stream, p, (nuint)buffer.Length, out _) >= 0;
    }

    public void Dispose()
    {
        if (_stream != 0) pa_simple_free(_stream);
        _stream = 0;
    }

    // ------------------------------------------------------------------ the default source

    private sealed class Answer { public string? Source; public bool Done; }

    /// <summary>Asks the sound server for its default source. Null if there is no server, or no answer within two seconds.</summary>
    private static string? DefaultSource()
    {
        nint loop = pa_mainloop_new();
        nint context = pa_context_new(pa_mainloop_get_api(loop), "CursorSight");
        var answer = new Answer();
        GCHandle handle = GCHandle.Alloc(answer);
        try
        {
            if (pa_context_connect(context, null, 1, 0) < 0) return null;   // 1: do not start a server.
            bool asked = false;
            for (long end = Environment.TickCount64 + 2000; !answer.Done && Environment.TickCount64 < end;)
            {
                if (pa_mainloop_iterate(loop, 0, out _) < 0) return null;
                int state = pa_context_get_state(context);
                if (state >= 5) return null;                                // Failed or ended.
                if (state == 4 && !asked)
                {
                    asked = true;
                    nint operation = pa_context_get_server_info(context, &OnServerInfo, GCHandle.ToIntPtr(handle));
                    if (operation != 0) pa_operation_unref(operation);
                }
                Thread.Sleep(2);
            }
            return answer.Source;
        }
        finally
        {
            pa_context_disconnect(context);
            pa_context_unref(context);
            pa_mainloop_free(loop);
            handle.Free();
        }
    }

    [UnmanagedCallersOnly]
    private static void OnServerInfo(nint context, ServerInfo* info, nint data)
    {
        if (GCHandle.FromIntPtr(data).Target is not Answer answer) return;
        if (info != null) answer.Source = Marshal.PtrToStringUTF8(info->DefaultSource) ?? string.Empty;
        answer.Done = true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SampleSpec { public int Format; public uint Rate; public byte Channels; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BufferAttributes { public uint MaxLength, TargetLength, PreBuffer, MinRequest, FragmentSize; }

    /// <summary>The beginning of pa_server_info. More follows, which is not used.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ServerInfo { public nint User, Host, Version, Name; public SampleSpec Format; public nint DefaultSink, DefaultSource; }

    private const string Simple = "libpulse-simple.so.0", Pulse = "libpulse.so.0";
    [LibraryImport(Simple, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint pa_simple_new(string? server, string name, int direction, string? device, string streamName, SampleSpec* spec, nint channelMap, BufferAttributes* attributes, out int error);
    [LibraryImport(Simple)] private static partial int pa_simple_read(nint s, byte* data, nuint bytes, out int error);
    [LibraryImport(Simple)] private static partial void pa_simple_free(nint s);
    [LibraryImport(Pulse)] private static partial nint pa_mainloop_new();
    [LibraryImport(Pulse)] private static partial nint pa_mainloop_get_api(nint loop);
    [LibraryImport(Pulse)] private static partial int pa_mainloop_iterate(nint loop, int block, out int result);
    [LibraryImport(Pulse)] private static partial void pa_mainloop_free(nint loop);
    [LibraryImport(Pulse, StringMarshalling = StringMarshalling.Utf8)] private static partial nint pa_context_new(nint api, string name);
    [LibraryImport(Pulse, StringMarshalling = StringMarshalling.Utf8)] private static partial int pa_context_connect(nint context, string? server, int flags, nint spawn);
    [LibraryImport(Pulse)] private static partial int pa_context_get_state(nint context);
    [LibraryImport(Pulse)] private static partial nint pa_context_get_server_info(nint context, delegate* unmanaged<nint, ServerInfo*, nint, void> callback, nint data);
    [LibraryImport(Pulse)] private static partial void pa_context_disconnect(nint context);
    [LibraryImport(Pulse)] private static partial void pa_context_unref(nint context);
    [LibraryImport(Pulse)] private static partial void pa_operation_unref(nint operation);
}
