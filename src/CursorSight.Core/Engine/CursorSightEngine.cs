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

using CursorSight.Core.Audio;
using CursorSight.Core.Diagnostics;
using CursorSight.Core.Platform;
using CursorSight.Core.Settings;
using CursorSight.Core.Speech;
using CursorSight.Core.Vision;
using SkiaSharp;

namespace CursorSight.Core.Engine;

/// <summary>Things only a user interface can do. The engine asks for them by raising <see cref="CursorSightEngine.UiRequested"/>.</summary>
public enum UiRequest { OpenMenu, Exit, SetUpVision, OfferVision, StatusChanged }

/// <summary>
/// CursorSight without a user interface: follows the pointer, inspects what is under it, speaks, and carries out voice
/// commands and shortcuts. Methods can be called from any thread. Events may arrive on any thread.
/// </summary>
public sealed partial class CursorSightEngine : IDisposable
{
    /// <summary>Square sent to vision AI: a little more context than the text box, still quick to process.</summary>
    private const int DescribeBoxPx = 448;

    /// <summary>For photos whose edges are not known.</summary>
    private const int PhotoBoxPx = 640;

    /// <summary>Why something is being announced, which decides whether coordinates are said and repeats are skipped.</summary>
    private enum Trigger { Dwell, Recheck, Command, ReadText, Describe, AutoDescribe, WhatsHere, WhereAmI, PixelMove }

    private readonly PlatformServices _platform;
    private readonly AppSettings _settings;
    private readonly Action<AppSettings> _save;
    private readonly InspectionPipeline _pipeline;
    private readonly ITextRecognizer _ocr;
    private readonly OllamaVisionService _vision;
    private readonly PointerTracker _tracker = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Lock _lock = new();

    private CancellationTokenSource? _inspection;
    private bool _inspectionIsDescribe;
    private CursorSnapshot? _ownMove;
    private CursorSnapshot? _lastInspected;
    private byte[]? _lastHash;
    private Task _loop = Task.CompletedTask;
    private volatile bool _paused;
    private volatile string _lastResult = string.Empty;
    private volatile string _lastHeard = string.Empty;
    private volatile string? _pendingScreenName;
    private long _suppressCrossCueUntil, _lastWhatsHere = long.MinValue / 2;
    private int _wrapPush;
    private (string Text, string Window, long At) _lastDescription = (string.Empty, string.Empty, 0);
    private (CursorSnapshot At, PixelRect? Area, long Until)? _picture;
    private bool _pictureHintGiven, _pictureProblemGiven;
    private bool _disposed;

    public CursorSightEngine(PlatformServices platform, AppSettings settings, Action<AppSettings> save, ITextRecognizer ocr)
    {
        _platform = platform;
        _settings = settings;
        _save = save;
        _ocr = ocr;
        _pipeline = new InspectionPipeline(platform.Accessibility, platform.Capture, ocr, () => _settings);
        _vision = new OllamaVisionService(() => _settings.OllamaEndpoint, () => _settings.OllamaModel);

        if (platform.Voice is { } voice)
        {
            voice.CommandRecognized += Execute;
            voice.ListeningChanged += OnListeningChanged;
            voice.Failed += OnVoiceFailed;
        }
        if (platform.Shortcuts is { } shortcuts) shortcuts.Pressed += OnShortcut;
        if (platform.Motion is { } motion) motion.Moved += OnRawMotion;
    }

    public event Action<CursorSnapshot>? PositionChanged;
    public event Action<string>? ResultChanged;
    public event Action<UiRequest>? UiRequested;

    public AppSettings Settings => _settings;
    public CapabilityReport Capabilities => _platform.Capabilities;
    public PlatformServices Platform => _platform;
    public OllamaVisionService Vision => _vision;
    public bool IsPaused => _paused;
    public bool OcrAvailable => _ocr.IsAvailable;

    public string StatusText
    {
        get
        {
            if (_paused) return "Paused";
            string mic = _platform.Voice switch
            {
                { IsListening: true } => ". Listening",
                { IsRunning: true } => ". Microphone ready",
                _ => string.Empty
            };
            return (_platform.Capabilities.Works(Capability.PointerTracking) ? "Tracking" : "Running, without pointer tracking") + mic;
        }
    }

    // ------------------------------------------------------------------ lifecycle

    public void Start()
    {
        ApplySettings();
        if (_platform.Pointer != null) _loop = Task.Run(() => TrackAsync(_lifetime.Token));
    }

    /// <summary>Applies the live settings to speech, the microphone and edge wrap, and saves them.</summary>
    public void ApplySettings()
    {
        _settings.Normalize();
        _platform.Speech?.Apply(_settings);
        _platform.Motion?.SetEnabled(_settings.EdgeWrap != EdgeWrapMode.Off);
        ApplyMicrophone(announce: true);
        _save(_settings);
        UiRequested?.Invoke(UiRequest.StatusChanged);
    }

    private bool ApplyMicrophone(bool announce)
    {
        string? error = "Voice commands are not available on this system yet.";
        if (_platform.Voice is { } voice)
        {
            if (voice.SetMode(_settings.Microphone, out error)) return true;
        }
        else if (_settings.Microphone == MicrophoneMode.Off)
        {
            return true;
        }
        _settings.Microphone = MicrophoneMode.Off;
        _platform.Voice?.SetMode(MicrophoneMode.Off, out _);
        if (announce) Say(error ?? "Microphone voice control is unavailable.");
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_platform.Voice is { } voice)
        {
            voice.CommandRecognized -= Execute;
            voice.ListeningChanged -= OnListeningChanged;
            voice.Failed -= OnVoiceFailed;
        }
        if (_platform.Shortcuts is { } shortcuts) shortcuts.Pressed -= OnShortcut;
        if (_platform.Motion is { } motion) motion.Moved -= OnRawMotion;
        CancelInspection();
        _lifetime.Cancel();
        try { _loop.Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { }
        _platform.Speech?.Stop();
        _ocr.Dispose();
        _platform.Dispose();
    }

    // ------------------------------------------------------------------ tracking

    private ScreenLayout Layout() => new(_platform.Pointer?.GetMonitors() ?? []);

    private CursorSnapshot? Snapshot(out ScreenLayout layout)
    {
        layout = Layout();
        return _platform.Pointer?.GetPosition() is PixelPoint p ? layout.Snapshot(p) : null;
    }

    private async Task TrackAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_settings.PollIntervalMs, ct).ConfigureAwait(false);
                if (!_paused && Snapshot(out ScreenLayout layout) is CursorSnapshot snap) Track(snap, layout, Environment.TickCount64);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                // One failed reading must not stop tracking.
                ErrorLog.Write(ex);
            }
        }
    }

    private void Track(in CursorSnapshot snap, ScreenLayout layout, long now)
    {
        AppSettings s = _settings;
        TrackerSignals signals = _tracker.Update(snap, now, s, ConsumeOwnMove(snap));

        if (signals.HasFlag(TrackerSignals.Moved)) PositionChanged?.Invoke(snap);
        if (signals.HasFlag(TrackerSignals.CrossedScreen))
        {
            if (now > Interlocked.Read(ref _suppressCrossCueUntil)) Cue(CueKind.ScreenCross);
            NameScreenNext(layout, snap);
        }
        if (signals.HasFlag(TrackerSignals.Tick)) Tick(snap);

        if ((signals & (TrackerSignals.Dwell | TrackerSignals.Recheck)) != 0)
        {
            bool dwell = signals.HasFlag(TrackerSignals.Dwell);
            ScreenCrop? crop = _pipeline.CaptureAround(snap, s.CaptureBoxPx);
            byte[]? hash = crop != null ? FrameTools.ComputeHash(crop.Bitmap) : null;
            bool moved = _lastInspected is not CursorSnapshot p || Math.Abs(p.X - snap.X) > 2 || Math.Abs(p.Y - snap.Y) > 2;
            // Without screen capture there is no picture to compare, so a resting pointer is inspected once.
            bool changed = hash != null && FrameTools.DiffPercent(_lastHash, hash) >= s.PixelDiffThreshold;
            if (((dwell && moved) || changed) && !IsBeingDescribed(snap))
            {
                (_lastInspected, _lastHash) = (snap, hash);
                Inspect(snap, crop, InspectMode.Standard, dwell ? Trigger.Dwell : Trigger.Recheck);
            }
            else
            {
                crop?.Dispose();
            }
        }
        if (signals.HasFlag(TrackerSignals.LongDwell) && s.EnableOllama && s.AutoDescribeOnLongDwell && !IsKnownPicture(snap, null)) Describe(snap, Trigger.AutoDescribe);
    }

    private bool ConsumeOwnMove(in CursorSnapshot snap)
    {
        lock (_lock)
        {
            if (_ownMove is not CursorSnapshot p || Math.Abs(p.X - snap.X) > 1 || Math.Abs(p.Y - snap.Y) > 1) return false;
            _ownMove = null;
            return true;
        }
    }

    private void NameScreenNext(ScreenLayout layout, in CursorSnapshot snap)
    {
        if (layout.ScreenOf(snap) is { Name.Length: > 0 } screen) _pendingScreenName = screen.Name;
    }

    /// <summary>Brings the pointer back on the other side once it has been pushed firmly past an outer edge.</summary>
    private void OnRawMotion(int dx, int dy)
    {
        if (_paused || _settings.EdgeWrap == EdgeWrapMode.Off || _platform.Pointer is not { } pointer) return;
        bool allEdges = _settings.EdgeWrap == EdgeWrapMode.AllEdges;
        bool horizontal = Math.Abs(dx) >= Math.Abs(dy);
        if ((!horizontal && !allEdges) || pointer.IsButtonDown() || Snapshot(out ScreenLayout layout) is not CursorSnapshot snap ||
            layout.EdgeWrapTarget(snap, horizontal ? Math.Sign(dx) : 0, horizontal ? 0 : Math.Sign(dy), allEdges) is not PixelPoint target)
        {
            _wrapPush = 0;
            return;
        }
        _wrapPush += Math.Abs(horizontal ? dx : dy);
        if (_wrapPush < 12) return;
        _wrapPush = 0;

        Interlocked.Exchange(ref _suppressCrossCueUntil, Environment.TickCount64 + 400);
        if (!pointer.MoveTo(target.X, target.Y)) return;
        Cue(CueKind.Wrap);
        if (Snapshot(out layout) is CursorSnapshot moved && !moved.IsSameScreen(snap)) NameScreenNext(layout, moved);
    }

    // ------------------------------------------------------------------ inspection

    /// <summary>Starts new work under the pointer and cancels the old. Returns null if the old work must not be interrupted.</summary>
    private CancellationTokenSource? BeginInspection(Trigger trigger)
    {
        CancellationTokenSource? previous;
        CancellationTokenSource next;
        lock (_lock)
        {
            // A description the user asked for is not cut off because something on screen changed. Moving the pointer, or
            // any command, still replaces it.
            if (_disposed || (_inspectionIsDescribe && _inspection != null && trigger is Trigger.Recheck or Trigger.AutoDescribe)) return null;
            previous = _inspection;
            _inspection = next = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _inspectionIsDescribe = trigger == Trigger.Describe;
        }
        TryCancel(previous);
        return next;
    }

    private void EndInspection(CancellationTokenSource cts)
    {
        lock (_lock)
        {
            if (ReferenceEquals(_inspection, cts)) _inspection = null;
        }
        cts.Dispose();
    }

    private void CancelInspection()
    {
        CancellationTokenSource? cts;
        lock (_lock) (cts, _inspection) = (_inspection, null);
        TryCancel(cts);
    }

    private static void TryCancel(CancellationTokenSource? cts)
    {
        try { cts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void Inspect(CursorSnapshot snap, ScreenCrop? crop, InspectMode mode, Trigger trigger)
    {
        if (BeginInspection(trigger) is not { } cts)
        {
            crop?.Dispose();
            return;
        }
        _ = Task.Run(async () =>
        {
            CancellationToken ct = cts.Token;
            try
            {
                using (crop)
                {
                    InspectionResult result = await _pipeline.InspectAsync(snap, crop, mode, ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    Announce(snap, result.Text, trigger);
                    if (result.IsPicture) await OnPictureAsync(snap, result.Area, trigger, cts).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Replaced by newer pointer activity or a command.
            }
            catch (Exception ex)
            {
                ErrorLog.Write(ex);
                if (trigger is not (Trigger.Dwell or Trigger.Recheck) && !ct.IsCancellationRequested) Say("Could not inspect this location.");
            }
            finally
            {
                EndInspection(cts);
            }
        });
    }

    // ------------------------------------------------------------------ pictures

    /// <summary>The same picture again: the pointer only drifted, or it moved inside a picture that was just described.</summary>
    private bool IsKnownPicture(in CursorSnapshot snap, PixelRect? area)
    {
        lock (_lock)
        {
            if (_picture is not { } p || Environment.TickCount64 > p.Until || !p.At.IsSameScreen(snap)) return false;
            return (area != null && area == p.Area) || (Math.Abs(p.At.X - snap.X) <= 40 && Math.Abs(p.At.Y - snap.Y) <= 40);
        }
    }

    /// <summary>A hand never holds a mouse quite still, and that must not start a description over and over.</summary>
    private bool IsBeingDescribed(in CursorSnapshot snap)
    {
        lock (_lock)
        {
            return _inspection != null && _inspectionIsDescribe && _picture is { } p && p.At.IsSameScreen(snap) &&
                Math.Abs(p.At.X - snap.X) <= 40 && Math.Abs(p.At.Y - snap.Y) <= 40;
        }
    }

    /// <summary>After the name of a picture: what it shows or, if vision AI is off, how to hear that.</summary>
    private async Task OnPictureAsync(CursorSnapshot snap, PixelRect? area, Trigger trigger, CancellationTokenSource cts)
    {
        bool asked = trigger == Trigger.WhatsHere;
        if (!asked && trigger is not (Trigger.Dwell or Trigger.Recheck or Trigger.Command)) return;
        if (!_settings.EnableOllama)
        {
            if (!asked && _pictureHintGiven) return;
            _pictureHintGiven = true;
            _platform.Speech?.Enqueue("This looks like a picture. To hear what pictures show, choose Set Up Vision AI in the Vision menu.");
            return;
        }
        if (!asked && IsKnownPicture(snap, area)) return;
        lock (_lock)
        {
            if (!ReferenceEquals(_inspection, cts)) return;
            _inspectionIsDescribe = true;
            _picture = (snap, area, long.MaxValue);
        }
        bool done = false;
        try
        {
            done = await DescribeAsync(snap, area, PhotoBoxPx, asked, wholePicture: true, cts.Token).ConfigureAwait(false);
        }
        finally
        {
            // Two minutes, so that coming back later describes it again.
            lock (_lock)
            {
                if (_picture is { } p && p.At == snap) _picture = done ? (snap, area, Environment.TickCount64 + 120_000) : null;
            }
        }
    }

    /// <summary>The description the user asked for, or the automatic one after a long rest.</summary>
    private void Describe(CursorSnapshot snap, Trigger trigger)
    {
        if (BeginInspection(trigger) is not { } cts) return;
        bool asked = trigger == Trigger.Describe;
        _ = Task.Run(async () =>
        {
            CancellationToken ct = cts.Token;
            try
            {
                AccessibleElement? element = await _pipeline.ElementAtAsync(snap.X, snap.Y, InspectionPipeline.ProbeTimeout, ct).ConfigureAwait(false);
                if (element is { IsProtected: true })
                {
                    if (asked) Say(Phrases.Element(element));
                    return;
                }
                await DescribeAsync(snap, element is { IsPicture: true } ? element.Bounds : null, DescribeBoxPx, asked, wholePicture: false, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Replaced by newer pointer activity or a command.
            }
            catch (Exception ex)
            {
                ErrorLog.Write(ex);
                if (asked && !ct.IsCancellationRequested) Say("Could not describe this location.");
            }
            finally
            {
                EndInspection(cts);
            }
        });
    }

    /// <summary>
    /// Streams a vision description and speaks each sentence as it arrives, with a soft sound until the first one. The
    /// caller has made sure that this is not a password field. Returns true if there was a description.
    /// </summary>
    private async Task<bool> DescribeAsync(CursorSnapshot snap, PixelRect? area, int box, bool asked, bool wholePicture, CancellationToken ct)
    {
        Timer? busy = new(_ => Cue(CueKind.Working), null, 1500, 1500);
        try
        {
            using ScreenCrop? crop = _pipeline.CapturePicture(snap, area, Math.Max(_settings.CaptureBoxPx, box));
            if (crop == null)
            {
                if (asked) Say("Could not capture the screen here.");
                return false;
            }

            ForegroundWindow front = _platform.Input?.GetForegroundWindow() ?? default;
            string window = front.IsOwn ? string.Empty : front.Title ?? string.Empty;
            (string Text, string Window, long At) last = _lastDescription;
            bool recent = window.Length > 0 && window == last.Window && Environment.TickCount64 - last.At < 120_000;
            string text = await _vision.DescribeStreamingAsync(crop.Bitmap, sentence =>
            {
                if (ct.IsCancellationRequested) return;
                Interlocked.Exchange(ref busy, null)?.Dispose();
                _platform.Speech?.Enqueue(sentence);
            }, ct, new VisionContext(crop.CursorX, crop.CursorY, window, recent ? last.Text : null, wholePicture),
                () => _platform.Speech?.Enqueue("Loading the vision model. This can take a minute.")).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            if (text.Length > 0)
            {
                _lastDescription = (text, window, Environment.TickCount64);
                _lastResult = _lastHeard = text;
                _pictureProblemGiven = false;
                ResultChanged?.Invoke(text);
                return true;
            }
            if (asked) Say("The vision model gave no description. Try again, or move the pointer a little.");
        }
        catch (OllamaUnavailableException ex)
        {
            if (ct.IsCancellationRequested) return false;
            if (asked && IsSetupProblem(ex)) OfferVision(VisionProblem(ex));
            else if (asked) Say(VisionProblem(ex));
            else if (!_pictureProblemGiven)
            {
                // Once, not at every picture.
                _pictureProblemGiven = true;
                _platform.Speech?.Enqueue("Pictures cannot be described now. " + VisionProblem(ex));
            }
        }
        finally
        {
            Interlocked.Exchange(ref busy, null)?.Dispose();
        }
        return false;
    }

    /// <summary>Why vision AI could not answer, set before <see cref="UiRequest.OfferVision"/> is raised.</summary>
    public string VisionReason { get; private set; } = string.Empty;

    /// <summary>Lets the app offer the guided setup. The app speaks the reason together with the question.</summary>
    private void OfferVision(string reason)
    {
        VisionReason = reason;
        if (UiRequested is { } ui) ui(UiRequest.OfferVision);
        else Say(reason);
    }

    /// <summary>True when the setup can fix it: Ollama does not run, or the model is missing.</summary>
    private static bool IsSetupProblem(OllamaUnavailableException ex) =>
        ex.InnerException is HttpRequestException || ex.Message.Contains("not found", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("not installed", StringComparison.OrdinalIgnoreCase);

    internal string VisionProblem(OllamaUnavailableException ex) =>
        ex.InnerException is HttpRequestException ? "Ollama, which runs vision AI, is not running."
        : ex.Message.Contains("not found", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("not installed", StringComparison.OrdinalIgnoreCase)
            ? $"The vision model {_settings.OllamaModel} is not downloaded yet."
            : Phrases.EnsureSentence(ex.Message);

    // ------------------------------------------------------------------ announcements

    private void Announce(in CursorSnapshot snap, string text, Trigger trigger)
    {
        if (trigger is Trigger.Recheck or Trigger.PixelMove && string.Equals(text, _lastResult, StringComparison.Ordinal)) return;

        string? coordinates = trigger switch
        {
            Trigger.WhereAmI => Phrases.Clue(CoordinateClueMode.Both, snap.XPercent, snap.YPercent),
            Trigger.Dwell or Trigger.Recheck or Trigger.Command => Phrases.Clue(_settings.ClueMode, snap.XPercent, snap.YPercent),
            _ => null
        };

        // Name the screen when asked, or once after the pointer moves onto another one.
        string screen = trigger == Trigger.WhereAmI ? Layout().ScreenOf(snap)?.Name ?? string.Empty : string.Empty;
        if (trigger is Trigger.Dwell or Trigger.Command or Trigger.PixelMove or Trigger.WhatsHere && _pendingScreenName is { } pending)
        {
            screen = pending;
            _pendingScreenName = null;
        }
        if (screen.Length > 0) coordinates = $"{Phrases.Capitalize(screen)}. {coordinates}".Trim();
        if (trigger is Trigger.WhatsHere or Trigger.WhereAmI && text.Length == 0) text = "Nothing identified here.";

        if (text.Length > 0) _lastResult = text;
        var utterance = new Utterance(text, coordinates, snap.YPercent, _settings.PitchMapYAxis);
        _lastHeard = Phrases.ToPlainText(utterance);
        if (_lastHeard.Length > 0) _platform.Speech?.Speak(utterance);
        ResultChanged?.Invoke(text.Length > 0 ? text : "Nothing identified.");
    }

    /// <summary>Speaks and shows a message, interrupting current speech.</summary>
    public void Say(string message)
    {
        _lastHeard = message;
        _platform.Speech?.Speak(new Utterance(message));
        ResultChanged?.Invoke(message);
    }

    /// <summary>The soft sound for work that takes a while.</summary>
    internal void PlayWorking() => Cue(CueKind.Working);

    private void Cue(CueKind kind, int minimum = 25)
    {
        if (_settings.TickVolume > 0 || kind is CueKind.ListenStart or CueKind.ListenStop)
        {
            _platform.Audio?.Play(ToneBuilder.BuildCueWav(kind, Math.Max(minimum, _settings.TickVolume)));
        }
    }

    private void Tick(in CursorSnapshot snap)
    {
        if (_settings.AudioTicks && _settings.TickVolume > 0)
        {
            _platform.Audio?.Play(ToneBuilder.BuildTickWav(snap.XPercent, snap.YPercent, _settings.TickVolume));
        }
    }
}
