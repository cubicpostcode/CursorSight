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
using CursorSight.Core.Platform;
using CursorSight.Core.Settings;
using CursorSight.Core.Speech;

namespace CursorSight.Platform.Linux.Voice;

/// <summary>
/// Offline voice commands, with the same modes and rules as on Windows. The microphone is open only while listening, and
/// the sound is never stored.
/// </summary>
internal sealed class VoskVoiceRecognizer(Func<bool> isSpeaking, Func<string?> problem, Func<IMicrophone?> open) : IVoiceRecognizer
{
    private const double MinimumConfidence = 0.70, SilenceSeconds = 6, LongestSeconds = 12, EchoSeconds = 0.4;
    private const int BytesPerSecond = 32000;
    private const string Gone = "Microphone voice control is unavailable.";
    private readonly VoskModel _model = new();
    private readonly Lock _lock = new();
    private Session? _session;
    private MicrophoneMode _mode;
    private bool _disposed;

    /// <summary>One opening of the microphone.</summary>
    private sealed class Session
    {
        public volatile bool Stop, Open;
        public Thread? Thread;
    }

    public event Action<VoiceCommand>? CommandRecognized;
    public event Action<bool>? ListeningChanged;
    public event Action<string>? Failed;

    public bool IsRunning { get { lock (_lock) return _mode != MicrophoneMode.Off; } }
    public bool IsListening { get { lock (_lock) return _session is { Open: true }; } }

    public bool SetMode(MicrophoneMode mode, out string? error)
    {
        error = null;
        lock (_lock)
        {
            if (_disposed) return mode == MicrophoneMode.Off;
            if (_mode == mode) return true;
        }
        if (mode == MicrophoneMode.Off)
        {
            Release();
            return true;
        }
        if ((error = problem()) != null) return false;
        lock (_lock)
        {
            End();
            _mode = mode;
        }
        if (mode == MicrophoneMode.AlwaysListening) Listen(afterSpeech: false);
        else ThreadPool.QueueUserWorkItem(_ => Prepare());
        return true;
    }

    /// <summary>Loads the model ahead of the first command, unless the microphone was turned off in the meantime.</summary>
    private void Prepare()
    {
        _model.Load();
        if (!IsRunning) _model.Dispose();
    }

    public bool Toggle()
    {
        lock (_lock)
        {
            if (End()) return false;
        }
        return Listen(afterSpeech: false);
    }

    public void ListenAfterSpeech()
    {
        lock (_lock)
        {
            if (_mode != MicrophoneMode.PushToTalk) return;
        }
        Listen(afterSpeech: true);
    }

    /// <summary>Call inside the lock. True if there was a session to end.</summary>
    private bool End()
    {
        if (_session == null) return false;
        _session.Stop = true;
        _session = null;
        return true;
    }

    private bool Listen(bool afterSpeech)
    {
        lock (_lock)
        {
            if (_disposed || _mode == MicrophoneMode.Off) return false;
            if (_session != null) return true;
            Session s = _session = new Session();
            bool always = _mode == MicrophoneMode.AlwaysListening;
            s.Thread = new Thread(() => Run(s, always, afterSpeech)) { IsBackground = true, Name = "Voice commands" };
            s.Thread.Start();
            return true;
        }
    }

    private void Run(Session s, bool always, bool afterSpeech)
    {
        VoiceCommand? command = null;
        bool failed = false;
        if (afterSpeech) WaitForSpeech(s);
        if (!s.Stop)
        {
            using VoskModel.Recognizer? recognizer = _model.TryCreate();
            using IMicrophone? microphone = recognizer != null ? open() : null;
            if (recognizer == null || microphone == null) failed = true;
            // Some microphones need a moment. The listening sound must not come before they really hear.
            else if (!microphone.Read(new byte[BytesPerSecond / 10])) failed = true;
            else if (!s.Stop)
            {
                s.Open = true;
                ListeningChanged?.Invoke(true);
                failed = !Hear(s, always, recognizer, microphone, out command);
            }
        }
        bool wasOpen = s.Open;
        lock (_lock)
        {
            s.Open = false;
            if (_session == s) _session = null;
            else failed = false;   // Ended on purpose.
        }
        if (wasOpen) ListeningChanged?.Invoke(false);
        if (failed)
        {
            Release();
            Failed?.Invoke(Gone);
        }
        // After closing, because a command can ask a question and listen for the answer.
        if (command != null) CommandRecognized?.Invoke(command);
    }

    /// <summary>Speech starts a moment after it is asked for, or not at all.</summary>
    private void WaitForSpeech(Session s)
    {
        for (int i = 0; i < 30 && !s.Stop && !isSpeaking(); i++) Thread.Sleep(50);
        for (int i = 0; i < 400 && !s.Stop && isSpeaking(); i++) Thread.Sleep(50);
    }

    /// <summary>Always: reports every command until stopped. Push to talk: returns the first one. False if the microphone is gone.</summary>
    private bool Hear(Session s, bool always, VoskModel.Recognizer recognizer, IMicrophone microphone, out VoiceCommand? command)
    {
        command = null;
        var sound = new byte[BytesPerSecond / 10];
        double seconds = 0, ownVoiceUntil = -1;
        while (!s.Stop)
        {
            if (!microphone.Read(sound)) return false;
            seconds += 0.1;
            if (isSpeaking()) ownVoiceUntil = seconds + EchoSeconds;
            bool finished = recognizer.Accept(sound);
            if (!always && !finished && seconds > SilenceSeconds && (seconds > LongestSeconds || !recognizer.HearsSomething()))
            {
                command = Understand(recognizer.FinalResult());
                return true;
            }
            if (!finished) continue;
            VoskModel.Heard heard = recognizer.Result();
            VoiceCommand? c = Understand(heard);
            if (!always)
            {
                if (heard.Text.Length == 0) continue;
                command = c;
                return true;
            }
            // Never act on CursorSight's own voice.
            if (c != null && (heard.Start > ownVoiceUntil || c.Action == VoiceAction.Stop)) CommandRecognized?.Invoke(c);
        }
        return true;
    }

    private static VoiceCommand? Understand(VoskModel.Heard heard) => heard.Confidence >= MinimumConfidence ? VoiceGrammar.Parse(heard.Text) : null;

    private void Release()
    {
        lock (_lock)
        {
            End();
            _mode = MicrophoneMode.Off;
        }
        _model.Dispose();
    }

    public void Dispose()
    {
        Thread? thread;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            thread = _session?.Thread;
        }
        Release();
        if (thread != Thread.CurrentThread) thread?.Join(1000);
    }
}
