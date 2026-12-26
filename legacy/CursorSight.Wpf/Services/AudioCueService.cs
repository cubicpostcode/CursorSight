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
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace CursorSight.Services
{
    /// <summary>Short sounds for frequent events, so CursorSight can stay quiet instead of speaking.</summary>
    public enum CueKind
    {
        /// <summary>Two rising notes: the microphone is listening.</summary>
        ListenStart,
        /// <summary>Two falling notes: the microphone stopped listening.</summary>
        ListenStop,
        /// <summary>A low, soft knock: the pointer is at the edge and cannot go further that way.</summary>
        Edge,
        /// <summary>A quick upward sweep: the pointer wrapped to the opposite side of the desktop.</summary>
        Wrap,
        /// <summary>A double chime: the pointer moved onto another screen.</summary>
        ScreenCross,
        /// <summary>A very soft pulse, repeated while vision AI is working, so silence never feels like a hang.</summary>
        Working
    }

    /// <summary>
    /// Generates short in-memory stereo 16-bit PCM WAV ticks (panned by X%, pitched by Y%) and plays them
    /// asynchronously with winmm PlaySound. No audio files ship with the app.
    /// </summary>
    public sealed class AudioCueService : IDisposable
    {
        private const int SampleRate = 44100;
        private const int DurationMs = 55;
        private const double MinFrequency = 330.0;
        private const double MaxFrequency = 1320.0;
        private const int MaxCachedTicks = 512;

        // WAV buffers live in unmanaged memory so the GC can never move them while PlaySound reads asynchronously.
        private readonly Dictionary<(int X, int Y, int Volume), IntPtr> _cache = new();
        private readonly Dictionary<(CueKind Kind, int Volume), IntPtr> _cueCache = new();
        private readonly object _lock = new();
        private bool _available = true;
        private bool _disposed;

        /// <summary>Plays a boundary tick. X% pans left-to-right, Y% raises pitch bottom-to-top.</summary>
        public void PlayTick(int xPercent, int yPercent, int volumePercent)
        {
            int volume = Math.Clamp(volumePercent, 0, 100);
            if (volume == 0) return;
            var key = (Math.Clamp(xPercent, 0, 100), Math.Clamp(yPercent, 0, 100), volume);

            lock (_lock)
            {
                if (_disposed || !_available) return;
                try
                {
                    if (!_cache.TryGetValue(key, out IntPtr buffer))
                    {
                        if (_cache.Count >= MaxCachedTicks) ClearCacheLocked();
                        byte[] wav = BuildTickWav(key.Item1, key.Item2, volume);
                        buffer = Marshal.AllocHGlobal(wav.Length);
                        Marshal.Copy(wav, 0, buffer, wav.Length);
                        _cache[key] = buffer;
                    }

                    // A new PlaySound call replaces any tick still playing, so ticks never pile up.
                    if (!PlaySound(buffer, IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT))
                    {
                        // No audio output device: stay silent rather than fail repeatedly.
                        _available = HasAudioOutput();
                    }
                }
                catch (Exception ex) when (ex is OutOfMemoryException or DllNotFoundException or EntryPointNotFoundException)
                {
                    _available = false;
                }
            }
        }

        /// <summary>Plays one of the fixed event sounds at the given volume (0-100). Never throws.</summary>
        public void PlayCue(CueKind kind, int volumePercent)
        {
            int volume = Math.Clamp(volumePercent, 0, 100);
            if (volume == 0) return;
            lock (_lock)
            {
                if (_disposed || !_available) return;
                try
                {
                    if (!_cueCache.TryGetValue((kind, volume), out IntPtr buffer))
                    {
                        byte[] wav = BuildCueWav(kind, volume);
                        buffer = Marshal.AllocHGlobal(wav.Length);
                        Marshal.Copy(wav, 0, buffer, wav.Length);
                        _cueCache[(kind, volume)] = buffer;
                    }
                    if (!PlaySound(buffer, IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT)) _available = HasAudioOutput();
                }
                catch (Exception ex) when (ex is OutOfMemoryException or DllNotFoundException or EntryPointNotFoundException)
                {
                    _available = false;
                }
            }
        }

        /// <summary>Builds a centred stereo WAV for an event sound from a few short gliding notes.</summary>
        public static byte[] BuildCueWav(CueKind kind, int volumePercent)
        {
            // (start frequency, end frequency, duration in ms, relative loudness); 0 Hz is a pause.
            (double From, double To, int Ms, double Gain)[] notes = kind switch
            {
                CueKind.ListenStart => new[] { (660.0, 660.0, 70, 1.0), (0.0, 0.0, 25, 0.0), (990.0, 990.0, 90, 1.0) },
                CueKind.ListenStop => new[] { (990.0, 990.0, 70, 1.0), (0.0, 0.0, 25, 0.0), (660.0, 660.0, 90, 1.0) },
                CueKind.Edge => new[] { (190.0, 150.0, 90, 1.3) },
                CueKind.Wrap => new[] { (420.0, 1400.0, 150, 0.9) },
                CueKind.ScreenCross => new[] { (1175.0, 1175.0, 60, 0.8), (0.0, 0.0, 30, 0.0), (1175.0, 1175.0, 60, 0.8) },
                _ => new[] { (520.0, 520.0, 45, 0.35) }
            };

            const short channels = 2;
            const short bitsPerSample = 16;
            short blockAlign = (short)(channels * bitsPerSample / 8);
            int frames = 0;
            foreach (var n in notes) frames += SampleRate * n.Ms / 1000;
            int dataBytes = frames * blockAlign;
            double amplitude = 0.5 * (Math.Clamp(volumePercent, 0, 100) / 100.0) * short.MaxValue;

            using var ms = new MemoryStream(44 + dataBytes);
            using (var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF"));
                w.Write(36 + dataBytes);
                w.Write(Encoding.ASCII.GetBytes("WAVE"));
                w.Write(Encoding.ASCII.GetBytes("fmt "));
                w.Write(16);
                w.Write((short)1);
                w.Write(channels);
                w.Write(SampleRate);
                w.Write(SampleRate * blockAlign);
                w.Write(blockAlign);
                w.Write(bitsPerSample);
                w.Write(Encoding.ASCII.GetBytes("data"));
                w.Write(dataBytes);

                foreach ((double from, double to, int durationMs, double gain) in notes)
                {
                    int count = SampleRate * durationMs / 1000;
                    int attack = Math.Max(1, SampleRate * 5 / 1000);
                    double phase = 0;
                    for (int i = 0; i < count; i++)
                    {
                        double progress = (double)i / Math.Max(1, count - 1);
                        double frequency = from + (to - from) * progress;
                        phase += 2.0 * Math.PI * frequency / SampleRate;
                        double envelope = i < attack ? (double)i / attack : Math.Exp(-4.0 * (i - attack) / Math.Max(1, count - attack));
                        double sample = from <= 0 ? 0 : Math.Sin(phase) * envelope * amplitude * gain;
                        short value = (short)Math.Clamp(sample, short.MinValue, short.MaxValue);
                        w.Write(value);
                        w.Write(value);
                    }
                }
            }
            return ms.ToArray();
        }

        /// <summary>Builds a complete RIFF/WAVE file: stereo, 16-bit, 44.1 kHz sine tick with a smooth envelope.</summary>
        public static byte[] BuildTickWav(int xPercent, int yPercent, int volumePercent)
        {
            int frames = SampleRate * DurationMs / 1000;
            const short channels = 2;
            const short bitsPerSample = 16;
            short blockAlign = (short)(channels * bitsPerSample / 8);
            int dataBytes = frames * blockAlign;

            double frequency = MinFrequency + (MaxFrequency - MinFrequency) * (Math.Clamp(yPercent, 0, 100) / 100.0);
            double pan = Math.Clamp(xPercent, 0, 100) / 100.0;
            // Equal-power panning keeps loudness constant across the screen.
            double leftGain = Math.Cos(pan * Math.PI / 2.0);
            double rightGain = Math.Sin(pan * Math.PI / 2.0);
            double amplitude = 0.55 * (Math.Clamp(volumePercent, 0, 100) / 100.0) * short.MaxValue;

            using var ms = new MemoryStream(44 + dataBytes);
            using (var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF"));
                w.Write(36 + dataBytes);
                w.Write(Encoding.ASCII.GetBytes("WAVE"));
                w.Write(Encoding.ASCII.GetBytes("fmt "));
                w.Write(16);
                w.Write((short)1);
                w.Write(channels);
                w.Write(SampleRate);
                w.Write(SampleRate * blockAlign);
                w.Write(blockAlign);
                w.Write(bitsPerSample);
                w.Write(Encoding.ASCII.GetBytes("data"));
                w.Write(dataBytes);

                int attack = Math.Max(1, SampleRate * 4 / 1000);
                for (int i = 0; i < frames; i++)
                {
                    double t = (double)i / SampleRate;
                    double envelope = i < attack
                        ? (double)i / attack
                        : Math.Exp(-6.0 * (i - attack) / (frames - attack));
                    double sample = Math.Sin(2.0 * Math.PI * frequency * t) * envelope * amplitude;
                    w.Write((short)Math.Clamp(sample * leftGain, short.MinValue, short.MaxValue));
                    w.Write((short)Math.Clamp(sample * rightGain, short.MinValue, short.MaxValue));
                }
            }
            return ms.ToArray();
        }

        private void ClearCacheLocked()
        {
            // Stop playback before releasing any buffer PlaySound might still be reading.
            PlaySound(IntPtr.Zero, IntPtr.Zero, 0);
            foreach (IntPtr ptr in _cache.Values) Marshal.FreeHGlobal(ptr);
            _cache.Clear();
            foreach (IntPtr ptr in _cueCache.Values) Marshal.FreeHGlobal(ptr);
            _cueCache.Clear();
        }

        private static bool HasAudioOutput()
        {
            try { return waveOutGetNumDevs() > 0; }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                try { ClearCacheLocked(); }
                catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
                {
                    foreach (IntPtr ptr in _cache.Values) Marshal.FreeHGlobal(ptr);
                    _cache.Clear();
                    foreach (IntPtr ptr in _cueCache.Values) Marshal.FreeHGlobal(ptr);
                    _cueCache.Clear();
                }
            }
        }

        private const uint SND_ASYNC = 0x0001;
        private const uint SND_NODEFAULT = 0x0002;
        private const uint SND_MEMORY = 0x0004;

        [DllImport("winmm.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PlaySound(IntPtr pszSound, IntPtr hmod, uint fdwSound);

        [DllImport("winmm.dll")]
        private static extern uint waveOutGetNumDevs();
    }
}

