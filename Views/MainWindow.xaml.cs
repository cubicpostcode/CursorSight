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
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using CursorSight.Models;
using CursorSight.Services;

namespace CursorSight.Views
{
    /// <summary>
    /// Menu-driven control window. Also hosts the tracking loop, dwell logic, voice command handling and all
    /// user-facing announcements, so every feature is reachable from the menu bar, tray menu and voice.
    /// </summary>
    public partial class MainWindow : Window
    {
        private enum Trigger
        {
            Dwell,
            DwellRecheck,
            Explicit,
            ReadText,
            ExplicitDescribe,
            AutoDescribe,
            WhatsHere,
            WhereAmI,
            PixelMove
        }

        private const int HotKeyTalk = 1;
        private const int HotKeyWhatsHere = 2;
        private const int HotKeyPause = 3;

        /// <summary>Square (in pixels) sent to vision AI: a little more context than the OCR box, still fast to process.</summary>
        private const int DescribeBoxPx = 448;

        public static readonly RoutedUICommand PauseCommand = new("Pause / Resume Tracking", nameof(PauseCommand), typeof(MainWindow),
            new InputGestureCollection { new KeyGesture(Key.P, ModifierKeys.Control) });

        public static readonly RoutedUICommand DescribeCommand = new("Describe Under Cursor Now", nameof(DescribeCommand), typeof(MainWindow),
            new InputGestureCollection { new KeyGesture(Key.D, ModifierKeys.Control) });

        public static readonly RoutedUICommand SpeakPositionCommand = new("Speak Current Position Now", nameof(SpeakPositionCommand), typeof(MainWindow),
            new InputGestureCollection { new KeyGesture(Key.Space, ModifierKeys.Control) });

        private const string OllamaDownloadUrl = "https://ollama.com/download";
        private const string OfflineMessage = "Local vision AI is not running.";
        private const string MicUnavailableMessage = "Microphone voice control is unavailable.";

        private readonly AppSettings _settings;
        private readonly ScreenCaptureService _capture = new();
        private readonly OllamaVisionService _ollama;
        private readonly CursorInspectorService _inspector;
        private readonly SpeechService _speech;
        private readonly AudioCueService _audio = new();
        private readonly OverlayWindow _overlay = new();
        private readonly CancellationTokenSource _lifetimeCts = new();
        private readonly object _inspectLock = new();
        private readonly object _programmaticLock = new();
        private readonly List<(MenuItem Item, Func<bool> Get, Action<bool> Set)> _toggles = new();

        private CancellationTokenSource? _inspectCts;
        private Task? _trackingTask;
        private CursorSnapshot? _programmaticMove;
        private CursorSnapshot _pendingUiSnapshot;
        private int _uiUpdatePending;
        private volatile bool _paused;
        private volatile string _lastSpokenResult = string.Empty;

        // The last vision description, its window and time, so the next one can build on it instead of repeating.
        private string _lastDescription = string.Empty;
        private string _lastDescriptionWindow = string.Empty;
        private DateTime _lastDescriptionAt = DateTime.MinValue;
        private SettingsWindow? _settingsWindow;
        private bool _pullInProgress;
        private bool _cleanedUp;
        private readonly List<string> _hotKeyProblems = new();
        private string _hotKeyNote = string.Empty;

        /// <summary>The talk shortcut in words: Control+Alt+Space, or Control+Alt+Backspace when another app already uses Space.</summary>
        public string TalkKey { get; private set; } = "Control+Alt+Space";

        /// <summary>The talk shortcut as shown in menus, for example "Ctrl+Alt+Space".</summary>
        public string TalkKeyShort => TalkKey.Replace("Control", "Ctrl", StringComparison.Ordinal);
        private readonly object _busyLock = new();
        private HwndSource? _hwndSource;
        private bool _rawMouseOn;
        private int _wrapPush;
        private long _lastWhatsHereTick;
        private long _suppressCrossCueUntil;
        private volatile string? _pendingScreenName;
        private volatile string _lastHeard = string.Empty;
        private Action? _pendingConfirm;
        private DateTime _pendingConfirmUntil;
        private MicrophoneMode _appliedMic = MicrophoneMode.Off;
        private bool _setupRunning;
        private Timer? _busyTimer;
        private CancellationTokenSource? _explicitDescribeCts;

        public MainWindow(AppSettings settings)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            InitializeComponent();
            FontFamily = App.UiFont;

            _ollama = new OllamaVisionService(() => _settings.OllamaEndpoint, () => _settings.OllamaModel);
            _inspector = new CursorInspectorService(_capture, _ollama, () => _settings, () => _overlay.Handle);
            _speech = new SpeechService();
            _speech.CommandRecognized += OnVoiceCommand;
            _speech.RecognitionFailed += OnRecognitionFailed;
            _speech.ListeningChanged += OnListeningChanged;

            _toggles.Add((ShowRulersItem, () => _settings.ShowRulers, v => _settings.ShowRulers = v));
            _toggles.Add((ShowCrosshairItem, () => _settings.ShowCrosshair, v => _settings.ShowCrosshair = v));
            _toggles.Add((AudioTicksItem, () => _settings.AudioTicks, v => _settings.AudioTicks = v));
            _toggles.Add((UiaItem, () => _settings.EnableUia, v => _settings.EnableUia = v));
            _toggles.Add((OcrItem, () => _settings.EnableOcr, v => _settings.EnableOcr = v));
            _toggles.Add((ColorItem, () => _settings.EnableColorFallback, v => _settings.EnableColorFallback = v));
            _toggles.Add((OllamaItem, () => _settings.EnableOllama, v => _settings.EnableOllama = v));
            _toggles.Add((SpeechItem, () => _settings.EnableSpeech, v => _settings.EnableSpeech = v));
            _toggles.Add((PitchItem, () => _settings.PitchMapYAxis, v => _settings.PitchMapYAxis = v));

            CommandBindings.Add(new CommandBinding(PauseCommand, (_, _) => TogglePause()));
            CommandBindings.Add(new CommandBinding(DescribeCommand, (_, _) => DescribeNow()));
            CommandBindings.Add(new CommandBinding(SpeakPositionCommand, (_, _) => SpeakPositionNow()));
            CommandBindings.Add(new CommandBinding(ApplicationCommands.Help, (_, _) => ShowQuickStart()));

            SourceInitialized += OnSourceInitialized;
            Loaded += OnLoaded;
            Closed += OnClosed;
            KeyDown += OnWindowKeyDown;
        }

        public AppSettings Settings => _settings;
        public SpeechService Speech => _speech;
        public OllamaVisionService Ollama => _ollama;
        public bool IsPaused => _paused;

        // ================================================================== lifecycle

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _speech.ApplySettings(_settings);
            _overlay.ApplySettings(_settings);
            if (_capture.GetSnapshot() is CursorSnapshot snap)
            {
                _overlay.UpdateCursor(snap);
                PositionText.Text = FormatPosition(snap);
            }

            if (_settings.Microphone != MicrophoneMode.Off && !ApplyMicrophone(announce: false))
            {
                // Saved setting but no microphone on this PC: turned off quietly; the status line explains.
                SettingsManager.Save(_settings);
            }

            SyncMenu();
            UpdateStatus();
            _trackingTask = Task.Run(() => TrackingLoopAsync(_lifetimeCts.Token));
            // With a screen reader running, it already announces the window; a second voice would talk over it.
            if (!ScreenCaptureService.IsScreenReaderRunning()) _speech.Speak("CursorSight ready.");
            MainMenu.Focus();
            if (_settings.EnableOllama) _ = WarmUpQuietlyAsync(TimeSpan.FromSeconds(5));
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            _hwndSource = HwndSource.FromHwnd(hwnd);
            _hwndSource?.AddHook(WndProc);
            RegisterHotKeys(hwnd);
            SyncRawMouse();
        }

        /// <summary>
        /// System-wide shortcuts, so CursorSight works while you are in any app. Control+Alt with Space, Enter and Escape are not
        /// used by NVDA, JAWS or Narrator by default. If another app already owns one, it is listed in Feature Status.
        /// </summary>
        private void RegisterHotKeys(IntPtr hwnd)
        {
            _hotKeyProblems.Clear();
            _hotKeyNote = string.Empty;
            uint mods = ScreenCaptureService.ModControl | ScreenCaptureService.ModAlt;
            // Talk: Space first; some apps (quick-launch and assistant apps) already own Control+Alt+Space, so fall back to
            // Backspace, which also types no character on any keyboard layout and has no meaning in Remote Desktop.
            if (ScreenCaptureService.RegisterGlobalHotKey(hwnd, HotKeyTalk, mods, 0x20))
            {
                TalkKey = "Control+Alt+Space";
            }
            else if (ScreenCaptureService.RegisterGlobalHotKey(hwnd, HotKeyTalk, mods, 0x08))
            {
                TalkKey = "Control+Alt+Backspace";
                _hotKeyNote = "Another app already uses Control+Alt+Space, so the talk shortcut on this PC is Control+Alt+Backspace.";
            }
            else
            {
                _hotKeyProblems.Add("Control+Alt+Space and Control+Alt+Backspace (talk)");
            }
            PushToTalkItem.Header = $"_Push to Talk ({TalkKeyShort})";
            PushToTalkItem.SetValue(AutomationProperties.NameProperty, $"Push to talk, {TalkKey}");
            TalkNowItem.InputGestureText = TalkKeyShort;
            if (!ScreenCaptureService.RegisterGlobalHotKey(hwnd, HotKeyWhatsHere, mods, 0x0D)) _hotKeyProblems.Add("Control+Alt+Enter (what's here)");
            if (!ScreenCaptureService.RegisterGlobalHotKey(hwnd, HotKeyPause, mods, 0x1B)) _hotKeyProblems.Add("Control+Alt+Escape (pause)");
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == ScreenCaptureService.WmHotKey)
            {
                handled = true;
                OnGlobalHotKey(wParam.ToInt32());
            }
            else if (msg == ScreenCaptureService.WmInput && _rawMouseOn)
            {
                // Not marked handled: Windows must still run its default processing for WM_INPUT.
                HandleRawMouse(lParam);
            }
            return IntPtr.Zero;
        }

        private void OnGlobalHotKey(int id)
        {
            if (_cleanedUp) return;
            try
            {
                switch (id)
                {
                    case HotKeyTalk:
                        TalkNow();
                        break;
                    case HotKeyWhatsHere:
                        long now = Environment.TickCount64;
                        bool second = now - _lastWhatsHereTick < 500;
                        _lastWhatsHereTick = second ? 0 : now;
                        if (second) SpeakPositionNow();
                        else WhatsHereNow();
                        break;
                    case HotKeyPause:
                        TogglePause();
                        break;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                App.LogError(ex);
            }
        }

        /// <summary>The talk shortcut (Control+Alt+Space, or the fallback): listen for one command, or mute/unmute in always-listening mode.</summary>
        public void TalkNow()
        {
            if (_settings.Microphone == MicrophoneMode.Off)
            {
                AnnounceMessage("The microphone is off. Open the Voice menu, choose Microphone, then Push to Talk.");
                return;
            }
            if (!_speech.IsRecognitionRunning && !ApplyMicrophone(announce: true)) return;
            CancelInspection();
            bool listening = _speech.ToggleListening();
            if (!listening && _settings.Microphone == MicrophoneMode.AlwaysListening) _speech.Speak("Microphone muted.");
            UpdateStatus();
        }

        private int CueVolume => _settings.TickVolume == 0 ? 0 : Math.Max(25, _settings.TickVolume);

        private int ListenCueVolume => Math.Max(30, _settings.TickVolume);

        private void OnListeningChanged(bool on)
        {
            _audio.PlayCue(on ? CueKind.ListenStart : CueKind.ListenStop, ListenCueVolume);
            if (Dispatcher.HasShutdownStarted) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (!_cleanedUp) UpdateStatus();
            });
        }

        // ================================================================== edge wrap (Raw Input)

        private void SyncRawMouse()
        {
            if (_hwndSource == null) return;
            bool want = _settings.EdgeWrap != EdgeWrapMode.Off;
            _wrapPush = 0;
            if (want == _rawMouseOn) return;
            bool ok = ScreenCaptureService.SetRawMouseInput(_hwndSource.Handle, want);
            _rawMouseOn = want && ok;
        }

        /// <summary>
        /// Wraps the pointer to the opposite side of the desktop when it is pushed past an outer edge. Only outer edges wrap;
        /// moving between screens is untouched. Never wraps while a mouse button is held, so drags are safe.
        /// </summary>
        private void HandleRawMouse(IntPtr lParam)
        {
            if (_paused || !ScreenCaptureService.TryReadRawMouseMove(lParam, out int dx, out int dy)) return;
            if (ScreenCaptureService.IsMouseButtonDown())
            {
                _wrapPush = 0;
                return;
            }
            bool allEdges = _settings.EdgeWrap == EdgeWrapMode.AllEdges;
            bool horizontal = Math.Abs(dx) >= Math.Abs(dy);
            if (!horizontal && !allEdges) return;
            if (_capture.GetSnapshot() is not CursorSnapshot snap) return;

            int pushX = horizontal ? Math.Sign(dx) : 0;
            int pushY = horizontal ? 0 : Math.Sign(dy);
            bool atEdge = pushX < 0 ? snap.X <= snap.MonitorLeft
                : pushX > 0 ? snap.X >= snap.MonitorLeft + snap.MonitorWidth - 1
                : pushY < 0 ? snap.Y <= snap.MonitorTop
                : snap.Y >= snap.MonitorTop + snap.MonitorHeight - 1;
            if (!atEdge)
            {
                _wrapPush = 0;
                return;
            }
            if (ScreenCaptureService.EdgeWrapTarget(ScreenCaptureService.GetScreens(), snap, pushX, pushY, allEdges) is not (int X, int Y) target)
            {
                _wrapPush = 0;
                return;
            }
            _wrapPush += Math.Abs(horizontal ? dx : dy);
            if (_wrapPush < 12) return;
            _wrapPush = 0;

            Interlocked.Exchange(ref _suppressCrossCueUntil, Environment.TickCount64 + 400);
            if (ScreenCaptureService.MoveCursorToPoint(target.X, target.Y) is CursorSnapshot moved)
            {
                _audio.PlayCue(CueKind.Wrap, CueVolume);
                if (!moved.IsSameMonitor(snap))
                {
                    string name = ScreenName(moved);
                    if (name.Length > 0) _pendingScreenName = name;
                }
            }
        }

        // ================================================================== screens

        /// <summary>The spoken name of the screen holding the snapshot, or empty when there is only one screen.</summary>
        private static string ScreenName(in CursorSnapshot snap)
        {
            IReadOnlyList<ScreenInfo> screens = ScreenCaptureService.GetScreens();
            return screens.Count > 1 && ScreenCaptureService.ScreenOf(screens, snap) is ScreenInfo s ? s.Name : string.Empty;
        }

        private static string Capitalize(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];


        private void OnClosed(object? sender, EventArgs e)
        {
            Cleanup();
            Application.Current?.Shutdown();
        }

        /// <summary>Stops background work and releases every native resource. Safe to call more than once.</summary>
        public void Cleanup()
        {
            if (_cleanedUp) return;
            _cleanedUp = true;

            _lifetimeCts.Cancel();
            CancelInspection();
            try { _trackingTask?.Wait(TimeSpan.FromSeconds(1)); }
            catch (AggregateException) { }

            _speech.CommandRecognized -= OnVoiceCommand;
            _speech.RecognitionFailed -= OnRecognitionFailed;
            _speech.ListeningChanged -= OnListeningChanged;
            StopBusy();
            if (_hwndSource != null)
            {
                IntPtr hwnd = _hwndSource.Handle;
                ScreenCaptureService.UnregisterGlobalHotKey(hwnd, HotKeyTalk);
                ScreenCaptureService.UnregisterGlobalHotKey(hwnd, HotKeyWhatsHere);
                ScreenCaptureService.UnregisterGlobalHotKey(hwnd, HotKeyPause);
                if (_rawMouseOn) ScreenCaptureService.SetRawMouseInput(hwnd, false);
                _rawMouseOn = false;
                _hwndSource.RemoveHook(WndProc);
                _hwndSource = null;
            }
            _settingsWindow?.Close();
            _overlay.Close();
            _speech.Dispose();
            _audio.Dispose();
            _inspector.Dispose();
            _lifetimeCts.Dispose();
        }

        private void OnWindowKeyDown(object sender, KeyEventArgs e)
        {
            // Bubbling handler: open menus consume Esc first, so Esc only stops speech otherwise.
            if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
            {
                _speech.Stop();
                e.Handled = true;
            }
        }

        // ================================================================== tracking loop

        private async Task TrackingLoopAsync(CancellationToken ct)
        {
            CursorSnapshot? last = null;
            CursorSnapshot? lastInspectedPos = null;
            byte[]? lastInspectedHash = null;
            DateTime lastMove = DateTime.UtcNow;
            DateTime lastRecheck = DateTime.MinValue;
            bool dwellFired = true;
            bool longDwellFired = true;
            int lastStep = 0, lastCellX = -1, lastCellY = -1;

            while (!ct.IsCancellationRequested)
            {
                AppSettings s = _settings;
                try
                {
                    await Task.Delay(s.PollIntervalMs, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                if (_paused) continue;

                try
                {
                    if (_capture.GetSnapshot() is not CursorSnapshot snap) continue;
                    DateTime now = DateTime.UtcNow;
                    int step = s.GridStepPercent;
                    int cellX = snap.XPercent / step, cellY = snap.YPercent / step;

                    bool programmatic = ConsumeProgrammaticMove(snap);
                    bool changed = last is not CursorSnapshot l || l.X != snap.X || l.Y != snap.Y || !l.IsSameMonitor(snap);

                    if (changed)
                    {
                        bool crossed = last is CursorSnapshot previous && !previous.IsSameMonitor(snap);
                        last = snap;
                        PostCursorToUi(snap);
                        if (crossed && !programmatic)
                        {
                            if (Environment.TickCount64 > Interlocked.Read(ref _suppressCrossCueUntil)) _audio.PlayCue(CueKind.ScreenCross, CueVolume);
                            string name = ScreenName(snap);
                            if (name.Length > 0) _pendingScreenName = name;
                        }
                        if (programmatic)
                        {
                            // Voice moves are already inspected and announced by the command itself.
                            lastInspectedPos = snap;
                            lastCellX = cellX;
                            lastCellY = cellY;
                            lastMove = now;
                            lastRecheck = now;
                            dwellFired = true;
                            longDwellFired = false;
                            continue;
                        }
                        lastMove = now;
                        dwellFired = false;
                        longDwellFired = false;
                    }

                    if (step != lastStep || lastCellX < 0)
                    {
                        lastStep = step;
                        lastCellX = cellX;
                        lastCellY = cellY;
                    }
                    else if (cellX != lastCellX || cellY != lastCellY)
                    {
                        lastCellX = cellX;
                        lastCellY = cellY;
                        if (s.AudioTicks) _audio.PlayTick(snap.XPercent, snap.YPercent, s.TickVolume);
                    }

                    double stillMs = (now - lastMove).TotalMilliseconds;

                    if (!dwellFired && stillMs >= s.DwellMs)
                    {
                        dwellFired = true;
                        lastRecheck = now;
                        ScreenCrop? crop = _capture.CaptureAroundCursor(snap, s.CaptureBoxPx);
                        byte[]? hash = crop != null ? ScreenCaptureService.ComputeHash(crop.Bitmap) : null;
                        bool positionChanged = lastInspectedPos is not CursorSnapshot p ||
                                               Math.Abs(p.X - snap.X) > 2 || Math.Abs(p.Y - snap.Y) > 2;
                        bool pixelsChanged = ScreenCaptureService.DiffPercent(lastInspectedHash, hash) >= s.PixelDiffThreshold;

                        if (positionChanged || pixelsChanged)
                        {
                            lastInspectedPos = snap;
                            lastInspectedHash = hash;
                            StartInspection(snap, crop, InspectMode.Standard, Trigger.Dwell);
                        }
                        else
                        {
                            crop?.Dispose();
                        }
                    }
                    else if (dwellFired && stillMs >= s.DwellMs &&
                             (now - lastRecheck).TotalMilliseconds >= Math.Max(500, s.DwellMs))
                    {
                        // Stationary cursor: re-inspect only when the content under it changes noticeably.
                        lastRecheck = now;
                        ScreenCrop? crop = _capture.CaptureAroundCursor(snap, s.CaptureBoxPx);
                        if (crop != null)
                        {
                            byte[] hash = ScreenCaptureService.ComputeHash(crop.Bitmap);
                            if (ScreenCaptureService.DiffPercent(lastInspectedHash, hash) >= s.PixelDiffThreshold)
                            {
                                lastInspectedHash = hash;
                                lastInspectedPos = snap;
                                StartInspection(snap, crop, InspectMode.Standard, Trigger.DwellRecheck);
                            }
                            else
                            {
                                crop.Dispose();
                            }
                        }
                    }

                    if (!longDwellFired && s.EnableOllama && s.AutoDescribeOnLongDwell && stillMs >= s.LongDwellMs)
                    {
                        longDwellFired = true;
                        StartInspection(snap, null, InspectMode.Describe, Trigger.AutoDescribe);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    App.LogError(ex);
                }
            }
        }

        private void PostCursorToUi(CursorSnapshot snap)
        {
            lock (_programmaticLock) _pendingUiSnapshot = snap;
            if (Interlocked.Exchange(ref _uiUpdatePending, 1) == 1) return;
            if (Dispatcher.HasShutdownStarted) return;

            Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
            {
                Interlocked.Exchange(ref _uiUpdatePending, 0);
                if (_cleanedUp) return;
                CursorSnapshot latest;
                lock (_programmaticLock) latest = _pendingUiSnapshot;
                _overlay.UpdateCursor(latest);
                string text = FormatPosition(latest);
                if (PositionText.Text != text) PositionText.Text = text;
            });
        }

        private void MarkProgrammaticMove(CursorSnapshot snap)
        {
            lock (_programmaticLock) _programmaticMove = snap;
        }

        private bool ConsumeProgrammaticMove(CursorSnapshot snap)
        {
            lock (_programmaticLock)
            {
                if (_programmaticMove is CursorSnapshot p && Math.Abs(p.X - snap.X) <= 1 && Math.Abs(p.Y - snap.Y) <= 1)
                {
                    _programmaticMove = null;
                    return true;
                }
                return false;
            }
        }

        // ================================================================== inspection and announcements

        private void StartInspection(CursorSnapshot snap, ScreenCrop? crop, InspectMode mode, Trigger trigger)
        {
            CancellationTokenSource cts;
            CancellationTokenSource? previous;
            lock (_inspectLock)
            {
                // A description you asked for is never cut off by an automatic re-read because something on screen changed
                // (a dialog closing, an animation). Moving the pointer, or any command, still replaces it.
                bool explicitRunning = _inspectCts != null && ReferenceEquals(_inspectCts, _explicitDescribeCts);
                if (_cleanedUp || (explicitRunning && trigger is Trigger.DwellRecheck or Trigger.AutoDescribe))
                {
                    crop?.Dispose();
                    return;
                }
                previous = _inspectCts;
                cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
                _inspectCts = cts;
                _explicitDescribeCts = trigger == Trigger.ExplicitDescribe ? cts : null;
            }
            TryCancel(previous);
            _ = RunInspectionAsync(snap, crop, mode, trigger, cts);
        }

        private async Task RunInspectionAsync(CursorSnapshot snap, ScreenCrop? crop, InspectMode mode, Trigger trigger, CancellationTokenSource cts)
        {
            CancellationToken ct = cts.Token;
            try
            {
                if (mode == InspectMode.Describe)
                {
                    crop?.Dispose();
                    await DescribeStreamAsync(snap, trigger, ct).ConfigureAwait(false);
                    return;
                }
                using (crop)
                {
                    InspectionResult result = await Task.Run(() => _inspector.InspectAsync(snap, crop, mode, ct), ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    Announce(snap, result.Text, trigger);
                }
            }
            catch (OperationCanceledException)
            {
                // Superseded by newer cursor activity or command.
            }
            catch (OllamaUnavailableException ex)
            {
                if (trigger == Trigger.ExplicitDescribe && !ct.IsCancellationRequested)
                {
                    string message = OllamaErrorMessage(ex);
                    if (IsSetupProblem(ex))
                    {
                        _ = Dispatcher.BeginInvoke(() =>
                        {
                            if (!_cleanedUp) OfferVisionSetup(message);
                        });
                    }
                    else
                    {
                        AnnounceMessage(message);
                    }
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                App.LogError(ex);
                if (trigger is Trigger.Explicit or Trigger.ReadText or Trigger.ExplicitDescribe && !ct.IsCancellationRequested)
                {
                    AnnounceMessage("Could not inspect this location.");
                }
            }
            finally
            {
                lock (_inspectLock)
                {
                    if (ReferenceEquals(_inspectCts, cts)) _inspectCts = null;
                    if (ReferenceEquals(_explicitDescribeCts, cts)) _explicitDescribeCts = null;
                }
                cts.Dispose();
            }
        }

        private static bool IsSetupProblem(OllamaUnavailableException ex) =>
            ex.InnerException is HttpRequestException ||
            ex.Message.StartsWith("Local vision is offline", StringComparison.Ordinal) ||
            ex.Message.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("not installed", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("pull", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Streams a vision description and speaks each sentence as soon as it arrives, with a soft working sound until the
        /// first words, so it never feels stuck. Uses a slightly larger square than OCR for context.
        /// </summary>
        private async Task DescribeStreamAsync(CursorSnapshot snap, Trigger trigger, CancellationToken ct)
        {
            using ScreenCrop? crop = _capture.CaptureAroundCursor(snap, Math.Max(_settings.CaptureBoxPx, DescribeBoxPx));
            if (crop == null)
            {
                if (trigger == Trigger.ExplicitDescribe) AnnounceMessage("Could not capture the screen here.");
                return;
            }

            int spoken = 0;
            if (trigger == Trigger.ExplicitDescribe) StartBusy();
            try
            {
                string window = ScreenCaptureService.ForegroundWindowInfo(out _, out _, out bool ownWindow);
                if (ownWindow) window = string.Empty;
                bool recent = window.Length > 0 && window == _lastDescriptionWindow && DateTime.UtcNow - _lastDescriptionAt < TimeSpan.FromMinutes(2);
                var context = new VisionContext(crop.CursorX, crop.CursorY, window, recent ? _lastDescription : null);

                string text = await _ollama.DescribeStreamingAsync(crop.Bitmap, sentence =>
                {
                    if (ct.IsCancellationRequested) return;
                    if (Interlocked.Increment(ref spoken) == 1) StopBusy();
                    _speech.SpeakQueued(sentence);
                }, ct, context).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();

                if (text.Length > 0)
                {
                    _lastDescription = text;
                    _lastDescriptionWindow = window;
                    _lastDescriptionAt = DateTime.UtcNow;
                    _lastSpokenResult = text;
                    _lastHeard = text;
                }
                else if (trigger == Trigger.ExplicitDescribe)
                {
                    AnnounceMessage("The vision model gave no description. Try again, or move the pointer a little.");
                }
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (!_cleanedUp && text.Length > 0) ResultText.Text = text;
                });
            }
            finally
            {
                StopBusy();
            }
        }

        private void StartBusy()
        {
            lock (_busyLock)
            {
                _busyTimer?.Dispose();
                _busyTimer = new Timer(_ => _audio.PlayCue(CueKind.Working, Math.Max(20, CueVolume)), null, 1500, 1500);
            }
        }

        private void StopBusy()
        {
            lock (_busyLock)
            {
                _busyTimer?.Dispose();
                _busyTimer = null;
            }
        }

        private string OllamaErrorMessage(OllamaUnavailableException ex)

        {
            if (ex.InnerException is HttpRequestException || ex.Message.StartsWith("Local vision is offline", StringComparison.Ordinal))
            {
                return OfflineMessage;
            }
            if (ex.Message.Contains("not found", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("not installed", StringComparison.OrdinalIgnoreCase))
            {
                return $"The vision model {_settings.OllamaModel} is not downloaded yet.";
            }
            return CursorInspectorService.EnsureSentence(ex.Message);
        }

        private void Announce(CursorSnapshot snap, string resultText, Trigger trigger)
        {
            string text = resultText ?? string.Empty;
            AppSettings s = _settings;

            if (trigger is Trigger.DwellRecheck or Trigger.PixelMove && string.Equals(text, _lastSpokenResult, StringComparison.Ordinal)) return;
            if (trigger == Trigger.AutoDescribe && text.Length == 0) return;

            bool includeCoordinates = trigger is Trigger.Dwell or Trigger.DwellRecheck or Trigger.Explicit;
            string? coordinates = trigger == Trigger.WhereAmI
                ? FormatClue(CoordinateClueMode.Both, snap.XPercent, snap.YPercent)
                : includeCoordinates ? FormatClue(s.ClueMode, snap.XPercent, snap.YPercent) : null;

            // Name the screen when asked, or once after the pointer moves onto another screen.
            string screen = trigger == Trigger.WhereAmI ? ScreenName(snap) : string.Empty;
            if (trigger is Trigger.Dwell or Trigger.Explicit or Trigger.PixelMove or Trigger.WhatsHere && _pendingScreenName is string pending)
            {
                screen = pending;
                _pendingScreenName = null;
            }
            if (screen.Length > 0) coordinates = Capitalize(screen) + "." + (coordinates != null ? " " + coordinates : string.Empty);
            if (trigger is Trigger.WhatsHere or Trigger.WhereAmI && text.Length == 0) text = "Nothing identified here.";

            if (text.Length > 0) _lastSpokenResult = text;
            _lastHeard = coordinates != null ? coordinates + " " + text : text;
            _speech.SpeakAnnouncement(coordinates, snap.YPercent, s.PitchMapYAxis, text);

            Dispatcher.BeginInvoke(() =>
            {
                if (_cleanedUp) return;
                ResultText.Text = text.Length > 0 ? text : "(nothing identified)";
            });
        }

        private void AnnounceMessage(string message)
        {
            _lastHeard = message;
            _speech.Speak(message);
            if (Dispatcher.CheckAccess())
            {
                ResultText.Text = message;
            }
            else
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (!_cleanedUp) ResultText.Text = message;
                });
            }
        }

        private void CancelInspection()
        {
            CancellationTokenSource? cts;
            lock (_inspectLock)
            {
                cts = _inspectCts;
                _inspectCts = null;
            }
            TryCancel(cts);
        }

        private static void TryCancel(CancellationTokenSource? cts)
        {
            if (cts == null) return;
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        public static string? FormatClue(CoordinateClueMode mode, int x, int y) => mode switch
        {
            CoordinateClueMode.Both => $"X {x}%, Y {y}%.",
            CoordinateClueMode.XOnly => $"X {x}%.",
            CoordinateClueMode.YOnly => $"Y {y}%.",
            _ => null
        };

        private static string FormatPosition(CursorSnapshot snap) => $"X {snap.XPercent}%, Y {snap.YPercent}%";

        // ================================================================== public actions (menu, tray, voice)

        public void TogglePause() => SetPaused(!_paused);

        public void SetPaused(bool paused)
        {
            _paused = paused;
            if (paused)
            {
                CancelInspection();
                _speech.Speak("Tracking paused.");
            }
            else
            {
                _speech.Speak("Tracking resumed.");
            }
            UpdateStatus();
        }

        /// <summary>"Where am I": screen name (with several screens), X and Y, then what is under the pointer.</summary>
        public void SpeakPositionNow()
        {
            if (_capture.GetSnapshot() is not CursorSnapshot snap) return;
            _speech.Stop();
            StartInspection(snap, null, InspectMode.Standard, Trigger.WhereAmI);
        }

        /// <summary>"What's here": only what is under the pointer, without coordinates.</summary>
        public void WhatsHereNow()
        {
            if (_capture.GetSnapshot() is not CursorSnapshot snap) return;
            _speech.Stop();
            StartInspection(snap, null, InspectMode.Standard, Trigger.WhatsHere);
        }

        public void ReadHere()
        {
            if (_capture.GetSnapshot() is not CursorSnapshot snap) return;
            _speech.Stop();
            StartInspection(snap, null, InspectMode.ReadText, Trigger.ReadText);
        }

        public void DescribeNow()
        {
            if (!_settings.EnableOllama)
            {
                OfferVisionSetup("Vision AI is not set up yet.");
                return;
            }
            if (_capture.GetSnapshot() is not CursorSnapshot snap) return;
            _speech.Speak("Describing.");
            StartInspection(snap, null, InspectMode.Describe, Trigger.ExplicitDescribe);
        }

        public void ToggleRulers()
        {
            _settings.ShowRulers = !_settings.ShowRulers;
            ApplySettings();
            _speech.Speak(_settings.ShowRulers ? "Rulers on." : "Rulers off.");
        }

        /// <summary>Chooses how the microphone is used (Voice menu, tray, Settings), applies it and says what to do next.</summary>
        public void SetMicrophoneMode(MicrophoneMode mode)
        {
            _settings.Microphone = mode;
            if (!ApplyMicrophone(announce: true))
            {
                SettingsManager.Save(_settings);
                SyncMenu();
                UpdateStatus();
                _settingsWindow?.RefreshFromSettings();
                return;
            }
            ApplySettings();
            _speech.Speak(mode switch
            {
                MicrophoneMode.PushToTalk => $"Push to talk. Press {TalkKey}, wait for the rising tone, then say a command, such as what can I say.",
                MicrophoneMode.AlwaysListening => $"Always listening. Best with a headset. Say what can I say to hear the commands. {TalkKey} mutes the microphone.",
                _ => "Microphone off."
            });
        }

        public void ShowFromTray()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            // Briefly toggling Topmost reliably brings the window forward when activated from the tray or by voice.
            Topmost = true;
            Activate();
            Topmost = false;
            Focus();
        }

        public void MinimizeToTray()
        {
            Hide();
            _speech.Speak("CursorSight is in the system tray.");
        }

        public void OpenSettings()
        {
            if (_settingsWindow != null)
            {
                _settingsWindow.Activate();
                return;
            }
            if (!IsVisible) ShowFromTray();
            _settingsWindow = new SettingsWindow(this) { Owner = this };
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }

        public void ExitApplication() => Close();

        /// <summary>Saves and live-applies settings to every service, the overlay and the menu.</summary>
        public void ApplySettings()
        {
            if (_cleanedUp) return;
            _speech.ApplySettings(_settings);
            _overlay.ApplySettings(_settings);

            if (_settings.Microphone != _appliedMic) ApplyMicrophone(announce: true);
            SyncRawMouse();
            SettingsManager.Save(_settings);

            SyncMenu();
            UpdateStatus();
            _settingsWindow?.RefreshFromSettings();
        }

        private bool ApplyMicrophone(bool announce)
        {
            bool ok = _speech.SetMicrophoneMode(_settings.Microphone, out _);
            if (!ok)
            {
                _settings.Microphone = MicrophoneMode.Off;
                _speech.StopRecognition();
                if (announce) AnnounceMessage(MicUnavailableMessage);
            }
            _appliedMic = _settings.Microphone;
            return ok;
        }

        // ================================================================== pointer moves (voice)

        private void MoveTo(CursorSnapshot monitorOf, int xPercent, int yPercent)
        {
            CursorSnapshot? moved = ScreenCaptureService.MoveCursorToPercent(monitorOf, xPercent, yPercent);
            if (moved is not CursorSnapshot snap)
            {
                AnnounceMessage("Could not move the pointer.");
                return;
            }
            if (_settings.AudioTicks) _audio.PlayTick(snap.XPercent, snap.YPercent, _settings.TickVolume);
            AfterVoiceMove(snap, Trigger.Explicit);
        }

        private void AfterVoiceMove(CursorSnapshot snap, Trigger trigger)
        {
            MarkProgrammaticMove(snap);
            _overlay.UpdateCursor(snap);
            PositionText.Text = FormatPosition(snap);
            _speech.Stop();
            StartInspection(snap, null, InspectMode.Standard, trigger);
        }

        /// <summary>
        /// Percent and grid moves stop at the screen edge first (with the edge sound). Asking again at the edge moves onto
        /// the neighbouring screen in that direction, if there is one, so you never land on another screen by accident.
        /// </summary>
        private void MoveStep(int dirX, int dirY, int amountPercent)
        {
            if (_capture.GetSnapshot() is not CursorSnapshot snap) return;
            int current = dirX != 0 ? snap.XPercent : snap.YPercent;
            int dir = dirX != 0 ? dirX : dirY;
            int target = current + dir * amountPercent;
            if (target >= 0 && target <= 100)
            {
                MoveTo(snap, dirX != 0 ? target : snap.XPercent, dirY != 0 ? target : snap.YPercent);
                return;
            }

            bool atEdge = dir > 0 ? current >= 100 : current <= 0;
            if (!atEdge)
            {
                int clamped = dir > 0 ? 100 : 0;
                _audio.PlayCue(CueKind.Edge, CueVolume);
                MoveTo(snap, dirX != 0 ? clamped : snap.XPercent, dirY != 0 ? clamped : snap.YPercent);
                return;
            }

            // Y percentages grow upwards; screen pixels grow downwards.
            IReadOnlyList<ScreenInfo> screens = ScreenCaptureService.GetScreens();
            if (ScreenCaptureService.NeighbourScreen(screens, snap, dirX, -dirY) is ScreenInfo next)
            {
                int x = dirX > 0 ? 0 : dirX < 0 ? 100 : snap.XPercent;
                int y = dirY > 0 ? 0 : dirY < 0 ? 100 : snap.YPercent;
                if (ScreenCaptureService.MoveCursorToScreen(next, x, y) is CursorSnapshot moved)
                {
                    _audio.PlayCue(CueKind.ScreenCross, CueVolume);
                    _pendingScreenName = next.Name;
                    AfterVoiceMove(moved, Trigger.Explicit);
                }
                return;
            }

            _audio.PlayCue(CueKind.Edge, CueVolume);
            string name = ScreenName(snap);
            AnnounceMessage(EdgeWord(dirX, dirY) + (name.Length > 0 ? " of the " + name : string.Empty) + ".");
        }

        private static string EdgeWord(int dirX, int dirY) =>
            dirX < 0 ? "Left edge" : dirX > 0 ? "Right edge" : dirY > 0 ? "Top edge" : "Bottom edge";

        /// <summary>
        /// Fine moves: "three pixels left". Pixels follow Windows display scaling, so a move looks the same size at any
        /// scaling. Pixel moves flow naturally across screens. Speaks only when what is under the pointer changes.
        /// </summary>
        private void MovePixels(int dirX, int dirY, int amount)
        {
            if (_capture.GetSnapshot() is not CursorSnapshot snap) return;
            int step = Math.Max(1, (int)Math.Round(amount * ScreenCaptureService.ScaleFactor(snap)));
            int x = snap.X + dirX * step;
            int y = snap.Y - dirY * step;
            if (ScreenCaptureService.MoveCursorToPoint(x, y) is not CursorSnapshot moved)
            {
                AnnounceMessage("Could not move the pointer.");
                return;
            }
            if (moved.X == snap.X && moved.Y == snap.Y)
            {
                _audio.PlayCue(CueKind.Edge, CueVolume);
                string name = ScreenName(snap);
                AnnounceMessage(EdgeWord(dirX, dirY) + (name.Length > 0 ? " of the " + name : string.Empty) + ".");
                return;
            }
            if (!moved.IsSameMonitor(snap))
            {
                _audio.PlayCue(CueKind.ScreenCross, CueVolume);
                string name = ScreenName(moved);
                if (name.Length > 0) _pendingScreenName = name;
            }
            else if (moved.X != x || moved.Y != y)
            {
                _audio.PlayCue(CueKind.Edge, CueVolume);
            }
            else if (_settings.AudioTicks)
            {
                _audio.PlayTick(moved.XPercent, moved.YPercent, _settings.TickVolume);
            }
            AfterVoiceMove(moved, Trigger.PixelMove);
        }

        private static readonly string[] OrdinalWords = { "one", "two", "three", "four", "five", "six" };

        /// <summary>"next screen", "left screen", "screen two", "main screen": same X and Y percentages on that screen.</summary>
        private void GoToScreen(string target)
        {
            if (_capture.GetSnapshot() is not CursorSnapshot snap) return;
            IReadOnlyList<ScreenInfo> screens = ScreenCaptureService.GetScreens();
            if (screens.Count < 2)
            {
                AnnounceMessage("There is only one screen.");
                return;
            }
            int index = ScreenCaptureService.ScreenOf(screens, snap) is ScreenInfo current ? current.Index : 0;
            ScreenInfo? destination = null;
            if (target == "next screen") destination = screens[(index + 1) % screens.Count];
            else if (target == "previous screen") destination = screens[(index - 1 + screens.Count) % screens.Count];
            else if (target == "main screen") destination = screens.Where(x => x.IsPrimary).Cast<ScreenInfo?>().FirstOrDefault();
            else if (target.StartsWith("screen ", StringComparison.Ordinal))
            {
                int n = Array.IndexOf(OrdinalWords, target[7..]);
                if (n >= 0 && n < screens.Count) destination = screens[n];
            }
            else destination = screens.Where(x => x.Name == target).Cast<ScreenInfo?>().FirstOrDefault();

            if (destination is not ScreenInfo d)
            {
                AnnounceMessage($"There is no {target}. This PC has {screens.Count} screens: {string.Join(", ", screens.Select(x => x.Name))}.");
                return;
            }
            if (ScreenCaptureService.MoveCursorToScreen(d, snap.XPercent, snap.YPercent) is CursorSnapshot moved)
            {
                if (d.Index != index) _audio.PlayCue(CueKind.ScreenCross, CueVolume);
                _pendingScreenName = d.Name;
                AfterVoiceMove(moved, Trigger.Explicit);
            }
        }

        // ================================================================== keys and clicks (voice)

        /// <summary>
        /// Presses a key in the window you are working in. If a screen reader is running it announces the new focus, so
        /// CursorSight stays quiet; otherwise CursorSight reads the focused control itself.
        /// </summary>
        private void PressKeyByVoice(string keyId, int count)
        {
            if (!ScreenCaptureService.KeyCodes.TryGetValue(keyId, out (ushort Key, ushort Modifier) code)) return;
            ScreenCaptureService.ForegroundWindowInfo(out bool canReceive, out _, out _);
            if (!canReceive)
            {
                AnnounceMessage("That window can't receive keys from CursorSight. It may be running as administrator.");
                return;
            }
            CancelInspection();
            _speech.Stop();
            if (!ScreenCaptureService.PressKey(code.Key, code.Modifier, count))
            {
                AnnounceMessage("Windows blocked the key press.");
                return;
            }
            if (!ScreenCaptureService.IsScreenReaderRunning()) _ = ReadFocusSoonAsync();
        }

        private async Task ReadFocusSoonAsync()
        {
            try
            {
                await Task.Delay(250, _lifetimeCts.Token).ConfigureAwait(false);
                string? focus = await CursorInspectorService.DescribeFocusAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(focus) && !_cleanedUp) AnnounceMessage(focus);
            }
            catch (OperationCanceledException)
            {
                // Closing.
            }
        }

        /// <summary>Clicks at the pointer and says what was clicked, for example "Clicked Save button."</summary>
        private async void ClickByVoice(VoiceAction kind)
        {
            try
            {
                CancelInspection();
                _speech.Stop();
                if (_capture.GetSnapshot() is not CursorSnapshot snap) return;
                string? name = await CursorInspectorService.QuickDescribeAtAsync(snap.X, snap.Y, _overlay.Handle, TimeSpan.FromMilliseconds(400));
                bool ok = kind switch
                {
                    VoiceAction.DoubleClick => ScreenCaptureService.DoubleClick(),
                    VoiceAction.RightClick => ScreenCaptureService.RightClick(),
                    _ => ScreenCaptureService.LeftClick()
                };
                if (!ok)
                {
                    AnnounceMessage("The click was blocked by Windows.");
                    return;
                }
                string verb = kind switch
                {
                    VoiceAction.DoubleClick => "Double-clicked",
                    VoiceAction.RightClick => "Right-clicked",
                    _ => "Clicked"
                };
                AnnounceMessage(string.IsNullOrWhiteSpace(name) ? verb + "." : $"{verb} {name.Trim().TrimEnd('.')}.");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                App.LogError(ex);
            }
        }

        /// <summary>"close window": names the window, then presses Alt+F4. Never closes the desktop; asks before closing CursorSight.</summary>
        private void CloseWindowByVoice()
        {
            string title = ScreenCaptureService.ForegroundWindowInfo(out bool canReceive, out bool isDesktop, out bool own);
            IntPtr foreground = ScreenCaptureService.ForegroundHandle();
            if (own && _hwndSource != null && foreground == _hwndSource.Handle)
            {
                ConfirmExit();
                return;
            }
            if (isDesktop || title.Length == 0)
            {
                AnnounceMessage("There is no window to close.");
                return;
            }
            if (!canReceive)
            {
                AnnounceMessage("That window can't receive keys from CursorSight. It may be running as administrator.");
                return;
            }
            if (title.Length > 80) title = title[..80];
            CancelInspection();
            AnnounceMessage($"Closing {title}.");
            (ushort key, ushort modifier) = ScreenCaptureService.KeyCodes["close window"];
            ScreenCaptureService.PressKey(key, modifier, 1);
        }

        private void ConfirmExit() => AskYesNo("Exit CursorSight? Say yes or no.", ExitApplication);

        private void AskYesNo(string question, Action onYes)
        {
            _pendingConfirm = onYes;
            _pendingConfirmUntil = DateTime.UtcNow.AddSeconds(15);
            AnnounceMessage(question);
            _speech.ListenAfterSpeech();
        }

        private void AnswerPending(bool yes)
        {
            Action? action = _pendingConfirm;
            _pendingConfirm = null;
            if (action == null || DateTime.UtcNow > _pendingConfirmUntil) return;
            if (yes) action();
            else AnnounceMessage("Cancelled.");
        }

        private void RepeatLast()
        {
            string text = _lastHeard;
            if (text.Length == 0) AnnounceMessage("Nothing to repeat yet.");
            else _speech.Speak(text);
        }

        private void SpellLast()
        {
            string text = _lastSpokenResult.Length > 0 ? _lastSpokenResult : _lastHeard;
            if (text.Length == 0) AnnounceMessage("Nothing to spell yet.");
            else _speech.Speak(SpellOut(text));
        }

        /// <summary>Letter-by-letter spelling with capitals and common symbols named, for codes, email addresses and names.</summary>
        public static string SpellOut(string text)
        {
            var sb = new System.Text.StringBuilder();
            int count = 0;
            foreach (char c in (text ?? string.Empty).Trim())
            {
                if (++count > 120)
                {
                    sb.Append("and more, ");
                    break;
                }
                string word = c switch
                {
                    ' ' => "space",
                    '.' => "dot",
                    ',' => "comma",
                    '@' => "at",
                    '-' => "dash",
                    '_' => "underscore",
                    '/' => "slash",
                    '\\' => "backslash",
                    ':' => "colon",
                    ';' => "semicolon",
                    '#' => "hash",
                    '%' => "percent",
                    '&' => "and",
                    '+' => "plus",
                    '=' => "equals",
                    '(' => "open bracket",
                    ')' => "close bracket",
                    '\'' => "apostrophe",
                    '"' => "quote",
                    '!' => "exclamation mark",
                    '?' => "question mark",
                    '$' => "dollar",
                    '*' => "star",
                    _ when char.IsUpper(c) => "capital " + c,
                    _ => c.ToString()
                };
                sb.Append(word).Append(", ");
            }
            return sb.ToString().TrimEnd(' ', ',') + ".";
        }

        private const string WhatCanISayText =
            "Say tab, enter, escape, what's here, or where am I. " +
            "To move: move left, three pixels left, five percent up, go to center, go to x 30 y 70, or next screen. " +
            "Also: click, right click, double click, repeat, spell that, describe this, close window, and stop. " +
            "The full list is in Help, Voice Commands List.";

        // ================================================================== vision AI setup (plug and play)

        /// <summary>
        /// One guided path from nothing to a working description, for people who have never used local AI:
        /// find or start Ollama, check its version, pick the right model for this PC, download it with spoken progress,
        /// confirm it can see images, warm it up, then describe what is under the pointer straight away.
        /// </summary>
        public async Task SetUpVisionAsync()
        {
            if (_setupRunning)
            {
                AnnounceMessage("Vision AI setup is already running.");
                return;
            }
            _setupRunning = true;
            CancellationToken ct = _lifetimeCts.Token;
            try
            {
                AnnounceMessage("Setting up local vision AI. Checking for Ollama.");
                OllamaStatus status = await _ollama.CheckStatusAsync(ct);
                if (!status.IsRunning)
                {
                    if (!OllamaVisionService.IsLocalEndpoint(_settings.OllamaEndpoint))
                    {
                        AnnounceMessage($"Ollama at {_settings.OllamaEndpoint} is not answering. Check that computer, or reset the Ollama address in Settings, Vision.");
                        return;
                    }
                    string? app = OllamaVisionService.FindInstalledOllamaApp();
                    if (app == null)
                    {
                        if (Ask("Get Ollama",
                                "Vision AI needs Ollama, free software that runs AI models on this PC, without sending your screen anywhere.\n\n" +
                                "Open the Ollama download page in your web browser now?\n\n" +
                                "After installing Ollama, come back and choose Vision, Set Up Vision AI again. CursorSight will do the rest.",
                                "Vision AI needs Ollama, free software that runs AI on this PC. Open the Ollama download page?",
                                "_Open Download Page"))
                        {
                            OpenWithShell(OllamaDownloadUrl);
                            AnnounceMessage("When Ollama is installed, choose Set Up Vision AI again, or say set up vision. CursorSight will do the rest.");
                        }
                        else
                        {
                            _speech.Stop();
                        }
                        return;
                    }
                    if (!Ask("Start Ollama", "Ollama is installed but not running.\n\nStart it now?", "Ollama is installed but not running. Start it now?", "_Start Ollama"))
                    {
                        _speech.Stop();
                        return;
                    }
                    AnnounceMessage("Starting Ollama.");
                    OpenWithShell(app);
                    StartBusy();
                    try
                    {
                        for (int i = 0; i < 40 && !status.IsRunning; i++)
                        {
                            await Task.Delay(1000, ct);
                            status = await _ollama.CheckStatusAsync(ct);
                        }
                    }
                    finally
                    {
                        StopBusy();
                    }
                    if (!status.IsRunning)
                    {
                        AnnounceMessage("Ollama did not start. Start Ollama from the Start menu, then choose Set Up Vision AI again.");
                        return;
                    }
                }

                Version? version = await _ollama.GetVersionAsync(ct);
                if (version != null && version < OllamaVisionService.MinimumVersion)
                {
                    AnnounceMessage($"Your Ollama version {version} is too old for the recommended vision models. " +
                                    "Update Ollama: right-click its icon in the system tray and choose Restart to update, or install the latest version from ollama.com. Then try again.");
                    return;
                }

                // Pick the model. A custom model name is respected. A preset that is not downloaded yet is replaced by a preset
                // that is already downloaded, or else by the best fit for this PC's memory, so the first download is the right one.
                string model = (_settings.OllamaModel ?? string.Empty).Trim();
                bool preset = AppSettingsModels.Presets.Contains(model, StringComparer.OrdinalIgnoreCase);
                if (model.Length == 0 || OllamaVisionService.IsCloudModel(model) || (preset && !OllamaVisionService.IsInstalled(status.Models, model)))
                {
                    string? ready = AppSettingsModels.Presets.FirstOrDefault(p => OllamaVisionService.IsInstalled(status.Models, p));
                    model = ready ?? OllamaVisionService.RecommendedModel();
                }

                if (!OllamaVisionService.IsInstalled(status.Models, model))
                {
                    string size = AppSettingsModels.DownloadSize(model) ?? "several gigabytes";
                    double free = OllamaVisionService.FreeSpaceGb();
                    if (free >= 0 && free < AppSettingsModels.DownloadGb(model) + 1.5)
                    {
                        AnnounceMessage($"There is not enough free disk space. The vision model needs about {size}, and the drive has {free:0.#} gigabytes free.");
                        return;
                    }
                    if (!Ask("Download Vision Model",
                            $"Download the vision model {model} (about {size})?\n\n" +
                            "Ollama downloads it once. After that it runs entirely on this PC, even without internet. " +
                            "Depending on your connection this takes about 5 to 20 minutes, and CursorSight announces the progress.",
                            $"Download the vision model, about {size}? It downloads once, then runs on this PC without internet.",
                            $"_Download (about {size.Replace(" gigabytes", " GB", StringComparison.Ordinal)})"))
                    {
                        _speech.Stop();
                        return;
                    }
                    _settings.OllamaModel = model;
                    ApplySettings();
                    if (!await PullModelWithAnnouncementsAsync(model, null)) return;
                    _ollama.ClearModelCache();
                }
                else if (!string.Equals(_settings.OllamaModel, model, StringComparison.Ordinal))
                {
                    _settings.OllamaModel = model;
                    ApplySettings();
                }

                OllamaModelInfo info = await _ollama.GetModelInfoAsync(model, ct);
                if (!info.SupportsVision)
                {
                    AnnounceMessage($"The model {model} cannot see images. Choose {AppSettingsModels.Recommended} in Settings, Vision, then try again.");
                    return;
                }

                _settings.EnableOllama = true;
                ApplySettings();
                AnnounceMessage("Getting the vision model ready. The first time can take a minute or two.");
                StartBusy();
                using (var loading = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    _ = ReassureWhileLoadingAsync(loading.Token);
                    try
                    {
                        await _ollama.WarmUpAsync(ct);
                    }
                    finally
                    {
                        loading.Cancel();
                        StopBusy();
                    }
                }

                // Remember which exact files were set up, so Feature Status can tell when a later download replaces them.
                try
                {
                    ProvenanceText(await _ollama.CheckStatusAsync(ct));
                }
                catch (Exception ex) when (ex is IOException or HttpRequestException)
                {
                    // Only informational.
                }
                AnnounceMessage("Vision AI is ready. Press Control+D or say describe this, any time. Here is what is under your pointer.");
                if (_capture.GetSnapshot() is CursorSnapshot snap) StartInspection(snap, null, InspectMode.Describe, Trigger.ExplicitDescribe);
            }
            catch (OperationCanceledException)
            {
                // Closing.
            }
            catch (OllamaUnavailableException ex)
            {
                AnnounceMessage("Vision AI setup stopped. " + OllamaErrorMessage(ex));
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                AnnounceMessage("Vision AI setup stopped. The connection to Ollama was lost.");
            }
            finally
            {
                _setupRunning = false;
                StopBusy();
            }
        }

        /// <summary>
        /// The very first load after a download can take one or two minutes (Windows scans the new multi-gigabyte file;
        /// measured 92 s, against 8 s later). Silence plus ticking for that long sounds like a hang, so say what is going on.
        /// </summary>
        private async Task ReassureWhileLoadingAsync(CancellationToken ct)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
                AnnounceMessage("Still loading. The first start after a download is the slowest. After this, it takes seconds.");
                await Task.Delay(TimeSpan.FromSeconds(45), ct);
                AnnounceMessage("Almost there.");
            }
            catch (OperationCanceledException)
            {
                // Loaded, or setup stopped.
            }
        }

        /// <summary>
        /// " Version 84f7ed8042fa, 3.3 GB, the version CursorSight was tested with." for the configured model, plus a note
        /// when its files changed since the last check. Records the digest as a side effect. Empty when Ollama gave none.
        /// </summary>
        private string ProvenanceText(OllamaStatus status)
        {
            if (OllamaVisionService.FindEntry(status.Entries, _settings.OllamaModel) is not OllamaModelEntry entry || entry.Digest.Length == 0)
            {
                return string.Empty;
            }
            string size = entry.SizeBytes > 0 ? $", {entry.SizeBytes / 1e9:0.0} GB" : string.Empty;
            string? tested = AppSettingsModels.TestedDigest(_settings.OllamaModel.Trim());
            string match = tested == null ? string.Empty
                : string.Equals(tested, entry.Digest, StringComparison.OrdinalIgnoreCase) ? ", the version CursorSight was tested with"
                : ", a different version from the one CursorSight was tested with; it should still work";
            string changed = ModelProvenance.Check(_settings.OllamaModel, entry.Digest);
            return $" Version {entry.ShortDigest}{size}{match}." + (changed.Length > 0 ? " " + changed : string.Empty);
        }

        /// <summary>Asks before resetting every setting. Used by the main menu and by the Settings window.</summary>
        public bool ConfirmReset(Window? owner) =>
            Ask("Reset All Settings",
                "Reset all CursorSight settings to their defaults?\n\nYour rulers, speech, microphone and vision choices go back to " +
                "how they were after installing. Downloaded vision models are not removed.",
                "Reset all settings to their defaults?",
                "_Reset Settings", "_Cancel", owner, defaultToNo: true);

        /// <summary>
        /// Asks before a vision model download, stating its size, after checking free disk space. Used by Download Model
        /// Only (Vision menu) and Download Model (Settings). The guided setup has its own wording for the same check.
        /// </summary>
        public bool ConfirmModelDownload(string model, Window? owner)
        {
            string size = AppSettingsModels.DownloadSize(model) ?? "several gigabytes";
            double needed = AppSettingsModels.DownloadGb(model);
            double free = OllamaVisionService.FreeSpaceGb();
            if (needed > 0 && free >= 0 && free < needed + 1.5)
            {
                AnnounceMessage($"There is not enough free disk space. The vision model needs about {size}, and the drive has {free:0.#} gigabytes free.");
                return false;
            }
            string label = size.Replace(" gigabytes", " GB", StringComparison.Ordinal);
            return Ask("Download Vision Model",
                $"Download the vision model {model} (about {size}) with your local Ollama app?\n\n" +
                "Ollama must already be installed and running. It downloads the model once; after that it runs entirely on this PC. " +
                "For a guided setup that does everything, choose Vision, Set Up Vision AI instead.",
                $"Download the vision model {model}, about {size}?",
                $"_Download (about {label})", "_Cancel", owner);
        }

        /// <summary>Offers the guided setup when vision AI is needed but not ready.</summary>
        private async void OfferVisionSetup(string reason)
        {
            try
            {
                if (_setupRunning) return;
                if (Ask("Set Up Vision AI", reason + "\n\nSet up local vision AI now? CursorSight guides you through every step.",
                        reason + " Set it up now?", "_Set Up Now"))
                {
                    await SetUpVisionAsync();
                }
                else
                {
                    _speech.Stop();
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                App.LogError(ex);
            }
        }

        /// <summary>
        /// A setup question in the same large, high-contrast style as the help windows, with buttons that say what they do
        /// ("Download (about 3.3 GB)", "Not Now"). The action button has focus, so Enter accepts; Escape always cancels.
        /// The question is in each button's description, so screen readers read it with the focused button; without a
        /// screen reader CursorSight speaks it.
        /// </summary>
        /// <summary>
        /// The app's accessible yes/no dialog (used instead of MessageBox, which UI Automation tools can answer by
        /// themselves). The yes button has focus, Escape answers no. <paramref name="owner"/> defaults to the main window.
        /// </summary>
        /// <param name="defaultToNo">For destructive actions: Enter answers no, and yes needs its access key (Alt+letter).</param>
        public bool Ask(string title, string text, string spoken, string yesLabel, string noLabel = "_Not Now", Window? owner = null, bool defaultToNo = false)
        {
            Window ownerWindow = owner ?? this;
            if (owner == null && !IsVisible) ShowFromTray();
            bool highContrast = SystemParameters.HighContrast;
            bool accepted = false;

            var textBox = new TextBox
            {
                Text = text,
                IsReadOnly = true,
                IsReadOnlyCaretVisible = true,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 20,
                Padding = new Thickness(12),
                BorderThickness = new Thickness(0),
                Focusable = true
            };
            if (!highContrast)
            {
                textBox.Foreground = System.Windows.Media.Brushes.White;
                textBox.Background = System.Windows.Media.Brushes.Black;
                textBox.CaretBrush = OverlayWindow.AxisXColor;
                textBox.SelectionBrush = OverlayWindow.AxisYColor;
            }
            AutomationProperties.SetName(textBox, title);

            Button MakeButton(string content)
            {
                var b = new Button
                {
                    Content = content,
                    MinWidth = 130,
                    Padding = new Thickness(14, 8, 14, 8),
                    Margin = new Thickness(10, 0, 0, 0),
                    FontSize = 18
                };
                AutomationProperties.SetName(b, content.Replace("_", string.Empty, StringComparison.Ordinal));
                AutomationProperties.SetHelpText(b, text);
                return b;
            }

            Button yesButton = MakeButton(yesLabel);
            Button noButton = MakeButton(noLabel);
            yesButton.IsDefault = !defaultToNo;
            noButton.IsDefault = defaultToNo;
            noButton.IsCancel = true;

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12) };
            buttons.Children.Add(yesButton);
            buttons.Children.Add(noButton);
            var layout = new DockPanel();
            DockPanel.SetDock(buttons, Dock.Bottom);
            layout.Children.Add(buttons);
            layout.Children.Add(textBox);

            var dialog = new Window
            {
                FontFamily = App.UiFont,
                Title = $"{title} â€“ CursorSight",
                Content = layout,
                Width = 680,
                SizeToContent = SizeToContent.Height,
                MaxHeight = 640,
                ShowInTaskbar = false,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = ownerWindow.IsVisible ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen
            };
            if (ownerWindow.IsVisible) dialog.Owner = ownerWindow;
            AutomationProperties.SetName(dialog, title);

            yesButton.Click += (_, _) =>
            {
                accepted = true;
                dialog.Close();
            };
            noButton.Click += (_, _) => dialog.Close();
            dialog.Loaded += (_, _) =>
            {
                if (defaultToNo) noButton.Focus(); else yesButton.Focus();
                string yes = yesLabel.Replace("_", string.Empty, StringComparison.Ordinal);
                string no = noLabel.Replace("_", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
                int key = yesLabel.IndexOf('_', StringComparison.Ordinal);
                string hint = !defaultToNo ? $"Press Enter for {yes}, or Escape for {no}."
                    : key >= 0 && key + 1 < yesLabel.Length ? $"Press Alt plus {char.ToUpperInvariant(yesLabel[key + 1])} for {yes}, or Enter for {no}."
                    : $"Press Shift plus Tab, then Enter for {yes}, or Escape for {no}.";
                if (ScreenCaptureService.IsScreenReaderRunning()) _speech.Stop();
                else _speech.Speak($"{spoken} {hint}");
            };
            dialog.ShowDialog();
            _speech.Stop();
            return accepted;
        }

        /// <summary>Loads the vision model in the background so the first description is quick. Silent on any problem.</summary>
        private async Task WarmUpQuietlyAsync(TimeSpan delay)
        {
            try
            {
                CancellationToken ct = _lifetimeCts.Token;
                if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
                if (!_settings.EnableOllama) return;
                OllamaStatus status = await _ollama.CheckStatusAsync(ct);
                if (status.IsRunning && OllamaVisionService.IsInstalled(status.Models, _settings.OllamaModel)) await _ollama.WarmUpAsync(ct);
            }
            catch (Exception ex) when (ex is OperationCanceledException or OllamaUnavailableException or HttpRequestException or IOException)
            {
                // Optional speed-up only.
            }
        }

        private void OpenMenuByVoice()
        {
            ShowFromTray();
            FileMenu.Focus();
            Keyboard.Focus(FileMenu);
            _speech.Speak("Menu bar. File menu. Use the arrow keys to explore.");
        }

        // ================================================================== voice commands

        private void OnVoiceCommand(VoiceCommand command)
        {
            if (Dispatcher.HasShutdownStarted) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_cleanedUp) return;
                try
                {
                    ExecuteVoiceCommand(command);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    App.LogError(ex);
                }
            });
        }

        private void ExecuteVoiceCommand(VoiceCommand c)
        {
            if (c.Action is not (VoiceAction.Yes or VoiceAction.No)) _pendingConfirm = null;
            switch (c.Action)
            {
                case VoiceAction.Key: PressKeyByVoice(c.Key, c.Count); break;
                case VoiceAction.MoveGrid: MoveStep(c.DirX, c.DirY, _settings.GridStepPercent); break;
                case VoiceAction.MovePercent: MoveStep(c.DirX, c.DirY, c.Amount); break;
                case VoiceAction.MovePixels: MovePixels(c.DirX, c.DirY, c.Amount); break;
                case VoiceAction.GoTo:
                    if (_capture.GetSnapshot() is CursorSnapshot snap) MoveTo(snap, c.X, c.Y);
                    break;
                case VoiceAction.Screen: GoToScreen(c.Target); break;
                case VoiceAction.WhatsHere: WhatsHereNow(); break;
                case VoiceAction.WhereAmI: SpeakPositionNow(); break;
                case VoiceAction.ReadHere: ReadHere(); break;
                case VoiceAction.Describe: DescribeNow(); break;
                case VoiceAction.Click:
                case VoiceAction.DoubleClick:
                case VoiceAction.RightClick: ClickByVoice(c.Action); break;
                case VoiceAction.Repeat: RepeatLast(); break;
                case VoiceAction.Spell: SpellLast(); break;
                case VoiceAction.Stop: _speech.Stop(); break;
                case VoiceAction.CloseWindow: CloseWindowByVoice(); break;
                case VoiceAction.ExitApp: ConfirmExit(); break;
                case VoiceAction.WhatCanISay: AnnounceMessage(WhatCanISayText); break;
                case VoiceAction.ToggleRulers: ToggleRulers(); break;
                case VoiceAction.Pause: SetPaused(true); break;
                case VoiceAction.Resume: SetPaused(false); break;
                case VoiceAction.OpenMenu: OpenMenuByVoice(); break;
                case VoiceAction.SetUpVision: _ = SetUpVisionAsync(); break;
                case VoiceAction.Yes: AnswerPending(true); break;
                case VoiceAction.No: AnswerPending(false); break;
            }
        }

        private void OnRecognitionFailed(string message)
        {
            if (Dispatcher.HasShutdownStarted) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_cleanedUp) return;
                _settings.Microphone = MicrophoneMode.Off;
                _appliedMic = MicrophoneMode.Off;
                SettingsManager.Save(_settings);
                SyncMenu();
                UpdateStatus();
                AnnounceMessage(message);
            });
        }

        // ================================================================== Ollama model setup

        /// <summary>
        /// Checks Ollama, then downloads <paramref name="model"/> with spoken 25/50/75/100% milestones.
        /// Returns true on success. Shared by the Vision menu and the Settings window.
        /// </summary>
        public async Task<bool> PullModelWithAnnouncementsAsync(string model, IProgress<int>? uiProgress)
        {
            if (_pullInProgress)
            {
                AnnounceMessage("A model download is already in progress.");
                return false;
            }
            _pullInProgress = true;
            try
            {
                CancellationToken ct = _lifetimeCts.Token;
                OllamaStatus status = await _ollama.CheckStatusAsync(ct);
                if (!status.IsRunning)
                {
                    AnnounceMessage(OfflineMessage);
                    return false;
                }

                AnnounceMessage($"Downloading vision model {model}. This can take several minutes.");
                int nextMilestone = 25;
                var progress = new Progress<int>(percent =>
                {
                    uiProgress?.Report(percent);
                    if (_cleanedUp) return;
                    ResultText.Text = $"Downloading {model}: {percent}%";
                    while (nextMilestone <= 100 && percent >= nextMilestone)
                    {
                        if (nextMilestone < 100) _speech.Speak($"Download {nextMilestone} percent.");
                        nextMilestone += 25;
                    }
                });

                await _ollama.PullModelAsync(model, progress, ct);
                AnnounceMessage($"Download 100 percent. Vision model {model} is ready.");
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (OllamaUnavailableException ex)
            {
                AnnounceMessage(ex.InnerException is HttpRequestException ? OfflineMessage : "Model download failed. " + CursorInspectorService.EnsureSentence(ex.Message));
                return false;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                AnnounceMessage("Model download failed. The connection to Ollama was lost.");
                return false;
            }
            finally
            {
                _pullInProgress = false;
            }
        }

        // ================================================================== menu sync and status

        private void SyncMenu()
        {
            foreach ((MenuItem item, Func<bool> get, _) in _toggles) item.IsChecked = get();
            SyncRadio(MicrophoneMenu, _settings.Microphone.ToString());
            SyncRadio(EdgeWrapMenu, _settings.EdgeWrap.ToString());
            SyncRadio(ClueMenu, _settings.ClueMode.ToString());
            SyncRadio(GridStepMenu, _settings.GridStepPercent.ToString(System.Globalization.CultureInfo.InvariantCulture));
            SyncRadio(CaptureBoxMenu, _settings.CaptureBoxPx.ToString(System.Globalization.CultureInfo.InvariantCulture));
            SyncRadio(DwellMenu, _settings.DwellMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        private static void SyncRadio(MenuItem parent, string value)
        {
            foreach (object child in parent.Items)
            {
                if (child is MenuItem mi) mi.IsChecked = string.Equals(mi.Tag as string, value, StringComparison.Ordinal);
            }
        }

        private void UpdateStatus()
        {
            var parts = new List<string>
            {
                _paused ? "Paused" : "Tracking"
            };
            parts.Add(_settings.Microphone switch
            {
                MicrophoneMode.PushToTalk => _speech.IsListening ? "Listeningâ€¦" : $"Push to talk: {TalkKey}",
                MicrophoneMode.AlwaysListening => _speech.IsListening ? "Always listening" : "Microphone muted",
                _ => "Microphone off"
            });
            if (!_speech.IsTtsAvailable) parts.Add("Speech output unavailable on this PC");
            else if (!_settings.EnableSpeech) parts.Add("Speech output off");
            if (!_inspector.OcrAvailable) parts.Add("OCR unavailable on this PC");
            parts.Add(_settings.EnableOllama ? "Ollama Vision AI on" : "Ollama Vision AI off");
            StatusText.Text = string.Join(" Â· ", parts);
        }

        // ================================================================== menu handlers

        private void PauseResume_Click(object sender, RoutedEventArgs e) => TogglePause();

        private void MinimizeToTray_Click(object sender, RoutedEventArgs e) => MinimizeToTray();

        private void ResetAll_Click(object sender, RoutedEventArgs e)
        {
            if (!ConfirmReset(null)) return;
            ResetAllSettings();
        }

        /// <summary>Restores defaults, re-applies everything and announces it.</summary>
        public void ResetAllSettings()
        {
            SettingsManager.Reset(_settings);
            ApplySettings();
            _speech.Speak("All settings reset to defaults.");
        }

        private void Exit_Click(object sender, RoutedEventArgs e) => ExitApplication();

        private void Toggle_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuItem item) return;
            foreach ((MenuItem mi, _, Action<bool> set) in _toggles)
            {
                if (!ReferenceEquals(mi, item)) continue;
                set(item.IsChecked);
                ApplySettings();
                string name = AutomationProperties.GetName(item);
                _speech.Speak($"{name}, {(item.IsChecked ? "on" : "off")}.");
                if (ReferenceEquals(item, OllamaItem) && item.IsChecked) _ = CheckVisionReadyAsync();
                return;
            }
        }

        private void Microphone_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { Tag: string tag } && Enum.TryParse(tag, out MicrophoneMode mode)) SetMicrophoneMode(mode);
        }

        private void EdgeWrap_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { Tag: string tag } item && Enum.TryParse(tag, out EdgeWrapMode mode))
            {
                SetEdgeWrap(mode);
            }
        }

        /// <summary>Sets edge wrap (Rulers menu and Settings) and says what it does.</summary>
        public void SetEdgeWrap(EdgeWrapMode mode)
        {
            _settings.EdgeWrap = mode;
            ApplySettings();
            _speech.Speak(mode switch
            {
                EdgeWrapMode.LeftRight => "Edge wrap on, left and right. Push past the left or right edge of the desktop to come back on the other side.",
                EdgeWrapMode.AllEdges => "Edge wrap on, all edges.",
                _ => "Edge wrap off."
            });
        }

        private void TalkNow_Click(object sender, RoutedEventArgs e) => TalkNow();

        private void WhatsHere_Click(object sender, RoutedEventArgs e) => WhatsHereNow();

        private async void SetUpVision_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await SetUpVisionAsync();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                App.LogError(ex);
            }
        }

        private void ClueMode_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { Tag: string tag } item && Enum.TryParse(tag, out CoordinateClueMode mode))
            {
                _settings.ClueMode = mode;
                ApplySettings();
                _speech.Speak($"Coordinate clues: {AutomationProperties.GetName(item)}.");
            }
        }

        private void GridStep_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { Tag: string tag } && int.TryParse(tag, out int value))
            {
                _settings.GridStepPercent = value;
                ApplySettings();
                _speech.Speak($"Grid step {value} percent.");
            }
        }

        private void CaptureBox_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { Tag: string tag } && int.TryParse(tag, out int value))
            {
                _settings.CaptureBoxPx = value;
                ApplySettings();
                _speech.Speak($"Capture box {value} pixels.");
            }
        }

        private void Dwell_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { Tag: string tag } && int.TryParse(tag, out int value))
            {
                _settings.DwellMs = value;
                ApplySettings();
                _speech.Speak($"Dwell delay {value} milliseconds.");
            }
        }

        private void Describe_Click(object sender, RoutedEventArgs e) => DescribeNow();

        /// <summary>After vision AI is switched on: warm it up if it is ready, otherwise offer the guided setup.</summary>
        public async Task CheckVisionReadyAsync()
        {
            try
            {
                OllamaStatus status = await _ollama.CheckStatusAsync(_lifetimeCts.Token);
                if (status.IsRunning && OllamaVisionService.IsInstalled(status.Models, _settings.OllamaModel))
                {
                    _ = WarmUpQuietlyAsync(TimeSpan.Zero);
                    return;
                }
                OfferVisionSetup(status.IsRunning ? $"The vision model {_settings.OllamaModel} is not downloaded yet." : "Local vision AI is not running yet.");
            }
            catch (OperationCanceledException)
            {
                // Closing.
            }
        }

        private async void PullModel_Click(object sender, RoutedEventArgs e)
        {
            string model = _settings.OllamaModel;
            if (!ConfirmModelDownload(model, null)) return;

            try
            {
                await PullModelWithAnnouncementsAsync(model, null);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                App.LogError(ex);
            }
        }

        private void GetOllama_Click(object sender, RoutedEventArgs e)
        {
            if (!Ask("Get Ollama",
                    $"Open {OllamaDownloadUrl} in your default web browser?\n\nOllama is free software that runs vision AI on this PC. " +
                    "CursorSight never downloads or runs installers itself.",
                    "Open the Ollama download page in your web browser?",
                    "_Open Download Page"))
            {
                return;
            }
            OpenWithShell(OllamaDownloadUrl);
        }

        private void SpeakPosition_Click(object sender, RoutedEventArgs e) => SpeakPositionNow();

        private void StopSpeaking_Click(object sender, RoutedEventArgs e) => _speech.Stop();

        private void OpenSettings_Click(object sender, RoutedEventArgs e) => OpenSettings();

        private void ExportSettings_Click(object sender, RoutedEventArgs e) => ExportSettings();

        private void ImportSettings_Click(object sender, RoutedEventArgs e) => ImportSettings();

        /// <summary>
        /// Saves the current settings as JSON (same format as settings.json). The Save dialog suggests
        /// CursorSight-settings.json in Documents; the user can type any other name or folder.
        /// </summary>
        public void ExportSettings()
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Export CursorSight Settings",
                FileName = SettingsManager.DefaultExportFileName,
                DefaultExt = ".json",
                AddExtension = true,
                Filter = SettingsManager.ExportFileFilter,
                FilterIndex = 1,
                OverwritePrompt = true,
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            };

            _speech.Speak($"Export settings. Type a file name, or press Enter to use {Path.GetFileNameWithoutExtension(SettingsManager.DefaultExportFileName)}.");
            if (dialog.ShowDialog(this) != true)
            {
                _speech.Speak("Export cancelled.");
                return;
            }

            if (SettingsManager.ExportTo(_settings, dialog.FileName, out string? error))
            {
                AnnounceMessage($"Settings exported to {Path.GetFileName(dialog.FileName)}.");
            }
            else
            {
                AnnounceMessage("Settings could not be exported. " + CursorInspectorService.EnsureSentence(error ?? string.Empty));
            }
        }

        /// <summary>Loads settings from a JSON file chosen by the user, then saves and live-applies them.</summary>
        public void ImportSettings()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Import CursorSight Settings",
                FileName = SettingsManager.DefaultExportFileName,
                DefaultExt = ".json",
                Filter = SettingsManager.ExportFileFilter,
                FilterIndex = 1,
                CheckFileExists = true,
                Multiselect = false,
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            };

            _speech.Speak("Import settings. Choose a CursorSight settings file.");
            if (dialog.ShowDialog(this) != true)
            {
                _speech.Speak("Import cancelled.");
                return;
            }

            ImportSettingsFromFile(dialog.FileName);
        }

        /// <summary>
        /// Validates, applies and saves settings from a JSON file chosen in the Import menu.
        /// Returns true if the settings were applied.
        /// </summary>
        public bool ImportSettingsFromFile(string path)
        {
            if (_cleanedUp) return false;
            if (!SettingsManager.TryImportFrom(path, out AppSettings? imported, out string? error) || imported == null)
            {
                AnnounceMessage("Settings were not imported. " + CursorInspectorService.EnsureSentence(error ?? string.Empty));
                return false;
            }

            _settings.CopyFrom(imported);
            ApplySettings();
            AnnounceMessage($"Settings imported from {Path.GetFileName(path)}.");
            return true;
        }

        private void OpenSettingsFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Create it through the app's own (possibly redirected) view, then open it where it really is on disk.
                Directory.CreateDirectory(SettingsManager.SettingsFolder);
                OpenWithShell(Directory.Exists(SettingsManager.VisibleFolder) ? SettingsManager.VisibleFolder : SettingsManager.SettingsFolder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AnnounceMessage("The settings folder could not be opened.");
            }
        }

        // ================================================================== Help menu

        private const string LocalOnlyNotice =
            "Local-Only Data Notice: CursorSight processes everything on this PC. No screen captures, audio, " +
            "or telemetry ever leave your computer. The only optional network traffic is to your own local Ollama " +
            "server (default http://localhost:11434), and only for vision AI: setting it up, describing, Test Connection or " +
            "Download Model in Settings, and the check in Feature Status.";

        private static string VersionText
        {
            get
            {
                Version? version = Assembly.GetExecutingAssembly().GetName().Version;
                return version == null ? "1.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
            }
        }

        private void QuickStart_Click(object sender, RoutedEventArgs e) => ShowQuickStart();

        /// <summary>Opens the Quick Start Guide (Help menu and F1).</summary>
        public void ShowQuickStart()
        {
            string text =
                "CursorSight tells you what is under your mouse pointer and where the pointer is on the screen.\n\n" +
                "1. Move the mouse, then rest it for a moment. CursorSight speaks the position and then what it finds there. " +
                "For example: \"X 40%, Y 75%. Save button.\"\n\n" +
                "2. X runs from 0% at the left edge to 100% at the right edge. " +
                "Y runs from 0% at the bottom edge to 100% at the top edge. With several screens, each screen has its own 0% to 100%, " +
                "and CursorSight names the screen when the pointer moves onto it, for example \"Right screen.\"\n\n" +
                "3. A short tick plays each time you cross a grid line, every 10% by default. " +
                "The tick moves from your left ear to your right ear as you go right, and rises in pitch as you go up.\n\n" +
                "4. These shortcuts work in every app, even while CursorSight is in the tray:\n" +
                "â€¢ Control+Alt+Enter: what is under the pointer. Press it twice quickly for where am I.\n" +
                $"â€¢ {TalkKey}: talk (when the microphone is on).\n" +
                "â€¢ Control+Alt+Escape: pause or resume tracking.\n\n" +
                $"5. Voice: open the Voice menu, choose Microphone, then Push to Talk. Press {TalkKey}, wait for the rising tone, " +
                "and say a command, such as \"tab\", \"what's here\", \"three pixels left\" or \"what can I say\".\n\n" +
                "6. Pictures and icons: choose Vision, Set Up Vision AI. CursorSight starts or helps you install the free Ollama app, " +
                "downloads the right model for this PC once, and then describes what is under the pointer. After that, press Control+D or say \"describe this\".\n\n" +
                "7. Every setting is in Settings, Customize Everything. Changes apply right away. " +
                "Settings, Export Settings saves your setup to a file, and Import Settings loads it on this or another PC.\n\n" +
                "Tip: in any help window, use the Up and Down arrow keys to hear one line at a time. " +
                "Press Read Aloud to hear everything, and Escape to close.";
            ShowHelpDialog("Quick Start Guide", text);
        }

        private void KeyboardShortcuts_Click(object sender, RoutedEventArgs e)
        {
            string hotKeyNote = (_hotKeyNote.Length > 0 ? "Note: " + _hotKeyNote + "\n\n" : string.Empty) +
                (_hotKeyProblems.Count == 0
                    ? string.Empty
                    : "Note: another app already uses " + string.Join(", ", _hotKeyProblems) + ", so that shortcut is not available. Use the menus instead.\n\n");
            string text =
                hotKeyNote +
                "Everywhere (global shortcuts, work in any app)\n" +
                "â€¢ Control+Alt+Enter: what is under the pointer. Twice quickly: where am I (screen, X and Y, then what is there)\n" +
                $"â€¢ {TalkKey}: talk. In Push to Talk, CursorSight listens for one command. In Always Listening, it mutes or unmutes the microphone\n" +
                "â€¢ Control+Alt+Escape: pause or resume tracking\n\n" +
                "Main window\n" +
                "â€¢ F1: Quick Start Guide\n" +
                "â€¢ Control+Space: where am I\n" +
                "â€¢ Control+D: describe under the pointer with local vision AI\n" +
                "â€¢ Control+P: pause or resume tracking\n" +
                "â€¢ Escape: stop speaking\n" +
                "â€¢ Alt+F4: exit CursorSight\n\n" +
                "Menus\n" +
                "â€¢ Alt, or F10: move to the menu bar\n" +
                "â€¢ Alt+F File, Alt+R Rulers, Alt+V Vision, Alt+O Voice, Alt+S Settings, Alt+H Help\n" +
                "â€¢ Arrow keys: move through menus. Enter: choose. Escape: close the menu\n" +
                "â€¢ Underlined letters choose a menu item directly\n\n" +
                "Settings window\n" +
                "â€¢ Control+Tab and Control+Shift+Tab: switch between categories\n" +
                "â€¢ Tab: move between settings. Space: toggle a check box or open an Advanced section\n" +
                "â€¢ Arrow keys, Page Up and Page Down: adjust a slider\n" +
                "â€¢ Escape: close Settings\n\n" +
                "Help windows\n" +
                "â€¢ Up and Down arrows: hear one line at a time\n" +
                "â€¢ Alt+R: Read Aloud. Alt+C: Copy. Escape: close\n\n" +
                "System tray\n" +
                "â€¢ Left-click the CursorSight icon to open this window. Right-click it for quick toggles.\n" +
                "â€¢ From the keyboard: Windows+B moves to the tray. Use the arrow keys to reach CursorSight, " +
                "then press Shift+F10 or the Menu key for its menu.\n\n" +
                "NVDA, JAWS and Narrator do not use these global shortcuts by default. If another app already uses one, Help, Feature Status says so.";
            ShowHelpDialog("Keyboard Shortcuts", text);
        }

        private void VoiceCommandsList_Click(object sender, RoutedEventArgs e)
        {
            string status = _settings.Microphone switch
            {
                MicrophoneMode.PushToTalk => $"Microphone: Push to Talk. Press {TalkKey}, wait for the rising tone, then say one command.",
                MicrophoneMode.AlwaysListening => $"Microphone: Always Listening. Just speak. {TalkKey} mutes and unmutes.",
                _ => "The microphone is off. Turn it on in the Voice menu: Microphone, Push to Talk."
            };
            string text =
                status + "\n\n" +
                "Keys (pressed in the app you are using)\n" +
                "â€¢ \"tab\", \"shift tab\", \"enter\", \"space\"\n" +
                "â€¢ \"escape\", also \"esc\", \"exit\" or \"cancel\"\n" +
                "â€¢ \"up\", \"down\", \"left\", \"right\" (arrow keys), \"home\", \"end\", \"page up\", \"page down\", \"backspace\", \"delete\"\n" +
                "â€¢ Add a count: \"tab three times\", \"down twice\". Saying \"press\" first is optional: \"press enter\"\n" +
                "â€¢ \"close window\": names the window, then closes it like Alt+F4\n\n" +
                "Where and what\n" +
                "â€¢ \"what's here\": what is under the pointer\n" +
                "â€¢ \"where am I\": screen, X and Y, then what is under the pointer\n" +
                "â€¢ \"read here\": all text around the pointer\n" +
                "â€¢ \"describe this\": a description from local vision AI\n" +
                "â€¢ \"repeat\": say the last thing again. \"spell that\": spell it letter by letter\n\n" +
                "Moving the pointer\n" +
                "â€¢ \"move left\", \"move right\", \"move up\", \"move down\": one grid step, currently " + _settings.GridStepPercent + "%\n" +
                "â€¢ \"three pixels left\" or \"move left three pixels\": small, exact moves (1 to 500 pixels)\n" +
                "â€¢ \"five percent up\" or \"move up five percent\"\n" +
                "â€¢ \"go to center\", \"go to top left\" (also top right, bottom left, bottom right)\n" +
                "â€¢ \"go to x 30 y 70\": any point, in percent\n" +
                "â€¢ A plain direction word is an arrow key. To move the pointer, say \"move\" or a unit.\n\n" +
                "Screens\n" +
                "â€¢ \"next screen\", \"previous screen\", \"left screen\", \"middle screen\", \"right screen\", \"main screen\", \"screen two\"\n" +
                "â€¢ Moves stop at a screen edge first, with a soft bump sound. Ask again to cross to the next screen.\n\n" +
                "Clicking\n" +
                "â€¢ \"click\", \"double click\", \"right click\": CursorSight says what it clicked\n\n" +
                "Control\n" +
                "â€¢ \"stop\": stop speaking\n" +
                "â€¢ \"what can I say\": a short spoken list\n" +
                "â€¢ \"pause tracking\", \"resume tracking\", \"toggle rulers\", \"open menu\", \"set up vision\"\n" +
                "â€¢ \"exit CursorSight\": asks first; answer \"yes\" or \"no\"\n\n" +
                "Tips: a headset microphone works best. With a screen reader running, CursorSight stays quiet after key commands, " +
                "because your screen reader already announces where you are.";
            ShowHelpDialog("Voice Commands", text);
        }

        private void Coordinates_Click(object sender, RoutedEventArgs e)
        {
            string text =
                "Coordinates\n" +
                "Positions are percentages of the screen the pointer is on. X is 0% at the left edge and 100% at the right edge. " +
                "Y is 0% at the bottom edge and 100% at the top edge, like a graph. The center of a screen is X 50%, Y 50%.\n\n" +
                "Several screens\n" +
                "Each screen has its own 0% to 100%. Screens are named by where they sit: left, middle and right screen, or top and bottom. " +
                "A soft sound plays when the pointer crosses onto another screen, and the next announcement starts with its name. " +
                "\"Where am I\" always names the screen.\n\n" +
                "Edge wrap (Rulers menu, off by default)\n" +
                "Push the pointer past the far left or right edge of your desktop and it comes back on the other side, with a whoosh sound. " +
                "Only the outer edges wrap; moving between screens is unchanged. It never wraps while a mouse button is held.\n\n" +
                "Ruler colors: everything about X is orange (the vertical lines, the X labels along the bottom, and the vertical crosshair line). " +
                "Everything about Y is sky blue (the horizontal lines, the Y labels along the left edge, and the horizontal crosshair line). " +
                "This pair stays easy to tell apart with every common type of color blindness. The crosshair leaves a small gap around the pointer so it never hides it.\n\n" +
                "Coordinate clues (Rulers menu) choose what is spoken before each result: both X and Y, X only, Y only, or off.\n\n" +
                "With Pitch-Map Y Axis on (Voice menu), the coordinates are spoken in a higher voice near the top of the screen " +
                "and a lower voice near the bottom.\n\n" +
                "Grid and ticks\n" +
                "The grid step (5%, 10%, 20% or 25%) sets where ruler lines are drawn, how often ticks play, and how far \"move left\" goes. " +
                "Ticks pan left to right with X and rise in pitch with Y.\n\n" +
                "How CursorSight identifies things\n" +
                "When the pointer rests for the dwell delay, CursorSight tries each tier in order and speaks the first good result:\n" +
                "â€¢ Tier 1, UI Automation: the name and type of buttons, links, menus, check boxes and other controls.\n" +
                "â€¢ Tier 2, OCR: text read from the screen around the pointer, nearest text first. Works on images and apps without accessibility info.\n" +
                "â€¢ Tier 3, color and contrast: the main color under the pointer, its brightness and contrast.\n" +
                "â€¢ Vision AI (optional, local, Ollama): describes what is at the pointer and reads the words there; like any AI it can misread, so check numbers, dates and amounts. " +
                "Runs on Control+D, \"describe this\", or automatically after the long dwell delay if you turn that on. " +
                "Sentences are spoken as soon as they are ready.\n\n" +
                "Capture box and re-reading\n" +
                "The capture box is the square around the pointer used for OCR and color; vision AI sees a slightly larger square. " +
                "While the pointer stays still, CursorSight re-reads only when the content under it changes by more than the " +
                "pixel-diff threshold, and speaks only if the result is different.";
            ShowHelpDialog("Understanding Coordinates & Tiers", text);
        }

        private async void FeatureStatus_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _speech.Speak("Checking features.");
                CancellationToken ct = _lifetimeCts.Token;
                double memory = OllamaVisionService.TotalMemoryGb();
                string recommended = OllamaVisionService.RecommendedModel();
                string ollamaLine;
                OllamaStatus status = await _ollama.CheckStatusAsync(ct);
                if (status.IsRunning)
                {
                    Version? version = await _ollama.GetVersionAsync(ct);
                    bool installed = OllamaVisionService.IsInstalled(status.Models, _settings.OllamaModel);
                    string capability = string.Empty;
                    string provenance = string.Empty;
                    if (installed)
                    {
                        OllamaModelInfo info = await _ollama.GetModelInfoAsync(_settings.OllamaModel, ct);
                        capability = info.SupportsVision ? ", can see images" : ", CANNOT see images. Choose a vision model";
                        provenance = ProvenanceText(status);
                    }
                    string versionText = version == null ? "unknown version"
                        : version < OllamaVisionService.MinimumVersion ? $"version {version}, too old: update Ollama"
                        : $"version {version}";
                    ollamaLine = $"{(_settings.EnableOllama ? "On" : "Off")}. Ollama is running ({versionText}) at {_settings.OllamaEndpoint}. " +
                                 $"Model {_settings.OllamaModel}: {(installed ? "downloaded" + capability : "not downloaded. Use Vision, Set Up Vision AI")}." + provenance;
                }
                else
                {
                    string where = OllamaVisionService.FindInstalledOllamaApp() != null ? "Ollama is installed but not running" : "Ollama is not installed";
                    ollamaLine = $"{(_settings.EnableOllama ? "On" : "Off")}. {where}. Use Vision, Set Up Vision AI.";
                }
                string memoryLine = memory > 0
                    ? $"{memory:0} GB of memory; recommended vision model for this PC: {recommended}."
                    : $"Recommended vision model: {recommended}.";

                IReadOnlyList<string> voices = _speech.GetVoiceNames();
                string speechLine = !_speech.IsTtsAvailable
                    ? "Not available. No speech engine or audio output was found."
                    : $"{(_settings.EnableSpeech ? "On" : "Off")}, {voices.Count} voice(s) installed, using " +
                      $"{(string.IsNullOrEmpty(_settings.VoiceName) ? "the Windows default voice" : _settings.VoiceName)}.";

                int recognizers = SpeechService.InstalledRecognizerCount();
                string voiceLine = _settings.Microphone switch
                {
                    MicrophoneMode.PushToTalk => $"Push to Talk ({TalkKey}).",
                    MicrophoneMode.AlwaysListening => _speech.IsListening ? "Always Listening, listening now." : "Always Listening, muted.",
                    _ when recognizers == 0 => "Off. No Windows speech recognizer is installed (Settings, Time and language, Speech).",
                    _ => "Off. Turn it on in the Voice menu, Microphone."
                };
                string hotKeyLine = (_hotKeyProblems.Count == 0
                    ? $"All three are working: Control+Alt+Enter, {TalkKey}, Control+Alt+Escape."
                    : "Taken by another app: " + string.Join(", ", _hotKeyProblems) + ".") +
                    (_hotKeyNote.Length > 0 ? " " + _hotKeyNote : string.Empty);

                IReadOnlyList<ScreenInfo> screens = ScreenCaptureService.GetScreens();
                string screenLine = screens.Count <= 1
                    ? "One screen."
                    : $"{screens.Count} screens: " + string.Join(", ", screens.Select(s => $"{s.Name} {s.Width} by {s.Height}{(s.IsPrimary ? ", main" : string.Empty)}")) + ".";
                string monitorLine = _capture.GetSnapshot() is CursorSnapshot snap
                    ? $"Pointer at X {snap.XPercent}%, Y {snap.YPercent}%{(ScreenName(snap) is { Length: > 0 } name ? " on the " + name : string.Empty)}."
                    : "Unknown (the pointer position could not be read).";

                string errorLog = Path.Combine(SettingsManager.SettingsFolder, "error.log");
                string errorLine = File.Exists(errorLog)
                    ? "Errors were recorded in error.log in the settings folder (Settings, Open Settings Folder)."
                    : "No errors recorded.";

                string text =
                    $"Tracking: {(_paused ? "Paused (Control+Alt+Escape to resume)." : "Tracking the mouse.")}\n" +
                    $"Screens: {screenLine} {monitorLine}\n" +
                    $"Edge wrap: {_settings.EdgeWrap switch { EdgeWrapMode.LeftRight => "Left and right edges", EdgeWrapMode.AllEdges => "All edges", _ => "Off" }}.\n" +
                    $"Global shortcuts: {hotKeyLine}\n" +
                    $"Screen reader: {(ScreenCaptureService.IsScreenReaderRunning() ? "Running. CursorSight stays quiet after key commands." : "None detected.")}\n" +
                    $"Speech output: {speechLine}\n" +
                    $"Microphone: {voiceLine}\n" +
                    $"Audio ticks: {(_settings.AudioTicks ? $"On, volume {_settings.TickVolume}" : "Off")}.\n" +
                    $"Tier 1, UI Automation: {(_settings.EnableUia ? "On" : "Off")}.\n" +
                    $"Tier 2, OCR: {(!_inspector.OcrAvailable ? "Unavailable on this PC (the OCR engine could not start)" : _settings.EnableOcr ? "On (loads on first use)" : "Off")}.\n" +
                    $"Tier 3, color and contrast: {(_settings.EnableColorFallback ? "On" : "Off")}.\n" +
                    $"Vision AI: {ollamaLine}\n" +
                    $"This PC: {memoryLine}\n" +
                    $"Settings file: {SettingsManager.VisiblePath}\n" +
                    $"Error log: {errorLine}\n\n" +
                    "Troubleshooting\n" +
                    "â€¢ No speech: check that Enable Speech Output is on (Voice menu), the volume in Settings, and that Windows has an audio output device.\n" +
                    "â€¢ The microphone won't turn on: connect a microphone, then allow desktop apps to use it in Windows Settings, Privacy and security, Microphone.\n" +
                    "â€¢ Commands are misheard: use a headset, speak each phrase as listed in Help, Voice Commands List, and use Push to Talk in noisy rooms.\n" +
                    "â€¢ Key commands do nothing in one app: apps running as administrator can't receive keys from CursorSight. CursorSight tells you when this happens.\n" +
                    "â€¢ Vision AI is slow the first time: the model loads into memory once, which can take up to a minute. After that it stays ready for 30 minutes.\n" +
                    "â€¢ Vision AI is slow every time: choose " + AppSettingsModels.Light + " in Settings, Vision, or close other large apps.\n" +
                    "â€¢ Too much speech while the screen changes: raise the pixel-diff threshold or the dwell time in Settings, Tracking and Input, Advanced.\n" +
                    "â€¢ Everything feels wrong: File, Reset All Settings restores the defaults.";
                ShowHelpDialog("Feature Status & Troubleshooting", text);
            }
            catch (OperationCanceledException)
            {
                // App is closing.
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                App.LogError(ex);
                AnnounceMessage("Feature status could not be shown.");
            }
        }

        private void CompanionTools_Click(object sender, RoutedEventArgs e)
        {
            string text =
                "CursorSight does one job: it tells you what is under the pointer and where the pointer is. " +
                "It is designed to work alongside the tools below, not to replace them.\n\n" +
                "Screen readers: NVDA, JAWS and Windows Narrator\n" +
                "â€¢ Keep using your screen reader for the keyboard, documents and the web. Use CursorSight for what the screen reader cannot reach: " +
                "images, charts, scanned pages, inaccessible apps and remote desktops.\n" +
                "â€¢ Both apps speak. CursorSight notices a running screen reader and stays quiet after voice key commands, so the screen reader announces the focus. " +
                "If they talk over each other, pause tracking with Control+Alt+Escape while you read with the screen reader, " +
                "or give CursorSight a different voice or rate under Settings, Audio and Speech so you can tell them apart.\n" +
                "â€¢ Narrator starts and stops with Control+Windows+Enter.\n\n" +
                "Windows Magnifier\n" +
                "â€¢ Windows+Plus starts Magnifier, Windows+Minus zooms out and Windows+Escape closes it.\n" +
                "â€¢ CursorSight keeps speaking positions and content at any zoom level, so you can zoom in to look and listen at the same time.\n" +
                "â€¢ The rulers are hidden from screenshots and screen sharing by default. If they do not show inside Magnifier, " +
                "turn off Hide Rulers from Screenshots in Settings, Rulers and Clues.\n\n" +
                "Windows mouse pointer settings\n" +
                "â€¢ Settings, Accessibility, Mouse pointer and touch: make the pointer larger and give it a bright color.\n" +
                "â€¢ Mouse settings, Additional mouse settings, Pointer Options: turn on \u201cShow location of pointer when I press the Ctrl key\u201d " +
                "for a quick visual ring around the pointer.\n" +
                "â€¢ Contrast themes (Left Alt+Left Shift+Print Screen) are respected by CursorSight help windows.\n\n" +
                "Windows Voice Access\n" +
                "â€¢ Voice Access is the full voice-control system built into Windows 11 (Settings, Accessibility, Speech). " +
                "Microsoft notes that many of its commands do not work while Narrator is running.\n" +
                "â€¢ Voice Access and CursorSight's Always Listening mode would both react to the same words. Use CursorSight's Push to Talk " +
                $"(it only listens after {TalkKey}), or turn one of them off.\n\n" +
                "Microsoft PowerToys\n" +
                "â€¢ Mouse utilities such as Find My Mouse and Mouse Pointer Crosshairs pair well with CursorSight for low-vision use.\n" +
                "â€¢ CursorSight has its own edge wrap (Rulers menu). If you use PowerToys CursorWrap, keep CursorSight's edge wrap off so they don't both move the pointer.\n" +
                "â€¢ If you use PowerToys Mouse Pointer Crosshairs, turn off one of the two crosshairs (Rulers menu, Show Crosshair) so they do not overlap.\n" +
                "â€¢ Text Extractor copies text from anywhere on the screen. CursorSight reads it aloud; Text Extractor puts it on the clipboard.\n\n" +
                "Best practices\n" +
                "â€¢ Start with the default settings for a few days, then change one thing at a time.\n" +
                "â€¢ Move the pointer slowly and pause. CursorSight speaks after the pointer rests for the dwell time (Settings, Tracking and Input). " +
                "Raise it if CursorSight talks too often; lower it if it feels slow.\n" +
                "â€¢ Use coordinates to find your way back. Each screen runs from 0 percent to 100 percent, left to right and bottom to top. " +
                "Remember where things live, for example \u201cthe Send button is near X 90, Y 10\u201d.\n" +
                "â€¢ A larger grid step (Rulers menu) means fewer ticks and fewer spoken clues; a smaller one gives finer detail.\n" +
                "â€¢ For voice commands, a headset microphone in a quiet room works far better than a laptop microphone. " +
                "Speakers can let CursorSight hear its own voice.\n" +
                "â€¢ Before saying \u201cclick\u201d, let CursorSight tell you what is under the pointer first. It also says what it clicked.\n" +
                "â€¢ Treat Ollama descriptions as helpful hints, not facts. Vision AI can be wrong, so double-check anything important, " +
                "such as amounts, dates, medicine or money.\n" +
                "â€¢ If something stops working, open Help, Feature Status and Troubleshooting first.\n" +
                "â€¢ To use the same setup on another PC, or to share it with someone you help, use Settings, Export Settings and Import Settings.";
            ShowHelpDialog("Other Tools & Best Practices", text);
        }

        private void Privacy_Click(object sender, RoutedEventArgs e)
        {
            string text =
                LocalOnlyNotice + "\n\n" +
                "What CursorSight processes, all in memory on this PC\n" +
                "â€¢ A small square of the screen around the pointer, for text recognition, color and optional vision description. " +
                "It is discarded right after each read and never saved to disk.\n" +
                "â€¢ The names and values of controls under the pointer, read through Windows UI Automation. Password fields are never read.\n" +
                $"â€¢ Microphone audio, only while CursorSight is listening (after {TalkKey} in Push to Talk, or while Always Listening is on and not muted). " +
                "It is matched against a fixed list of phrases by the offline Windows recognizer, then discarded.\n\n" +
                "What is stored\n" +
                $"â€¢ Your preferences: {SettingsManager.VisiblePath}\n" +
                "â€¢ If something goes wrong, technical error details: error.log in the same folder. It never contains screen content or audio.\n" +
                "â€¢ Exported settings files, only where you save them with Settings, Export Settings. They contain preferences only.\n\n" +
                "What is never done\n" +
                "â€¢ No telemetry, analytics, advertising, accounts or cloud services.\n" +
                "â€¢ No internet connections. The only optional connection is to your own Ollama app (default http://localhost:11434, on this PC), " +
                "after you set up or turn on vision AI, or press Test Connection or Download Model.\n" +
                "â€¢ Cloud models are refused, so your screen is never sent to anyone's servers. Model downloads are done by Ollama itself, only after you confirm.\n" +
                "â€¢ The guided setup can start an Ollama app that is already installed, only after you confirm. It never installs anything itself: " +
                "it can only open the Ollama download page in your browser.\n" +
                "â€¢ No automatic downloads or updates. Updates come only from the Microsoft Store.\n\n" +
                "Removing your data\n" +
                "Use File, Reset All Settings, or delete the folder shown by Settings, Open Settings Folder. Uninstalling CursorSight removes it too.";
            ShowHelpDialog("Privacy & Local Data", text);
        }

        private void About_Click(object sender, RoutedEventArgs e)
        {
            Assembly assembly = Assembly.GetExecutingAssembly();
            string? copyright = assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright;
            string text =
                $"CursorSight, version {VersionText}\n" +
                (string.IsNullOrWhiteSpace(copyright) ? string.Empty : copyright + "\n") +
                "\n" +
                "An accessibility tool for blind and low-vision people. It speaks what is under and around your mouse pointer " +
                "using Windows UI Automation, offline text recognition, color analysis and optional local vision AI. " +
                "It adds visual and audio 0% to 100% coordinate rulers and offline voice control of the pointer.\n\n" +
                LocalOnlyNotice + "\n\n" +
                "Purchase and updates\n" +
                "CursorSight is a one-time purchase from the Microsoft Store, with no subscriptions, ads or in-app purchases. " +
                "Updates are delivered by the Microsoft Store.\n\n" +
                "System\n" +
                $"â€¢ Runtime: {RuntimeInformation.FrameworkDescription} ({RuntimeInformation.ProcessArchitecture})\n" +
                $"â€¢ Windows: {RuntimeInformation.OSDescription}\n" +
                $"â€¢ Speech voices installed: {_speech.GetVoiceNames().Count}. Speech recognizers installed: {SpeechService.InstalledRecognizerCount()}\n\n" +
                "Third-party components\n" +
                "â€¢ RapidOcrNet, Apache License 2.0, based on RapidOCR (Apache License 2.0) and PdfPig (Apache License 2.0)\n" +
                "â€¢ PP-OCRv5 text recognition models from PaddleOCR, Apache License 2.0\n" +
                "â€¢ ONNX Runtime, MIT License, Â© Microsoft Corporation\n" +
                "â€¢ SkiaSharp, MIT License, Â© Microsoft Corporation\n" +
                "â€¢ System.Speech, MIT License, Â© Microsoft Corporation\n" +
                "â€¢ Clipper2, Boost Software License 1.0\n" +
                "â€¢ Optional: Ollama is separate software you install yourself. It is not included with CursorSight.";
            string spoken = $"About CursorSight, version {VersionText}. {LocalOnlyNotice} Press Read Aloud to hear everything, including system details and credits.";
            ShowHelpDialog("About CursorSight", text, spoken);
        }

        /// <summary>
        /// Shows help text in a large, high-contrast, keyboard-first dialog. The text is read aloud on open
        /// (or <paramref name="spokenIntro"/> if given). Up/Down arrows speak one line at a time, and Read Aloud,
        /// Copy and Close (Esc) buttons are included. Windows high-contrast themes are respected.
        /// </summary>
        private void ShowHelpDialog(string title, string body, string? spokenIntro = null)
        {
            bool highContrast = SystemParameters.HighContrast;

            var textBox = new TextBox
            {
                Text = body,
                IsReadOnly = true,
                IsReadOnlyCaretVisible = true,
                TextWrapping = TextWrapping.Wrap,
                AcceptsReturn = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontSize = 20,
                Padding = new Thickness(12),
                BorderThickness = new Thickness(0)
            };
            if (!highContrast)
            {
                textBox.Foreground = System.Windows.Media.Brushes.White;
                textBox.Background = System.Windows.Media.Brushes.Black;
                textBox.CaretBrush = OverlayWindow.AxisXColor;
                textBox.SelectionBrush = OverlayWindow.AxisYColor;
            }
            AutomationProperties.SetName(textBox, title);
            AutomationProperties.SetHelpText(textBox, "Use the Up and Down arrow keys to hear one line at a time.");

            Button MakeButton(string content, string name)
            {
                var b = new Button
                {
                    Content = content,
                    MinWidth = 110,
                    Padding = new Thickness(12, 6, 12, 6),
                    Margin = new Thickness(8, 0, 0, 0),
                    FontSize = 16
                };
                AutomationProperties.SetName(b, name);
                return b;
            }

            Button readButton = MakeButton("_Read Aloud", "Read aloud");
            Button copyButton = MakeButton("_Copy", "Copy text");
            Button closeButton = MakeButton("Close", "Close");
            closeButton.IsCancel = true;

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(12)
            };
            buttons.Children.Add(readButton);
            buttons.Children.Add(copyButton);
            buttons.Children.Add(closeButton);

            var layout = new DockPanel();
            DockPanel.SetDock(buttons, Dock.Bottom);
            layout.Children.Add(buttons);
            layout.Children.Add(textBox);

            var dialog = new Window
            {
                FontFamily = App.UiFont,
                Title = $"{title} â€“ CursorSight",
                Content = layout,
                Width = 760,
                Height = 600,
                MinWidth = 420,
                MinHeight = 300,
                ShowInTaskbar = false,
                ResizeMode = ResizeMode.CanResize,
                WindowStartupLocation = IsVisible ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen
            };
            if (IsVisible) dialog.Owner = this;
            AutomationProperties.SetName(dialog, title);

            readButton.Click += (_, _) => _speech.Speak(title + ". " + body);
            copyButton.Click += (_, _) =>
            {
                try
                {
                    Clipboard.SetText(body);
                    _speech.Speak("Copied to clipboard.");
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    _speech.Speak("The clipboard is busy. Try again.");
                }
            };
            closeButton.Click += (_, _) => dialog.Close();

            // Speak the line under the caret as the user arrows through the text (works without a screen reader).
            int lastLine = 0;
            textBox.SelectionChanged += (_, _) =>
            {
                if (!textBox.IsKeyboardFocused) return;
                int line = textBox.GetLineIndexFromCharacterIndex(textBox.CaretIndex);
                if (line < 0 || line == lastLine) return;
                lastLine = line;
                string lineText = (textBox.GetLineText(line) ?? string.Empty).Trim();
                _speech.Speak(lineText.Length == 0 ? "Blank." : lineText);
            };

            dialog.Loaded += (_, _) =>
            {
                textBox.CaretIndex = 0;
                textBox.Focus();
                // A screen reader reads the focused text itself (and Read Aloud stays available), so stay quiet then.
                if (!ScreenCaptureService.IsScreenReaderRunning()) _speech.Speak(spokenIntro ?? title + ". " + body);
            };
            dialog.Closed += (_, _) => _speech.Stop();
            dialog.ShowDialog();
        }

        private void OpenWithShell(string target)
        {
            try
            {
                using Process? _ = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
            {
                AnnounceMessage("Windows could not open that location.");
            }
        }
    }
}

