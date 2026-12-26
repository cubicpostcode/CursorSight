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

using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace CursorSight.Platform.Linux.Wayland;

/// <summary>The few PipeWire calls and structures that a screen stream needs.</summary>
internal static unsafe partial class PipeWire
{
    private const string Library = "libpipewire-0.3.so.0";

    public const uint AnyId = uint.MaxValue;
    public const uint Autoconnect = 1, MapBuffers = 4;
    public const uint ParamEnumFormat = 3, ParamFormat = 4, ParamBuffers = 5, ParamMeta = 6;
    public const uint MetaCursor = 5;
    public const int ChunkCorrupted = 1;
    public const uint FormatRgbx = 7, FormatBgrx = 8, FormatRgba = 11, FormatBgra = 12;

    [LibraryImport(Library)] public static partial void pw_init(nint argc, nint argv);
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)] public static partial nint pw_thread_loop_new(string name, nint props);
    [LibraryImport(Library)] public static partial void pw_thread_loop_destroy(nint loop);
    [LibraryImport(Library)] public static partial nint pw_thread_loop_get_loop(nint loop);
    [LibraryImport(Library)] public static partial int pw_thread_loop_start(nint loop);
    [LibraryImport(Library)] public static partial void pw_thread_loop_stop(nint loop);
    [LibraryImport(Library)] public static partial void pw_thread_loop_lock(nint loop);
    [LibraryImport(Library)] public static partial void pw_thread_loop_unlock(nint loop);
    [LibraryImport(Library)] public static partial nint pw_context_new(nint loop, nint props, nuint userData);
    [LibraryImport(Library)] public static partial void pw_context_destroy(nint context);
    [LibraryImport(Library)] public static partial nint pw_context_connect_fd(nint context, int fd, nint props, nuint userData);
    [LibraryImport(Library)] public static partial int pw_core_disconnect(nint core);
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)] public static partial nint pw_properties_new_string(string text);
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)] public static partial nint pw_stream_new(nint core, string name, nint props);
    [LibraryImport(Library)] public static partial void pw_stream_destroy(nint stream);
    [LibraryImport(Library)] public static partial void pw_stream_add_listener(nint stream, Hook* hook, StreamEvents* events, nint data);
    [LibraryImport(Library)] public static partial int pw_stream_connect(nint stream, uint direction, uint target, uint flags, byte** parameters, uint count);
    [LibraryImport(Library)] public static partial int pw_stream_update_params(nint stream, byte** parameters, uint count);
    [LibraryImport(Library)] public static partial Buffer* pw_stream_dequeue_buffer(nint stream);
    [LibraryImport(Library)] public static partial int pw_stream_queue_buffer(nint stream, Buffer* buffer);

    [StructLayout(LayoutKind.Sequential)]
    public struct Hook { private nint _next, _previous, _functions, _data, _removed, _private; }

    [StructLayout(LayoutKind.Sequential)]
    public struct StreamEvents
    {
        public uint Version;
        public nint Destroy, StateChanged, ControlInfo, IoChanged;
        public delegate* unmanaged<nint, uint, byte*, void> ParamChanged;
        public nint AddBuffer;
        public delegate* unmanaged<nint, Buffer*, void> RemoveBuffer;
        public delegate* unmanaged<nint, void> Process;
        public nint Drained, Command, TriggerDone;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Buffer { public SpaBuffer* Spa; public nint UserData; public ulong Size, Requested, Time; }

    [StructLayout(LayoutKind.Sequential)]
    public struct SpaBuffer { public uint MetaCount, DataCount; public Meta* Metas; public Data* Datas; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Meta { public uint Type, Size; public void* Data; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Data { public uint Type, Flags; public long Fd; public uint MapOffset, MaxSize; public byte* Bytes; public Chunk* Chunk; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Chunk { public uint Offset, Size; public int Stride, Flags; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Cursor { public uint Id, Flags; public int X, Y, HotspotX, HotspotY; public uint BitmapOffset; }
}

/// <summary>Writes SPA PODs, PipeWire's format for parameters. Its C library offers this only as macros.</summary>
internal sealed class Pod
{
    private const uint TypeId = 3, TypeInt = 4, TypeRectangle = 10, TypeFraction = 11, TypeObject = 15, TypeChoice = 19;
    private const uint ChoiceNone = 0, ChoiceRange = 1, ChoiceEnum = 3, ChoiceFlags = 4;
    private readonly List<byte> _bytes = [];

    private Pod(uint type, uint id) => Add(0, TypeObject, type, id);

    private Pod Add(params ReadOnlySpan<uint> values)
    {
        Span<byte> four = stackalloc byte[4];
        foreach (uint v in values)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(four, v);
            _bytes.AddRange(four);
        }
        return this;
    }

    private Pod Property(uint key, uint type, uint size, uint choice, params ReadOnlySpan<uint> values)
    {
        Add(key, 0);
        if (choice == ChoiceNone) Add(size, type);
        else Add(16 + (uint)values.Length * 4, TypeChoice, choice, 0, size, type);
        Add(values);
        while (_bytes.Count % 8 != 0) _bytes.Add(0);
        return this;
    }

    private byte[] Done()
    {
        byte[] all = [.. _bytes];
        BinaryPrimitives.WriteUInt32LittleEndian(all, (uint)all.Length - 8);
        return all;
    }

    /// <summary>Uncompressed video, up to 30 images a second. The first value of each choice is the preferred one.</summary>
    public static byte[] VideoFormat() => new Pod(0x40003, PipeWire.ParamEnumFormat)
        .Property(1, TypeId, 4, ChoiceNone, 2).Property(2, TypeId, 4, ChoiceNone, 1)
        .Property(0x20001, TypeId, 4, ChoiceEnum, PipeWire.FormatBgrx, PipeWire.FormatBgrx, PipeWire.FormatBgra, PipeWire.FormatRgbx, PipeWire.FormatRgba)
        .Property(0x20003, TypeRectangle, 8, ChoiceRange, 1920, 1080, 1, 1, 16384, 16384)
        .Property(0x20004, TypeFraction, 8, ChoiceRange, 30, 1, 0, 1, 60, 1)
        .Property(0x20005, TypeFraction, 8, ChoiceRange, 30, 1, 1, 1, 30, 1).Done();

    /// <summary>Plain memory (not graphics card memory), and enough buffers to keep one while others arrive.</summary>
    public static byte[] Buffers() => new Pod(0x40004, PipeWire.ParamBuffers)
        .Property(1, TypeInt, 4, ChoiceRange, 6, 3, 16).Property(6, TypeInt, 4, ChoiceFlags, (1 << 1) | (1 << 2)).Done();

    public static byte[] CursorMeta()
    {
        static uint Size(uint side) => 28 + 20 + side * side * 4;
        return new Pod(0x40005, PipeWire.ParamMeta).Property(1, TypeId, 4, ChoiceNone, PipeWire.MetaCursor)
            .Property(2, TypeInt, 4, ChoiceRange, Size(64), Size(1), Size(1024)).Done();
    }

    /// <summary>The colour format and size that both sides agreed on.</summary>
    public static unsafe (uint Format, int Width, int Height) ReadVideoFormat(byte* pod)
    {
        uint format = 0;
        int width = 0, height = 0;
        uint* words = (uint*)pod;
        byte* end = pod + 8 + words[0];
        if (words[1] != TypeObject) return default;
        for (byte* p = pod + 16; p + 16 <= end;)
        {
            uint key = ((uint*)p)[0], size = ((uint*)p)[2], type = ((uint*)p)[3];
            uint* value = (uint*)(p + 16);
            if (type == TypeChoice) value += 4; // Skips the kind of choice and the type of its values.
            if (p + 16 + size > end) break;
            if (key == 0x20001) format = value[0];
            else if (key == 0x20003) (width, height) = ((int)value[0], (int)value[1]);
            p += 16 + ((size + 7) & ~7u);
        }
        return (format, width, height);
    }
}
