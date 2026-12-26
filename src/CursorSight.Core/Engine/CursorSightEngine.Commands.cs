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

namespace CursorSight.Core.Engine;

/// <content>Shortcuts, menu actions and voice commands.</content>
public sealed partial class CursorSightEngine
{
    private const string PointerUnavailable = "The pointer position is not available on this system.";
    private static readonly string[] OrdinalWords = ["one", "two", "three", "four", "five", "six"];
    private Action? _pendingConfirm;
    private long _pendingConfirmUntil;

    // ------------------------------------------------------------------ actions

    public void SetPaused(bool paused)
    {
        _paused = paused;
        if (paused) CancelInspection();
        Say(paused ? "Tracking paused." : "Tracking resumed.");
        UiRequested?.Invoke(UiRequest.StatusChanged);
    }

    public void TogglePause() => SetPaused(!_paused);

    /// <summary>What is under the pointer or, where the system hides the pointer, what has keyboard focus.</summary>
    public void WhatsHere()
    {
        if (Snapshot(out _) is CursorSnapshot snap) Inspect(snap, null, InspectMode.Standard, Trigger.WhatsHere);
        else ReadFocus(TimeSpan.Zero, sayIfNothing: true);
    }

    public void WhereAmI()
    {
        if (Snapshot(out _) is CursorSnapshot snap) Inspect(snap, null, InspectMode.Standard, Trigger.WhereAmI);
        else Say(PointerUnavailable);
    }

    public void ReadHere()
    {
        if (Snapshot(out _) is CursorSnapshot snap) Inspect(snap, null, InspectMode.ReadText, Trigger.ReadText);
        else Say(PointerUnavailable);
    }

    /// <param name="interrupt">False lets what is being said finish first.</param>
    public void DescribeHere(bool interrupt = true)
    {
        if (!_settings.EnableOllama) OfferVision("Vision AI is not set up or is switched off.");
        else if (Snapshot(out _) is not CursorSnapshot snap) Say(PointerUnavailable);
        else
        {
            if (interrupt) StopSpeaking();
            Describe(snap, Trigger.Describe);
        }
    }

    public void StopSpeaking() => _platform.Speech?.Stop();

    public void ToggleRulers()
    {
        _settings.ShowRulers = !_settings.ShowRulers;
        ApplySettings();
        Say(_settings.ShowRulers ? "Rulers on." : "Rulers off.");
    }

    /// <summary>The talk shortcut: listen for one command, or mute and unmute in always-listening mode.</summary>
    public void TalkNow()
    {
        if (_platform.Voice is not { } voice)
        {
            Say(_platform.Capabilities[Capability.VoiceCommands] is { Detail.Length: > 0 } status ? status.Detail : "Voice commands are not available.");
            return;
        }
        if (_settings.Microphone == MicrophoneMode.Off)
        {
            Say("The microphone is off. Open the Voice menu, choose Microphone, then Push to Talk.");
            return;
        }
        if (!voice.IsRunning && !ApplyMicrophone(announce: true)) return;
        CancelInspection();
        StopSpeaking();
        if (!voice.Toggle() && _settings.Microphone == MicrophoneMode.AlwaysListening) Say("Microphone muted.");
        UiRequested?.Invoke(UiRequest.StatusChanged);
    }

    private void OnShortcut(GlobalShortcut shortcut)
    {
        switch (shortcut)
        {
            case GlobalShortcut.Talk:
                TalkNow();
                break;
            case GlobalShortcut.Pause:
                TogglePause();
                break;
            case GlobalShortcut.WhatsHere:
                // Pressing it twice quickly asks for the position as well.
                long now = Environment.TickCount64;
                bool second = now - _lastWhatsHere < 500;
                _lastWhatsHere = second ? long.MinValue / 2 : now;
                if (second) WhereAmI();
                else WhatsHere();
                break;
        }
    }

    private void OnListeningChanged(bool on)
    {
        Cue(on ? CueKind.ListenStart : CueKind.ListenStop, minimum: 30);
        UiRequested?.Invoke(UiRequest.StatusChanged);
    }

    private void OnVoiceFailed(string message)
    {
        _settings.Microphone = MicrophoneMode.Off;
        _save(_settings);
        UiRequested?.Invoke(UiRequest.StatusChanged);
        Say(message);
    }

    // ------------------------------------------------------------------ voice commands

    public void Execute(VoiceCommand c)
    {
        try
        {
            if (c.Action is not (VoiceAction.Yes or VoiceAction.No)) _pendingConfirm = null;
            switch (c.Action)
            {
                case VoiceAction.Key: PressKey(c.Key, c.Count); break;
                case VoiceAction.MoveGrid: MoveStep(c.DirX, c.DirY, _settings.GridStepPercent); break;
                case VoiceAction.MovePercent: MoveStep(c.DirX, c.DirY, c.Amount); break;
                case VoiceAction.MovePixels: MovePixels(c.DirX, c.DirY, c.Amount); break;
                case VoiceAction.GoTo:
                    if (Snapshot(out _) is CursorSnapshot snap) MoveToPercent(snap.Screen, c.X, c.Y);
                    else Say(PointerUnavailable);
                    break;
                case VoiceAction.Screen: GoToScreen(c.Target); break;
                case VoiceAction.WhatsHere: WhatsHere(); break;
                case VoiceAction.WhereAmI: WhereAmI(); break;
                case VoiceAction.ReadHere: ReadHere(); break;
                case VoiceAction.Describe: DescribeHere(); break;
                case VoiceAction.Click:
                case VoiceAction.DoubleClick:
                case VoiceAction.RightClick: _ = ClickAsync(c.Action); break;
                case VoiceAction.Repeat: SayAgain(_lastHeard, "Nothing to repeat yet.", spell: false); break;
                case VoiceAction.Spell: SayAgain(_lastResult.Length > 0 ? _lastResult : _lastHeard, "Nothing to spell yet.", spell: true); break;
                case VoiceAction.Stop: StopSpeaking(); break;
                case VoiceAction.CloseWindow: CloseWindow(); break;
                case VoiceAction.ExitApp: ConfirmExit(); break;
                case VoiceAction.WhatCanISay: Say(Phrases.WhatCanISay); break;
                case VoiceAction.ToggleRulers: ToggleRulers(); break;
                case VoiceAction.Pause: SetPaused(true); break;
                case VoiceAction.Resume: SetPaused(false); break;
                case VoiceAction.OpenMenu: UiRequested?.Invoke(UiRequest.OpenMenu); break;
                case VoiceAction.SetUpVision: UiRequested?.Invoke(UiRequest.SetUpVision); break;
                case VoiceAction.Yes: Answer(true); break;
                case VoiceAction.No: Answer(false); break;
            }
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex);
            Say("That command did not work.");
        }
    }

    private void SayAgain(string text, string ifEmpty, bool spell)
    {
        // Spoken only: repeating must not replace what will be repeated next.
        if (text.Length == 0) Say(ifEmpty);
        else _platform.Speech?.Speak(new Utterance(spell ? Phrases.SpellOut(text) : text));
    }

    private void ConfirmExit()
    {
        _pendingConfirm = () => UiRequested?.Invoke(UiRequest.Exit);
        _pendingConfirmUntil = Environment.TickCount64 + 15_000;
        Say("Exit CursorSight? Say yes or no.");
        _platform.Voice?.ListenAfterSpeech();
    }

    private void Answer(bool yes)
    {
        Action? action = _pendingConfirm;
        _pendingConfirm = null;
        if (action == null || Environment.TickCount64 > _pendingConfirmUntil) return;
        if (yes) action();
        else Say("Cancelled.");
    }

    // ------------------------------------------------------------------ pointer moves

    /// <summary>Moves the pointer, remembers that the move was CursorSight's own, and announces what is there.</summary>
    private void Arrive(in CursorSnapshot target, Trigger trigger)
    {
        lock (_lock) _ownMove = target;
        PositionChanged?.Invoke(target);
        StopSpeaking();
        Inspect(target, null, InspectMode.Standard, trigger);
    }

    private bool MoveToPercent(PixelRect screen, int xPercent, int yPercent, bool tick = true)
    {
        CursorSnapshot target = ScreenLayout.AtPercent(screen, xPercent, yPercent);
        if (_platform.Pointer?.MoveTo(target.X, target.Y) != true)
        {
            Say("Could not move the pointer.");
            return false;
        }
        if (tick) Tick(target);
        Arrive(target, Trigger.Command);
        return true;
    }

    /// <summary>
    /// Percent and grid moves stop at the screen edge first (with the edge sound). Asking again at the edge moves onto the
    /// neighbouring screen, if there is one, so you never land on another screen by accident.
    /// </summary>
    private void MoveStep(int dirX, int dirY, int amount)
    {
        if (Snapshot(out ScreenLayout layout) is not CursorSnapshot snap)
        {
            Say(PointerUnavailable);
            return;
        }
        int dir = dirX != 0 ? dirX : dirY;
        int current = dirX != 0 ? snap.XPercent : snap.YPercent;
        int target = Math.Clamp(current + dir * amount, 0, 100);
        if (target != current)
        {
            if (target != current + dir * amount) Cue(CueKind.Edge);
            MoveToPercent(snap.Screen, dirX != 0 ? target : snap.XPercent, dirY != 0 ? target : snap.YPercent, tick: target == current + dir * amount);
            return;
        }

        // Percentages grow upwards; screen pixels grow downwards.
        if (layout.Neighbour(snap, dirX, -dirY) is ScreenInfo next)
        {
            _pendingScreenName = next.Name;
            if (MoveToPercent(next.Bounds, dirX > 0 ? 0 : dirX < 0 ? 100 : snap.XPercent, dirY > 0 ? 0 : dirY < 0 ? 100 : snap.YPercent, tick: false))
            {
                Cue(CueKind.ScreenCross);
            }
            return;
        }
        SayEdge(layout, snap, dirX, dirY);
    }

    private void SayEdge(ScreenLayout layout, in CursorSnapshot snap, int dirX, int dirY)
    {
        Cue(CueKind.Edge);
        string name = layout.ScreenOf(snap)?.Name ?? string.Empty;
        Say(Phrases.EdgeName(dirX, dirY) + (name.Length > 0 ? " of the " + name : string.Empty) + ".");
    }

    /// <summary>
    /// Fine moves: "three pixels left". They follow display scaling, so a move looks the same size on every screen, flow
    /// naturally across screens, and speak only when what is under the pointer changes.
    /// </summary>
    private void MovePixels(int dirX, int dirY, int amount)
    {
        if (Snapshot(out ScreenLayout layout) is not CursorSnapshot snap)
        {
            Say(PointerUnavailable);
            return;
        }
        int step = Math.Max(1, (int)Math.Round(amount * (layout.ScreenOf(snap)?.Scale ?? 1.0)));
        int x = snap.X + dirX * step, y = snap.Y - dirY * step;
        if (_platform.Pointer?.MoveTo(x, y) != true || Snapshot(out layout) is not CursorSnapshot moved)
        {
            Say("Could not move the pointer.");
            return;
        }
        if (moved.X == snap.X && moved.Y == snap.Y)
        {
            SayEdge(layout, snap, dirX, dirY);
            return;
        }
        if (!moved.IsSameScreen(snap))
        {
            Cue(CueKind.ScreenCross);
            NameScreenNext(layout, moved);
        }
        else if (moved.X != x || moved.Y != y) Cue(CueKind.Edge);
        else Tick(moved);
        Arrive(moved, Trigger.PixelMove);
    }

    /// <summary>"next screen", "left screen", "screen two", "main screen": the same percentages on that screen.</summary>
    private void GoToScreen(string target)
    {
        if (Snapshot(out ScreenLayout layout) is not CursorSnapshot snap)
        {
            Say(PointerUnavailable);
            return;
        }
        IReadOnlyList<ScreenInfo> screens = layout.Screens;
        if (screens.Count < 2)
        {
            Say("There is only one screen.");
            return;
        }
        int index = layout.ScreenOf(snap)?.Index ?? 0;
        int wanted = target switch
        {
            "next screen" => (index + 1) % screens.Count,
            "previous screen" => (index - 1 + screens.Count) % screens.Count,
            "main screen" => screens.FirstOrDefault(s => s.IsPrimary, screens[0]).Index,
            _ when target.StartsWith("screen ", StringComparison.Ordinal) => Array.IndexOf(OrdinalWords, target[7..]),
            _ => screens.Where(s => s.Name == target).Select(s => s.Index).DefaultIfEmpty(-1).First()
        };
        if (wanted < 0 || wanted >= screens.Count)
        {
            Say($"There is no {target}. This computer has {screens.Count} screens: {string.Join(", ", screens.Select(s => s.Name))}.");
            return;
        }
        _pendingScreenName = screens[wanted].Name;
        if (MoveToPercent(screens[wanted].Bounds, snap.XPercent, snap.YPercent, tick: false) && wanted != index) Cue(CueKind.ScreenCross);
    }

    // ------------------------------------------------------------------ keys and clicks

    private const string NoKeys = "That window can't receive keys from CursorSight. It may be running as administrator.";

    private void PressKey(string key, int count)
    {
        if (_platform.Input is not { } input)
        {
            Say("CursorSight cannot press keys on this system.");
            return;
        }
        if (!input.GetForegroundWindow().CanReceive)
        {
            Say(NoKeys);
            return;
        }
        CancelInspection();
        StopSpeaking();
        if (!input.PressKey(key, count))
        {
            Say("The key press was blocked.");
            return;
        }
        // A screen reader announces the new focus itself.
        if (_platform.Accessibility?.IsScreenReaderRunning() == false) ReadFocus(TimeSpan.FromMilliseconds(250), sayIfNothing: false);
    }

    private void ReadFocus(TimeSpan delay, bool sayIfNothing) => _ = Task.Run(async () =>
    {
        try
        {
            await Task.Delay(delay, _lifetime.Token).ConfigureAwait(false);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            limit.CancelAfter(1500);
            AccessibleElement? e = _platform.Accessibility is { } a ? await a.FocusedAsync(limit.Token).ConfigureAwait(false) : null;
            string text = e != null ? Phrases.Element(e) : string.Empty;
            if (text.Length > 0) Say(text);
            else if (sayIfNothing) Say("Nothing identified here.");
        }
        catch (OperationCanceledException)
        {
            if (sayIfNothing && !_lifetime.IsCancellationRequested) Say("Nothing identified here.");
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex);
        }
    });

    /// <summary>Clicks at the pointer and says what was clicked, for example "Clicked Save button."</summary>
    private async Task ClickAsync(VoiceAction kind)
    {
        try
        {
            CancelInspection();
            StopSpeaking();
            if (_platform.Input is not { } input || Snapshot(out _) is not CursorSnapshot snap)
            {
                Say("CursorSight cannot click on this system.");
                return;
            }
            AccessibleElement? element = await _pipeline.ElementAtAsync(snap.X, snap.Y, TimeSpan.FromMilliseconds(400), _lifetime.Token).ConfigureAwait(false);
            bool ok = input.Click(kind == VoiceAction.RightClick ? PointerButton.Right : PointerButton.Left, kind == VoiceAction.DoubleClick ? 2 : 1);
            string verb = kind switch
            {
                VoiceAction.DoubleClick => "Double-clicked",
                VoiceAction.RightClick => "Right-clicked",
                _ => "Clicked"
            };
            string name = element is { IsContainer: false } ? Phrases.Element(element).TrimEnd('.') : string.Empty;
            Say(!ok ? "The click was blocked." : name.Length == 0 ? verb + "." : $"{verb} {name}.");
        }
        catch (OperationCanceledException)
        {
            // Closing.
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex);
        }
    }

    /// <summary>Names the window, then closes it. Never closes the desktop; asks before closing CursorSight.</summary>
    private void CloseWindow()
    {
        if (_platform.Input is not { } input)
        {
            Say("CursorSight cannot close windows on this system.");
            return;
        }
        ForegroundWindow front = input.GetForegroundWindow();
        if (front.IsOwn) ConfirmExit();
        else if (front.IsDesktop || string.IsNullOrEmpty(front.Title)) Say("There is no window to close.");
        else if (!front.CanReceive) Say(NoKeys);
        else
        {
            CancelInspection();
            Say($"Closing {Phrases.Shorten(front.Title, 80)}.");
            if (!input.PressKey("close window", 1)) Say("The window could not be closed.");
        }
    }
}
