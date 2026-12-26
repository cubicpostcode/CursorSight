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

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SkiaSharp;
using static CursorSight.Platform.Linux.Wayland.PipeWire;
using Buffer = CursorSight.Platform.Linux.Wayland.PipeWire.Buffer;

namespace CursorSight.Platform.Linux.Wayland;

/// <summary>
/// Receives the shared screens from PipeWire. The newest image of each stays where the desktop put it, in memory, and is
/// copied only when CursorSight looks at it.
/// </summary>
internal sealed unsafe class ScreenStreams : IDisposable
{
    private sealed class Stream
    {
        public nint Handle, Self;
        public Hook* Hook;
        public Buffer* Newest;
        public uint Format;
        public int Index, Width, Height;
        public required ScreenStreams Owner;
    }

    private static readonly StreamEvents* Events = MakeEvents();
    private readonly List<Stream> _streams = [];
    private readonly Lock _positionLock = new();
    private (int Screen, int X, int Y)? _position;
    private nint _loop, _context, _core;

    private ScreenStreams() { }

    private static StreamEvents* MakeEvents()
    {
        var events = (StreamEvents*)NativeMemory.AllocZeroed((nuint)sizeof(StreamEvents));
        events->Version = 2;
        events->ParamChanged = &OnParam;
        events->RemoveBuffer = &OnRemoveBuffer;
        events->Process = &OnProcess;
        return events;
    }

    /// <summary>Connects to all nodes, or returns null if PipeWire's library is missing or refuses.</summary>
    public static ScreenStreams? TryOpen(SafeFileHandle remote, IReadOnlyList<uint> nodes)
    {
        var streams = new ScreenStreams();
        try
        {
            pw_init(0, 0);
            if (streams.Open(remote, nodes)) return streams;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }
        streams.Dispose();
        return null;
    }

    private bool Open(SafeFileHandle remote, IReadOnlyList<uint> nodes)
    {
        _loop = pw_thread_loop_new("cursorsight-screens", 0);
        if (_loop == 0 || pw_thread_loop_start(_loop) < 0) return false;
        pw_thread_loop_lock(_loop);
        try
        {
            _context = pw_context_new(pw_thread_loop_get_loop(_loop), 0, 0);
            if (_context == 0) return false;
            // PipeWire closes the descriptor itself, also when it fails.
            int fd = (int)remote.DangerousGetHandle();
            remote.SetHandleAsInvalid();
            _core = pw_context_connect_fd(_context, fd, 0, 0);
            if (_core == 0) return false;
            foreach (uint node in nodes)
            {
                var s = new Stream { Owner = this, Index = _streams.Count, Hook = (Hook*)NativeMemory.AllocZeroed((nuint)sizeof(Hook)) };
                _streams.Add(s);
                s.Self = GCHandle.ToIntPtr(GCHandle.Alloc(s));
                s.Handle = pw_stream_new(_core, "CursorSight", pw_properties_new_string("{ media.type = Video, media.category = Capture, media.role = Screen }"));
                if (s.Handle == 0) return false;
                pw_stream_add_listener(s.Handle, s.Hook, Events, s.Self);
                fixed (byte* format = Pod.VideoFormat())
                {
                    if (pw_stream_connect(s.Handle, 0, node, Autoconnect | MapBuffers, &format, 1) < 0) return false;
                }
            }
            return true;
        }
        finally
        {
            pw_thread_loop_unlock(_loop);
        }
    }

    // ------------------------------------------------------------------ on PipeWire's thread

    private static Stream Of(nint data) => (Stream)GCHandle.FromIntPtr(data).Target!;

    [UnmanagedCallersOnly]
    private static void OnParam(nint data, uint id, byte* param)
    {
        if (id != ParamFormat || param == null) return;
        Stream s = Of(data);
        (uint format, int width, int height) = Pod.ReadVideoFormat(param);
        (s.Format, s.Width, s.Height) = (format, width, height);
        fixed (byte* buffers = Pod.Buffers(), cursor = Pod.CursorMeta())
        {
            byte** both = stackalloc byte*[2] { buffers, cursor };
            _ = pw_stream_update_params(s.Handle, both, 2);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnRemoveBuffer(nint data, Buffer* buffer)
    {
        Stream s = Of(data);
        if (s.Newest == buffer) s.Newest = null;
    }

    [UnmanagedCallersOnly]
    private static void OnProcess(nint data)
    {
        Stream s = Of(data);
        for (Buffer* b; (b = pw_stream_dequeue_buffer(s.Handle)) != null;)
        {
            s.Owner.ReadCursor(s, b->Spa);
            // When only the pointer moved, the buffer has no image and says so.
            Data* d = b->Spa->DataCount > 0 ? b->Spa->Datas : null;
            if (d != null && d->Bytes != null && d->Chunk->Size > 0 && (d->Chunk->Flags & ChunkCorrupted) == 0)
            {
                Buffer* old = s.Newest;
                s.Newest = b;
                b = old;
            }
            if (b != null) _ = pw_stream_queue_buffer(s.Handle, b);
        }
    }

    private void ReadCursor(Stream s, SpaBuffer* buffer)
    {
        for (uint i = 0; i < buffer->MetaCount; i++)
        {
            if (buffer->Metas[i].Type != MetaCursor || buffer->Metas[i].Size < sizeof(Cursor)) continue;
            var c = (Cursor*)buffer->Metas[i].Data;
            lock (_positionLock)
            {
                // Id 0: the pointer is not on this screen.
                if (c->Id != 0) _position = (s.Index, c->X, c->Y);
            }
        }
    }

    // ------------------------------------------------------------------ for CursorSight

    /// <summary>The screen the pointer is on, and where, in that screen's pixels.</summary>
    public (int Screen, int X, int Y)? Position
    {
        get { lock (_positionLock) return _position; }
    }

    /// <summary>The size of a screen's images, or 0 by 0 before the first.</summary>
    public (int Width, int Height) Size(int screen)
    {
        pw_thread_loop_lock(_loop);
        try { return _streams[screen].Newest != null ? (_streams[screen].Width, _streams[screen].Height) : default; }
        finally { pw_thread_loop_unlock(_loop); }
    }

    /// <summary>Copies a part of one screen into <paramref name="target"/>, at the given place.</summary>
    public bool Copy(int screen, PixelRect part, SKBitmap target, int left, int top)
    {
        pw_thread_loop_lock(_loop);
        try
        {
            Stream s = _streams[screen];
            if (s.Newest == null) return false;
            Data* d = s.Newest->Spa->Datas;
            int stride = d->Chunk->Stride > 0 ? d->Chunk->Stride : s.Width * 4;
            if (part.Left < 0 || part.Top < 0 || part.Right > s.Width || part.Bottom > s.Height || stride < s.Width * 4
                || d->Chunk->Offset + (long)stride * (s.Height - 1) + s.Width * 4L > d->MaxSize) return false;
            bool swap = s.Format is FormatRgbx or FormatRgba;
            for (int row = 0; row < part.Height; row++)
            {
                var from = new ReadOnlySpan<uint>(d->Bytes + d->Chunk->Offset + (long)(part.Top + row) * stride + part.Left * 4L, part.Width);
                var to = new Span<uint>((byte*)target.GetPixels() + (long)(top + row) * target.RowBytes + left * 4L, part.Width);
                for (int i = 0; i < from.Length; i++)
                {
                    uint p = from[i];
                    to[i] = 0xFF000000 | (swap ? (p & 0xFF) << 16 | (p & 0xFF00) | (p >> 16 & 0xFF) : p);
                }
            }
            return true;
        }
        finally
        {
            pw_thread_loop_unlock(_loop);
        }
    }

    public void Dispose()
    {
        if (_loop == 0) return;
        pw_thread_loop_lock(_loop);
        foreach (Stream s in _streams.Where(s => s.Handle != 0)) pw_stream_destroy(s.Handle);
        if (_core != 0) _ = pw_core_disconnect(_core);
        if (_context != 0) pw_context_destroy(_context);
        pw_thread_loop_unlock(_loop);
        pw_thread_loop_stop(_loop);
        pw_thread_loop_destroy(_loop);
        _loop = 0;
        foreach (Stream s in _streams)
        {
            if (s.Self != 0) GCHandle.FromIntPtr(s.Self).Free();
            NativeMemory.Free(s.Hook);
        }
        _streams.Clear();
    }
}
