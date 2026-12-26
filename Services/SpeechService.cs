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
using System.Globalization;
using System.Linq;
using System.Security;
using System.Speech.Recognition;
using System.Speech.Synthesis;
using System.Text;
using CursorSight.Models;

namespace CursorSight.Services
{
    /// <summary>
    /// Offline W3C SSML 1.0 text-to-speech (interrupt-on-new-speech, Y-axis pitch mapping) and offline
    /// strict-grammar voice command recognition via System.Speech.
    /// </summary>
    public sealed class SpeechService : IDisposable
    {
        private const float MinimumConfidence = 0.70f;

        private readonly object _ttsLock = new();
        private readonly object _recLock = new();
        private SpeechSynthesizer? _synth;
        private SpeechRecognitionEngine? _recognizer;
        private bool _enabled = true;
        private bool _ssmlFailed;
        private string _lastPlainText = string.Empty;
        private bool _disposed;
        private MicrophoneMode _micMode = MicrophoneMode.Off;
        private bool _listening;
        private bool _alwaysMuted;
        private bool _stopRequested;
        private bool _listenAfterSpeech;
        private DateTime _speechStart = DateTime.MinValue;
        private DateTime _speechEnd = DateTime.MinValue;

        /// <summary>Raised on a background thread with each recognized and parsed command.</summary>
        public event Action<VoiceCommand>? CommandRecognized;

        /// <summary>Raised on a background thread when listening starts (true) or stops (false), for the listening sounds.</summary>
        public event Action<bool>? ListeningChanged;

        /// <summary>Raised on a background thread if recognition stops unexpectedly (e.g. microphone unplugged).</summary>
        public event Action<string>? RecognitionFailed;

        public SpeechService()
        {
            try
            {
                var synth = new SpeechSynthesizer();
                try
                {
                    synth.SetOutputToDefaultAudioDevice();
                    synth.SpeakCompleted += OnSpeakCompleted;
                    synth.SpeakStarted += OnSpeakStarted;
                    _synth = synth;
                }
                catch
                {
                    synth.Dispose();
                    throw;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException or
                                           System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
            {
                _synth = null;
            }
        }

        public bool IsTtsAvailable => _synth != null;

        /// <summary>True while a microphone mode is active and the recognizer is loaded.</summary>
        public bool IsRecognitionRunning
        {
            get { lock (_recLock) return _recognizer != null; }
        }

        /// <summary>True while the microphone is actually listening (push-to-talk window open, or always-listening and not muted).</summary>
        public bool IsListening
        {
            get { lock (_recLock) return _listening; }
        }

        /// <summary>True while CursorSight itself is speaking.</summary>
        public bool IsSpeaking
        {
            get
            {
                lock (_ttsLock)
                {
                    try { return _synth != null && _synth.State == SynthesizerState.Speaking; }
                    catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { return false; }
                }
            }
        }

        /// <summary>Names of installed, enabled Windows voices.</summary>
        public IReadOnlyList<string> GetVoiceNames()
        {
            lock (_ttsLock)
            {
                if (_synth == null) return Array.Empty<string>();
                try
                {
                    return _synth.GetInstalledVoices().Where(v => v.Enabled).Select(v => v.VoiceInfo.Name).ToList();
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
                {
                    return Array.Empty<string>();
                }
            }
        }

        /// <summary>Live-applies voice, rate, volume and enabled state.</summary>
        public void ApplySettings(AppSettings settings)
        {
            lock (_ttsLock)
            {
                _enabled = settings.EnableSpeech;
                if (_synth == null) return;
                try
                {
                    if (!string.IsNullOrWhiteSpace(settings.VoiceName) &&
                        !string.Equals(_synth.Voice?.Name, settings.VoiceName, StringComparison.Ordinal) &&
                        _synth.GetInstalledVoices().Any(v => v.Enabled && v.VoiceInfo.Name == settings.VoiceName))
                    {
                        _synth.SelectVoice(settings.VoiceName);
                    }
                    _synth.Rate = Math.Clamp(settings.SpeechRate, -5, 5);
                    _synth.Volume = Math.Clamp(settings.SpeechVolume, 0, 100);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
                {
                    // Keep the current voice if the chosen one cannot be selected.
                }
                if (!_enabled) _synth.SpeakAsyncCancelAll();
            }
        }

        /// <summary>
        /// Speaks an optional coordinate clue (pitch-mapped by Y when enabled) followed by body text,
        /// cancelling anything already being spoken.
        /// </summary>
        public void SpeakAnnouncement(string? coordinateText, int yPercent, bool pitchMap, string? body)
        {
            string coord = (coordinateText ?? string.Empty).Trim();
            string text = (body ?? string.Empty).Trim();
            if (coord.Length == 0 && text.Length == 0) return;

            lock (_ttsLock)
            {
                if (_synth == null || !_enabled) return;

                string lang = SafeCulture();
                var ssml = new StringBuilder(256);
                ssml.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
                ssml.Append("<speak version=\"1.0\" xmlns=\"http://www.w3.org/2001/10/synthesis\" xml:lang=\"").Append(lang).Append("\">");
                if (coord.Length > 0)
                {
                    if (pitchMap)
                    {
                        int pitch = (int)Math.Round((Math.Clamp(yPercent, 0, 100) - 50) * 0.4);
                        string pitchAttr = (pitch >= 0 ? "+" : "-") + Math.Abs(pitch).ToString(CultureInfo.InvariantCulture) + "%";
                        ssml.Append("<prosody pitch=\"").Append(pitchAttr).Append("\">").Append(Escape(coord)).Append("</prosody>");
                    }
                    else
                    {
                        ssml.Append(Escape(coord));
                    }
                    if (text.Length > 0) ssml.Append(' ');
                }
                if (text.Length > 0) ssml.Append(Escape(text));
                ssml.Append("</speak>");

                string plain = coord.Length > 0 && text.Length > 0 ? coord + " " + text : coord + text;
                SpeakCore(ssml.ToString(), plain);
            }
        }

        /// <summary>Speaks a plain status message, interrupting current speech.</summary>
        public void Speak(string message) => SpeakAnnouncement(null, 50, false, message);

        /// <summary>Adds text after whatever is being spoken now, without interrupting it (used for streamed descriptions).</summary>
        public void SpeakQueued(string message)
        {
            string text = (message ?? string.Empty).Trim();
            if (text.Length == 0) return;
            lock (_ttsLock)
            {
                if (_synth == null || !_enabled) return;
                try
                {
                    _lastPlainText = _synth.State == SynthesizerState.Speaking ? _lastPlainText + " " + text : text;
                    _synth.SpeakAsync(text);
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException) { }
            }
        }

        /// <summary>Immediately cancels all queued and in-progress speech.</summary>
        public void Stop()
        {
            lock (_ttsLock)
            {
                try { _synth?.SpeakAsyncCancelAll(); }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
            }
        }

        private void SpeakCore(string ssml, string plain)
        {
            if (_synth == null) return;
            try
            {
                _synth.SpeakAsyncCancelAll();
                _lastPlainText = plain;
                if (_ssmlFailed) _synth.SpeakAsync(plain);
                else _synth.SpeakSsmlAsync(ssml);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or
                                           System.Runtime.InteropServices.COMException)
            {
                _ssmlFailed = true;
                try { _synth.SpeakAsync(plain); }
                catch (Exception inner) when (inner is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
            }
        }

        private void OnSpeakStarted(object? sender, SpeakStartedEventArgs e) => _speechStart = DateTime.Now;

        private void OnSpeakCompleted(object? sender, SpeakCompletedEventArgs e)
        {
            _speechEnd = DateTime.Now;
            if (!e.Cancelled && _listenAfterSpeech && !IsSpeaking)
            {
                _listenAfterSpeech = false;
                System.Threading.ThreadPool.QueueUserWorkItem(_ => StartPushToTalkWindow());
            }
            if (e.Cancelled || e.Error == null) return;
            lock (_ttsLock)
            {
                if (_synth == null || _ssmlFailed || _disposed) return;
                // The voice rejected our SSML (very old/third-party engines): fall back to plain text permanently.
                _ssmlFailed = true;
                try { _synth.SpeakAsync(_lastPlainText); }
                catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
            }
        }

        private string SafeCulture()
        {
            try
            {
                string? name = _synth?.Voice?.Culture?.Name;
                return string.IsNullOrEmpty(name) ? "en-US" : name;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                return "en-US";
            }
        }

        private static string Escape(string text) => SecurityElement.Escape(text) ?? string.Empty;

        // ------------------------------------------------------------------ voice recognition

        /// <summary>
        /// Switches the microphone mode. Off releases the microphone. Push to talk loads the recognizer but listens only
        /// after <see cref="ToggleListening"/>. Always listening starts at once. Returns false (never throws) if no
        /// recognizer or microphone is available.
        /// </summary>
        public bool SetMicrophoneMode(MicrophoneMode mode, out string? error)
        {
            error = null;
            if (mode == MicrophoneMode.Off)
            {
                StopRecognition();
                return true;
            }
            if (!EnsureRecognizer(out error)) return false;

            SpeechRecognitionEngine? engine;
            bool cancel;
            lock (_recLock)
            {
                _micMode = mode;
                _alwaysMuted = false;
                engine = _recognizer;
                cancel = _listening;
            }
            if (cancel) CancelListening(engine);
            if (mode == MicrophoneMode.AlwaysListening) StartContinuous();
            return true;
        }

        /// <summary>
        /// The talk shortcut. In push-to-talk mode it opens a listening window for one command, or closes it if already
        /// open. In always-listening mode it mutes or unmutes the microphone. Returns true if the microphone is now listening.
        /// </summary>
        public bool ToggleListening()
        {
            MicrophoneMode mode;
            bool listening;
            SpeechRecognitionEngine? engine;
            lock (_recLock)
            {
                mode = _micMode;
                listening = _listening;
                engine = _recognizer;
            }
            if (engine == null || mode == MicrophoneMode.Off) return false;

            if (listening)
            {
                lock (_recLock) _alwaysMuted = mode == MicrophoneMode.AlwaysListening;
                CancelListening(engine);
                return false;
            }
            Stop();
            if (mode == MicrophoneMode.AlwaysListening)
            {
                lock (_recLock) _alwaysMuted = false;
                return StartContinuous();
            }
            return StartPushToTalkWindow();
        }

        /// <summary>In push-to-talk mode, opens a listening window as soon as the current speech ends (for yes/no questions).</summary>
        public void ListenAfterSpeech()
        {
            lock (_recLock)
            {
                if (_micMode != MicrophoneMode.PushToTalk || _recognizer == null) return;
            }
            if (IsSpeaking) _listenAfterSpeech = true;
            else StartPushToTalkWindow();
        }

        private bool StartPushToTalkWindow()
        {
            lock (_recLock)
            {
                if (_recognizer == null || _listening || _micMode != MicrophoneMode.PushToTalk) return _listening;
                try
                {
                    _recognizer.InitialSilenceTimeout = TimeSpan.FromSeconds(6);
                    _recognizer.BabbleTimeout = TimeSpan.FromSeconds(5);
                    _recognizer.RecognizeAsync(RecognizeMode.Single);
                    _listening = true;
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
                {
                    return false;
                }
            }
            RaiseListening(true);
            return true;
        }

        private bool StartContinuous()
        {
            lock (_recLock)
            {
                if (_recognizer == null || _listening || _micMode != MicrophoneMode.AlwaysListening) return _listening;
                try
                {
                    _recognizer.InitialSilenceTimeout = TimeSpan.Zero;
                    _recognizer.BabbleTimeout = TimeSpan.Zero;
                    _recognizer.RecognizeAsync(RecognizeMode.Multiple);
                    _listening = true;
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
                {
                    return false;
                }
            }
            RaiseListening(true);
            return true;
        }

        private void CancelListening(SpeechRecognitionEngine? engine)
        {
            if (engine == null) return;
            lock (_recLock) _stopRequested = true;
            try { engine.RecognizeAsyncCancel(); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
        }

        private void RaiseListening(bool on)
        {
            Action<bool>? handler = ListeningChanged;
            if (handler != null) System.Threading.ThreadPool.QueueUserWorkItem(_ => handler(on));
        }

        private bool EnsureRecognizer(out string? error)
        {
            lock (_recLock)
            {
                error = null;
                if (_disposed)
                {
                    error = "Speech service is closed.";
                    return false;
                }
                if (_recognizer != null) return true;

                SpeechRecognitionEngine? engine = null;
                try
                {
                    RecognizerInfo? info = PickRecognizer();
                    if (info == null)
                    {
                        error = "No Windows speech recognizer is installed.";
                        return false;
                    }

                    engine = new SpeechRecognitionEngine(info);
                    engine.LoadGrammar(VoiceGrammar.Build(info.Culture));
                    engine.SetInputToDefaultAudioDevice();
                    engine.SpeechRecognized += OnSpeechRecognized;
                    engine.RecognizeCompleted += OnRecognizeCompleted;

                    _recognizer = engine;
                    engine = null;
                    return true;
                }
                catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException or ArgumentException or
                                               System.Runtime.InteropServices.COMException or UnauthorizedAccessException or
                                               FormatException)
                {
                    error = "No microphone or speech recognizer is available.";
                    return false;
                }
                finally
                {
                    if (engine != null)
                    {
                        engine.SpeechRecognized -= OnSpeechRecognized;
                        engine.RecognizeCompleted -= OnRecognizeCompleted;
                        engine.Dispose();
                    }
                }
            }
        }

        /// <summary>Releases the microphone and the recognizer.</summary>
        public void StopRecognition()
        {
            SpeechRecognitionEngine? engine;
            bool wasListening;
            lock (_recLock)
            {
                engine = _recognizer;
                _recognizer = null;
                wasListening = _listening;
                _listening = false;
                _micMode = MicrophoneMode.Off;
                _listenAfterSpeech = false;
            }
            if (engine == null) return;

            engine.SpeechRecognized -= OnSpeechRecognized;
            engine.RecognizeCompleted -= OnRecognizeCompleted;
            try { engine.RecognizeAsyncCancel(); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
            engine.Dispose();
            if (wasListening) RaiseListening(false);
        }

        /// <summary>Number of installed offline Windows speech recognizers (0 if the speech platform is missing).</summary>
        public static int InstalledRecognizerCount()
        {
            try { return SpeechRecognitionEngine.InstalledRecognizers().Count; }
            catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException or System.Runtime.InteropServices.COMException) { return 0; }
        }

        private static RecognizerInfo? PickRecognizer()
        {
            IReadOnlyList<RecognizerInfo> all = SpeechRecognitionEngine.InstalledRecognizers();
            if (all.Count == 0) return null;
            CultureInfo ui = CultureInfo.CurrentUICulture;
            return all.FirstOrDefault(r => r.Culture.Name.Equals(ui.Name, StringComparison.OrdinalIgnoreCase) && r.Culture.TwoLetterISOLanguageName == "en")
                   ?? all.FirstOrDefault(r => r.Culture.Name.Equals("en-US", StringComparison.OrdinalIgnoreCase))
                   ?? all.FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == "en")
                   ?? all[0];
        }

        private void OnSpeechRecognized(object? sender, SpeechRecognizedEventArgs e)
        {
            if (e.Result == null || e.Result.Confidence < MinimumConfidence) return;
            VoiceCommand? command = VoiceGrammar.Parse(e.Result.Text);
            if (command == null) return;

            MicrophoneMode mode;
            lock (_recLock) mode = _micMode;
            if (mode == MicrophoneMode.AlwaysListening && command.Action != VoiceAction.Stop)
            {
                // Never act on CursorSight's own voice: ignore anything that started while it was speaking.
                DateTime heardAt = e.Result.Audio?.StartTime ?? DateTime.Now;
                bool overlapsSpeech = IsSpeaking ||
                                      (heardAt >= _speechStart.AddMilliseconds(-200) && heardAt <= _speechEnd.AddMilliseconds(400));
                if (overlapsSpeech) return;
            }
            CommandRecognized?.Invoke(command);
        }

        private void OnRecognizeCompleted(object? sender, RecognizeCompletedEventArgs e)
        {
            bool wasActive, stopRequested, failed;
            lock (_recLock)
            {
                wasActive = ReferenceEquals(sender, _recognizer);
                if (!wasActive) return;
                stopRequested = _stopRequested;
                _stopRequested = false;
                _listening = false;
                // A single push-to-talk window ends normally after one phrase or a timeout. Anything else that ends
                // recognition without being asked to (an error, or the microphone stream closing) means the microphone is gone.
                failed = e.Error != null || e.InputStreamEnded ||
                         (!stopRequested && !e.Cancelled && _micMode == MicrophoneMode.AlwaysListening);
            }
            RaiseListening(false);
            if (!failed) return;

            // Never dispose the engine from inside its own event callback.
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                StopRecognition();
                RecognitionFailed?.Invoke("Microphone voice control is unavailable.");
            });
        }

        public void Dispose()
        {
            if (_disposed) return;
            StopRecognition();
            lock (_ttsLock)
            {
                _disposed = true;
                if (_synth != null)
                {
                    _synth.SpeakCompleted -= OnSpeakCompleted;
                    _synth.SpeakStarted -= OnSpeakStarted;
                    try { _synth.SpeakAsyncCancelAll(); }
                    catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
                    _synth.Dispose();
                    _synth = null;
                }
            }
        }
    }

    /// <summary>What a recognized voice command asks CursorSight to do.</summary>
    public enum VoiceAction
    {
        Key,
        MoveGrid,
        MovePixels,
        MovePercent,
        GoTo,
        Screen,
        WhatsHere,
        WhereAmI,
        ReadHere,
        Describe,
        Click,
        DoubleClick,
        RightClick,
        Repeat,
        Spell,
        Stop,
        CloseWindow,
        ExitApp,
        WhatCanISay,
        ToggleRulers,
        Pause,
        Resume,
        OpenMenu,
        SetUpVision,
        Yes,
        No
    }

    /// <summary>
    /// A parsed voice command. <see cref="Key"/> names a key ("tab", "shift tab", "escape"...); <see cref="Count"/> repeats it.
    /// <see cref="DirX"/> and <see cref="DirY"/> are -1, 0 or 1 (Y is up-positive, like the rulers); <see cref="Amount"/> is
    /// pixels or percent; <see cref="X"/> and <see cref="Y"/> are target percentages; <see cref="Target"/> names a screen.
    /// </summary>
    public sealed record VoiceCommand(VoiceAction Action, string Key = "", int Count = 1, int DirX = 0, int DirY = 0,
        int Amount = 0, int X = 0, int Y = 0, string Target = "", string Phrase = "");

    /// <summary>
    /// The offline voice grammar, built from three patterns plus a few fixed words, and the parser that turns recognized
    /// text back into a <see cref="VoiceCommand"/>. Pointer moves always say "move" or a unit (pixels, percent); key names
    /// never do, so "left" presses the arrow key and "three pixels left" moves the pointer.
    /// </summary>
    public static class VoiceGrammar
    {
        private static readonly string[] Ones =
        {
            "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve",
            "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"
        };

        private static readonly string[] Tens = { "", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety" };

        /// <summary>Spoken key name â†’ key id understood by ScreenCaptureService.KeyCodes.</summary>
        public static readonly IReadOnlyDictionary<string, string> KeyPhrases = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["tab"] = "tab",
            ["shift tab"] = "shift tab",
            ["enter"] = "enter",
            ["escape"] = "escape",
            ["esc"] = "escape",
            ["exit"] = "escape",
            ["cancel"] = "escape",
            ["space"] = "space",
            ["up"] = "up",
            ["down"] = "down",
            ["left"] = "left",
            ["right"] = "right",
            ["up arrow"] = "up",
            ["down arrow"] = "down",
            ["left arrow"] = "left",
            ["right arrow"] = "right",
            ["home"] = "home",
            ["end"] = "end",
            ["page up"] = "page up",
            ["page down"] = "page down",
            ["backspace"] = "backspace",
            ["delete"] = "delete"
        };

        /// <summary>Fixed phrases â†’ action.</summary>
        public static readonly IReadOnlyDictionary<string, VoiceAction> Words = new Dictionary<string, VoiceAction>(StringComparer.Ordinal)
        {
            ["what's here"] = VoiceAction.WhatsHere,
            ["what is here"] = VoiceAction.WhatsHere,
            ["where am i"] = VoiceAction.WhereAmI,
            ["read here"] = VoiceAction.ReadHere,
            ["describe this"] = VoiceAction.Describe,
            ["click"] = VoiceAction.Click,
            ["click here"] = VoiceAction.Click,
            ["double click"] = VoiceAction.DoubleClick,
            ["right click"] = VoiceAction.RightClick,
            ["repeat"] = VoiceAction.Repeat,
            ["repeat that"] = VoiceAction.Repeat,
            ["say again"] = VoiceAction.Repeat,
            ["spell that"] = VoiceAction.Spell,
            ["spell it"] = VoiceAction.Spell,
            ["stop"] = VoiceAction.Stop,
            ["stop speaking"] = VoiceAction.Stop,
            ["close window"] = VoiceAction.CloseWindow,
            ["exit cursor sight"] = VoiceAction.ExitApp,
            ["quit cursor sight"] = VoiceAction.ExitApp,
            ["close cursor sight"] = VoiceAction.ExitApp,
            ["what can i say"] = VoiceAction.WhatCanISay,
            ["toggle rulers"] = VoiceAction.ToggleRulers,
            ["pause tracking"] = VoiceAction.Pause,
            ["resume tracking"] = VoiceAction.Resume,
            ["open menu"] = VoiceAction.OpenMenu,
            ["set up vision"] = VoiceAction.SetUpVision,
            ["yes"] = VoiceAction.Yes,
            ["no"] = VoiceAction.No
        };

        private static readonly string[] Directions = { "left", "right", "up", "down" };

        private static readonly Dictionary<string, (int X, int Y)> Places = new(StringComparer.Ordinal)
        {
            ["center"] = (50, 50),
            ["top left"] = (3, 97),
            ["top right"] = (97, 97),
            ["bottom left"] = (3, 3),
            ["bottom right"] = (97, 3)
        };

        private static readonly string[] ScreenPhrases =
        {
            "next screen", "previous screen", "left screen", "middle screen", "right screen", "top screen", "bottom screen",
            "main screen", "screen one", "screen two", "screen three", "screen four", "screen five", "screen six"
        };

        private static readonly int[] PixelAmounts = Enumerable.Range(1, 100).Concat(new[] { 150, 200, 250, 300, 400, 500 }).ToArray();

        private static readonly Dictionary<string, int> NumberLookup = BuildNumberLookup();

        /// <summary>English words for 0-999, e.g. 21 â†’ "twenty one", 150 â†’ "one hundred fifty".</summary>
        public static string NumberWords(int n)
        {
            if (n < 20) return Ones[n];
            if (n < 100) return Tens[n / 10] + (n % 10 > 0 ? " " + Ones[n % 10] : string.Empty);
            int rest = n % 100;
            return Ones[n / 100] + " hundred" + (rest > 0 ? " " + NumberWords(rest) : string.Empty);
        }

        private static IEnumerable<string> NumberForms(int n)
        {
            yield return NumberWords(n);
            if (n > 100 && n % 100 != 0) yield return Ones[n / 100] + " hundred and " + NumberWords(n % 100);
        }

        private static Dictionary<string, int> BuildNumberLookup()
        {
            var map = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int n = 0; n <= 500; n++)
            {
                foreach (string form in NumberForms(n)) map[form] = n;
            }
            return map;
        }

        private static Choices Numbers(IEnumerable<int> values) => new(values.SelectMany(NumberForms).Distinct().ToArray());

        private static GrammarBuilder Optional(GrammarBuilder inner)
        {
            var g = new GrammarBuilder();
            g.Append(inner, 0, 1);
            return g;
        }

        private static GrammarBuilder Seq(params object[] parts)
        {
            var g = new GrammarBuilder();
            foreach (object part in parts)
            {
                switch (part)
                {
                    case string text: g.Append(text); break;
                    case Choices choices: g.Append(choices); break;
                    case GrammarBuilder builder: g.Append(builder); break;
                }
            }
            return g;
        }

        /// <summary>Builds the complete command grammar for the recognizer's culture.</summary>
        public static Grammar Build(CultureInfo culture)
        {
            var keys = new Choices(KeyPhrases.Keys.ToArray());
            var repeat = new Choices(
                new GrammarBuilder("once"),
                new GrammarBuilder("twice"),
                Seq(Numbers(Enumerable.Range(2, 19)), "times"));
            var direction = new Choices(Directions);
            var pixelUnit = new Choices("pixel", "pixels");
            var pixels = Numbers(PixelAmounts);
            var percents = Numbers(Enumerable.Range(1, 100));
            var coordinate = Numbers(Enumerable.Range(0, 101));

            var all = new Choices(
                Seq(Optional(new GrammarBuilder("press")), keys, Optional(new GrammarBuilder(repeat))),
                Seq("move", direction),
                Seq("move", direction, pixels, pixelUnit),
                Seq(pixels, pixelUnit, direction),
                Seq("move", direction, percents, "percent"),
                Seq(percents, "percent", direction),
                Seq("go to", new Choices(Places.Keys.ToArray())),
                new GrammarBuilder("center screen"),
                Seq("go to x", coordinate, "y", coordinate),
                Seq(Optional(new GrammarBuilder("go to")), new Choices(ScreenPhrases)),
                new GrammarBuilder(new Choices(Words.Keys.ToArray())));

            var root = new GrammarBuilder(all) { Culture = culture };
            return new Grammar(root) { Name = "CursorSightCommands" };
        }

        /// <summary>Turns recognized text into a command, or null if it is not a CursorSight command.</summary>
        public static VoiceCommand? Parse(string? recognized)
        {
            string t = string.Join(' ', (recognized ?? string.Empty).ToLowerInvariant()
                .Split(new[] { ' ', '\t', ',', '.' }, StringSplitOptions.RemoveEmptyEntries));
            if (t.Length == 0) return null;

            if (Words.TryGetValue(t, out VoiceAction word)) return new VoiceCommand(word, Phrase: t);
            if (t == "center screen") return new VoiceCommand(VoiceAction.GoTo, X: 50, Y: 50, Phrase: t);

            if (t.StartsWith("go to ", StringComparison.Ordinal))
            {
                string rest = t[6..];
                if (Places.TryGetValue(rest, out (int X, int Y) place)) return new VoiceCommand(VoiceAction.GoTo, X: place.X, Y: place.Y, Phrase: t);
                if (rest.StartsWith("x ", StringComparison.Ordinal))
                {
                    int yAt = rest.IndexOf(" y ", StringComparison.Ordinal);
                    if (yAt > 0 && NumberLookup.TryGetValue(rest[2..yAt], out int x) && NumberLookup.TryGetValue(rest[(yAt + 3)..], out int y) &&
                        x <= 100 && y <= 100)
                    {
                        return new VoiceCommand(VoiceAction.GoTo, X: x, Y: y, Phrase: t);
                    }
                    return null;
                }
                t = rest;
            }
            if (Array.IndexOf(ScreenPhrases, t) >= 0) return new VoiceCommand(VoiceAction.Screen, Target: t, Phrase: t);

            if (t.StartsWith("move ", StringComparison.Ordinal))
            {
                string[] parts = t[5..].Split(' ', 2);
                if (!TryDirection(parts[0], out int dx, out int dy)) return null;
                if (parts.Length == 1) return new VoiceCommand(VoiceAction.MoveGrid, DirX: dx, DirY: dy, Phrase: t);
                return ParseAmount(parts[1], dx, dy, t);
            }
            foreach (string dir in Directions)
            {
                if (t.EndsWith(" " + dir, StringComparison.Ordinal) && (t.Contains(" pixel", StringComparison.Ordinal) || t.Contains(" percent", StringComparison.Ordinal)))
                {
                    TryDirection(dir, out int dx, out int dy);
                    return ParseAmount(t[..^(dir.Length + 1)], dx, dy, t);
                }
            }

            string k = t.StartsWith("press ", StringComparison.Ordinal) ? t[6..] : t;
            foreach (string phrase in KeyPhrases.Keys.OrderByDescending(p => p.Length))
            {
                if (k != phrase && !k.StartsWith(phrase + " ", StringComparison.Ordinal)) continue;
                string tail = k[phrase.Length..].Trim();
                int count = tail switch
                {
                    "" or "once" => 1,
                    "twice" => 2,
                    _ when tail.EndsWith(" times", StringComparison.Ordinal) && NumberLookup.TryGetValue(tail[..^6], out int n) && n is >= 1 and <= 20 => n,
                    _ => -1
                };
                if (count < 1) return null;
                return new VoiceCommand(VoiceAction.Key, Key: KeyPhrases[phrase], Count: count, Phrase: t);
            }
            return null;
        }

        private static VoiceCommand? ParseAmount(string amountText, int dx, int dy, string phrase)
        {
            foreach ((string unit, VoiceAction action, int max) in new[] { (" pixels", VoiceAction.MovePixels, 500), (" pixel", VoiceAction.MovePixels, 500), (" percent", VoiceAction.MovePercent, 100) })
            {
                if (!amountText.EndsWith(unit, StringComparison.Ordinal)) continue;
                if (NumberLookup.TryGetValue(amountText[..^unit.Length], out int n) && n >= 1 && n <= max)
                {
                    return new VoiceCommand(action, DirX: dx, DirY: dy, Amount: n, Phrase: phrase);
                }
                return null;
            }
            return null;
        }

        private static bool TryDirection(string word, out int dx, out int dy)
        {
            (dx, dy) = word switch
            {
                "left" => (-1, 0),
                "right" => (1, 0),
                "up" => (0, 1),
                "down" => (0, -1),
                _ => (0, 0)
            };
            return dx != 0 || dy != 0;
        }
    }
}

