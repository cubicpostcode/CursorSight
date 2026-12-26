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
using System.Speech.Synthesis;
using CursorSight.Core.Platform;
using CursorSight.Core.Settings;
using CursorSight.Core.Speech;

namespace CursorSight.Platform.Windows;

/// <summary>Offline speech with the installed Windows voices.</summary>
internal sealed class SapiSpeechOutput : ISpeechOutput
{
    private readonly Lock _lock = new();
    private readonly SpeechSynthesizer _synth;
    private volatile bool _enabled = true, _ssmlFailed;
    private string _lastPlainText = string.Empty;
    private bool _disposed;

    private SapiSpeechOutput(SpeechSynthesizer synth)
    {
        _synth = synth;
        synth.SpeakStarted += (_, _) => StartedAt = DateTime.Now;
        synth.SpeakCompleted += OnCompleted;
    }

    public static SapiSpeechOutput? TryCreate()
    {
        var synth = new SpeechSynthesizer();
        try
        {
            synth.SetOutputToDefaultAudioDevice();
            return new SapiSpeechOutput(synth);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            synth.Dispose();
            return null;
        }
    }

    /// <summary>When CursorSight last started and finished speaking, so the microphone can ignore CursorSight's own voice.</summary>
    public DateTime StartedAt { get; private set; } = DateTime.MinValue;
    public DateTime EndedAt { get; private set; } = DateTime.MinValue;

    /// <summary>Everything queued has been said (not raised when speech was cut off).</summary>
    public event Action? Finished;

    public bool IsAvailable => true;

    public bool IsSpeaking => Try(() => _synth.State == SynthesizerState.Speaking);

    public IReadOnlyList<string> GetVoiceNames()
    {
        List<string> names = [];
        Try(() => { names = Voices().ToList(); return true; });
        return names;
    }

    private IEnumerable<string> Voices() => _synth.GetInstalledVoices().Where(v => v.Enabled).Select(v => v.VoiceInfo.Name).OfType<string>();

    public void Apply(AppSettings settings) => Try(() =>
    {
        _enabled = settings.EnableSpeech;
        if (!_enabled) _synth.SpeakAsyncCancelAll();
        _synth.Rate = Math.Clamp(settings.SpeechRate, -5, 5);
        _synth.Volume = Math.Clamp(settings.SpeechVolume, 0, 100);
        if (settings.VoiceName.Length > 0 && _synth.Voice?.Name != settings.VoiceName && Voices().Contains(settings.VoiceName)) _synth.SelectVoice(settings.VoiceName);
        return true;
    });

    public void Speak(Utterance utterance)
    {
        string plain = Phrases.ToPlainText(utterance);
        if (!_enabled || plain.Length == 0) return;
        bool spoken = Try(() =>
        {
            _synth.SpeakAsyncCancelAll();
            _lastPlainText = plain;
            if (_ssmlFailed) _synth.SpeakAsync(plain);
            else _synth.SpeakSsmlAsync(Phrases.ToSsml(utterance, _synth.Voice?.Culture?.Name is { Length: > 0 } c ? c : "en-US"));
            return true;
        });
        if (!spoken) FallBackToPlainText();
    }

    /// <summary>Very old or third-party voices reject SSML: use plain text from then on.</summary>
    private void FallBackToPlainText()
    {
        if (_ssmlFailed || _disposed) return;
        _ssmlFailed = true;
        Try(() => { _synth.SpeakAsync(_lastPlainText); return true; });
    }

    public void Enqueue(string text)
    {
        if (!_enabled || string.IsNullOrWhiteSpace(text)) return;
        Try(() =>
        {
            _lastPlainText = _synth.State == SynthesizerState.Speaking ? _lastPlainText + " " + text : text;
            _synth.SpeakAsync(text);
            return true;
        });
    }

    public void Stop() => Try(() => { _synth.SpeakAsyncCancelAll(); return true; });

    private void OnCompleted(object? sender, SpeakCompletedEventArgs e)
    {
        EndedAt = DateTime.Now;
        if (e.Cancelled) return;
        if (e.Error != null) FallBackToPlainText();
        else if (!IsSpeaking) Finished?.Invoke();
    }

    private bool Try(Func<bool> action)
    {
        lock (_lock)
        {
            if (_disposed) return false;
            try { return action(); }
            catch (Exception ex) when (IsExpected(ex)) { return false; }
        }
    }

    internal static bool IsExpected(Exception ex) =>
        ex is InvalidOperationException or ArgumentException or FormatException or PlatformNotSupportedException or COMException or UnauthorizedAccessException;

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
        }
        try { _synth.SpeakAsyncCancelAll(); }
        catch (Exception ex) when (IsExpected(ex)) { }
        _synth.Dispose();
    }
}
