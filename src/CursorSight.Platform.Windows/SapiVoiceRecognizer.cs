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

using System.Globalization;
using System.Speech.Recognition;
using CursorSight.Core.Platform;
using CursorSight.Core.Settings;
using CursorSight.Core.Speech;

namespace CursorSight.Platform.Windows;

/// <summary>Offline voice commands with the Windows speech recognizer and a fixed grammar. Audio never leaves the PC.</summary>
internal sealed class SapiVoiceRecognizer : IVoiceRecognizer
{
    private const float MinimumConfidence = 0.70f;
    private readonly SapiSpeechOutput? _speech;
    private readonly Lock _lock = new();
    private SpeechRecognitionEngine? _engine;
    private MicrophoneMode _mode;
    private bool _listening, _stopRequested, _disposed;
    private volatile bool _listenAfterSpeech;

    public SapiVoiceRecognizer(SapiSpeechOutput? speech)
    {
        _speech = speech;
        if (speech != null) speech.Finished += OnSpeechFinished;
    }

    public event Action<VoiceCommand>? CommandRecognized;
    public event Action<bool>? ListeningChanged;
    public event Action<string>? Failed;

    public bool IsRunning { get { lock (_lock) return _engine != null; } }
    public bool IsListening { get { lock (_lock) return _listening; } }

    public static bool IsInstalled()
    {
        try { return SpeechRecognitionEngine.InstalledRecognizers().Count > 0; }
        catch (Exception ex) when (SapiSpeechOutput.IsExpected(ex)) { return false; }
    }

    public bool SetMode(MicrophoneMode mode, out string? error)
    {
        error = null;
        if (mode == MicrophoneMode.Off)
        {
            Release();
            return true;
        }
        lock (_lock)
        {
            if (_disposed) return false;
            if (_engine != null && _mode == mode) return true;
            if (_engine == null && (_engine = Create(out error)) == null) return false;
            _mode = mode;
        }
        Cancel();
        if (mode == MicrophoneMode.AlwaysListening) Listen();
        return true;
    }

    public bool Toggle()
    {
        if (IsListening)
        {
            Cancel();
            return false;
        }
        return Listen();
    }

    public void ListenAfterSpeech()
    {
        lock (_lock)
        {
            if (_mode != MicrophoneMode.PushToTalk || _engine == null) return;
        }
        _listenAfterSpeech = true;
        // Speech starts a moment after it is asked for; without a voice there is nothing to wait for.
        if (_speech == null) OnSpeechFinished();
    }

    private void OnSpeechFinished()
    {
        if (!_listenAfterSpeech) return;
        _listenAfterSpeech = false;
        ThreadPool.QueueUserWorkItem(_ => Listen());
    }

    /// <summary>One command in push-to-talk mode, or continuously in always-listening mode.</summary>
    private bool Listen()
    {
        lock (_lock)
        {
            if (_engine == null || _listening || _mode == MicrophoneMode.Off) return _listening;
            bool always = _mode == MicrophoneMode.AlwaysListening;
            try
            {
                _engine.InitialSilenceTimeout = always ? TimeSpan.Zero : TimeSpan.FromSeconds(6);
                _engine.BabbleTimeout = always ? TimeSpan.Zero : TimeSpan.FromSeconds(5);
                _engine.RecognizeAsync(always ? RecognizeMode.Multiple : RecognizeMode.Single);
                _listening = true;
                _stopRequested = false;
            }
            catch (Exception ex) when (SapiSpeechOutput.IsExpected(ex))
            {
                return false;
            }
        }
        ListeningChanged?.Invoke(true);
        return true;
    }

    private void Cancel()
    {
        SpeechRecognitionEngine? engine;
        lock (_lock)
        {
            if (!_listening) return;
            _stopRequested = true;
            engine = _engine;
        }
        try { engine?.RecognizeAsyncCancel(); }
        catch (Exception ex) when (SapiSpeechOutput.IsExpected(ex)) { }
    }

    private SpeechRecognitionEngine? Create(out string? error)
    {
        SpeechRecognitionEngine? engine = null;
        try
        {
            IReadOnlyList<RecognizerInfo> all = SpeechRecognitionEngine.InstalledRecognizers();
            RecognizerInfo? info = all.FirstOrDefault(r => r.Culture.Name == CultureInfo.CurrentUICulture.Name && r.Culture.TwoLetterISOLanguageName == "en")
                                   ?? all.FirstOrDefault(r => r.Culture.Name == "en-US") ?? all.FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == "en");
            if (info == null)
            {
                error = "Voice commands need the English Windows speech recognizer, which is not installed.";
                return null;
            }
            engine = new SpeechRecognitionEngine(info);
            engine.LoadGrammar(SapiGrammar.Build(info.Culture));
            engine.SetInputToDefaultAudioDevice();
            engine.SpeechRecognized += OnRecognized;
            engine.RecognizeCompleted += OnCompleted;
            error = null;
            return engine;
        }
        catch (Exception ex) when (SapiSpeechOutput.IsExpected(ex))
        {
            engine?.Dispose();
            error = "No microphone or speech recognizer is available.";
            return null;
        }
    }

    private void Release()
    {
        SpeechRecognitionEngine? engine;
        bool was;
        lock (_lock)
        {
            (engine, _engine) = (_engine, null);
            (was, _listening) = (_listening, false);
            _mode = MicrophoneMode.Off;
        }
        _listenAfterSpeech = false;
        if (engine == null) return;
        engine.SpeechRecognized -= OnRecognized;
        engine.RecognizeCompleted -= OnCompleted;
        try { engine.RecognizeAsyncCancel(); }
        catch (Exception ex) when (SapiSpeechOutput.IsExpected(ex)) { }
        engine.Dispose();
        if (was) ListeningChanged?.Invoke(false);
    }

    private void OnRecognized(object? sender, SpeechRecognizedEventArgs e)
    {
        if (e.Result is not { Confidence: >= MinimumConfidence } result || VoiceGrammar.Parse(result.Text) is not { } command) return;
        MicrophoneMode mode;
        lock (_lock) mode = _mode;
        if (mode == MicrophoneMode.AlwaysListening && command.Action != VoiceAction.Stop && _speech is { } s)
        {
            // Never act on CursorSight's own voice.
            DateTime heard = result.Audio?.StartTime ?? DateTime.Now;
            if (s.IsSpeaking || (heard >= s.StartedAt.AddMilliseconds(-200) && heard <= s.EndedAt.AddMilliseconds(400))) return;
        }
        CommandRecognized?.Invoke(command);
    }

    private void OnCompleted(object? sender, RecognizeCompletedEventArgs e)
    {
        bool failed;
        lock (_lock)
        {
            if (!ReferenceEquals(sender, _engine)) return;
            // Ending without being asked to, other than after one push-to-talk phrase, means the microphone is gone.
            failed = e.Error != null || e.InputStreamEnded || (!_stopRequested && !e.Cancelled && _mode == MicrophoneMode.AlwaysListening);
            _stopRequested = _listening = false;
        }
        ListeningChanged?.Invoke(false);
        if (!failed) return;
        // An engine must not be disposed from inside its own event.
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Release();
            Failed?.Invoke("Microphone voice control is unavailable.");
        });
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
        }
        if (_speech != null) _speech.Finished -= OnSpeechFinished;
        Release();
    }
}
