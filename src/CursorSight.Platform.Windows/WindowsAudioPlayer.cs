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
using static CursorSight.Platform.Windows.Win32;

namespace CursorSight.Platform.Windows;

/// <summary>Plays WAV data from memory. A new sound replaces the one still playing, so ticks never pile up.</summary>
internal sealed class WindowsAudioPlayer : IAudioPlayer
{
    private const uint Async = 1, NoDefault = 2, Memory = 4;
    private readonly Lock _lock = new();
    private nint _playing;
    private bool _disposed;

    public void Play(byte[] wav)
    {
        lock (_lock)
        {
            if (_disposed) return;
            // Unmanaged, because Windows keeps reading the buffer after PlaySound returns.
            nint next = Marshal.AllocHGlobal(wav.Length);
            Marshal.Copy(wav, 0, next, wav.Length);
            PlaySound(next, 0, Memory | Async | NoDefault);
            // Starting a sound has ended the previous one, so its buffer is free now.
            if (_playing != 0) Marshal.FreeHGlobal(_playing);
            _playing = next;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            PlaySound(0, 0, 0);
            if (_playing != 0) Marshal.FreeHGlobal(_playing);
            _playing = 0;
        }
    }
}
