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

using System.Diagnostics;
using Avalonia.Automation;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CursorSight.Core.Engine;
using CursorSight.Core.Geometry;
using CursorSight.Core.Platform;
using CursorSight.Core.Settings;
using CursorSight.Core.Speech;
using CursorSight.Core.Vision;

namespace CursorSight.Desktop.ViewModels;

/// <summary>Windows the view model can ask for.</summary>
public interface IDialogs
{
    void ShowText(string title, string text);
    void ShowSettings(SettingsViewModel settings);
    Task<bool> ConfirmAsync(string title, string question, string yes, bool focusYes = false);
    Task<SetupAnswer> AskSetupAsync(string title, string question, string yes, bool canChooseFolder);
    Task<string?> PickFolderAsync(string title);
    Task<string?> PickFileToOpenAsync(string title);
    Task<string?> PickFileToSaveAsync(string title, string suggestedName);
}

public sealed partial class MainViewModel : ObservableObject
{
    private readonly SettingsStore _store;
    private readonly IDialogs _dialogs;
    private int _positionPending;
    private CursorSnapshot _position;

    public MainViewModel(CursorSightEngine engine, SettingsStore store, IDialogs dialogs)
    {
        Engine = engine;
        _store = store;
        _dialogs = dialogs;
        Vision = new VisionSetup(engine, new VisionSetupHost(AskSetupAsync, title => Dispatcher.UIThread.InvokeAsync(() => _dialogs.PickFolderAsync(title))));
        Vision.ProgressChanged += () => Dispatcher.UIThread.Post(UpdateStatus);
        Status = engine.StatusText;
        Position = engine.Capabilities.Works(Capability.PointerTracking) ? "Waiting for the pointer" : "Not available. See Help, Feature Status";
        engine.PositionChanged += OnPosition;
        engine.ResultChanged += text => Dispatcher.UIThread.Post(() => Result = text);
        engine.UiRequested += r => Dispatcher.UIThread.Post(() => OnRequest(r));
        Menu = BuildMenu();
    }

    public CursorSightEngine Engine { get; }
    public VisionSetup Vision { get; }
    public IReadOnlyList<MenuNode> Menu { get; }
    private AppSettings S => Engine.Settings;

    [ObservableProperty] public partial string Status { get; set; }
    [ObservableProperty] public partial string Position { get; set; }
    [ObservableProperty] public partial string Result { get; set; } = "Nothing yet";

    /// <summary>
    /// When CursorSight is not speaking for itself, the user's screen reader is asked to read new results aloud. Never
    /// both, because two voices at once cannot be understood.
    /// </summary>
    public AutomationLiveSetting ResultLiveSetting =>
        S.EnableSpeech && Engine.Platform.Speech is { IsAvailable: true } ? AutomationLiveSetting.Off : AutomationLiveSetting.Polite;

    public event Action? ExitRequested, ShowRequested, HideRequested, OpenMenuRequested, SettingsChanged;

    // ------------------------------------------------------------------ engine events

    /// <summary>The pointer moves far more often than the screen redraws, so only the newest position is shown.</summary>
    private void OnPosition(CursorSnapshot snap)
    {
        lock (_store) _position = snap;
        if (Interlocked.Exchange(ref _positionPending, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _positionPending, 0);
            CursorSnapshot latest;
            lock (_store) latest = _position;
            Position = Phrases.Position(latest);
        }, DispatcherPriority.Background);
    }

    private void OnRequest(UiRequest request)
    {
        switch (request)
        {
            case UiRequest.OpenMenu:
                ShowRequested?.Invoke();
                OpenMenuRequested?.Invoke();
                Engine.Say("Menu bar. File menu. Use the arrow keys to explore.");
                break;
            case UiRequest.Exit: ExitRequested?.Invoke(); break;
            case UiRequest.SetUpVision: _ = Vision.RunAsync(); break;
            case UiRequest.OfferVision: _ = Vision.OfferAsync(Engine.VisionReason); break;
            case UiRequest.StatusChanged: Refresh(); break;
        }
    }

    private void UpdateStatus() => Status = Vision.Progress.Length > 0 ? $"{Engine.StatusText}. {Vision.Progress}" : Engine.StatusText;

    private void Refresh()
    {
        UpdateStatus();
        foreach (MenuNode node in Menu) node.Refresh();
        OnPropertyChanged(nameof(ResultLiveSetting));
        SettingsChanged?.Invoke();
    }

    public void ShortcutsRegistered()
    {
        if (Engine.Platform.Shortcuts is { Problems.Count: > 0 }) Status = Engine.StatusText + ". Some shortcuts are in use by another app: see Help, Feature Status";
    }

    // ------------------------------------------------------------------ menu

    private void Set(Action change)
    {
        change();
        Engine.ApplySettings();
    }

    private MenuNode Toggle(string header, Func<AppSettings, bool> get, Action<AppSettings, bool> set) =>
        MenuNode.Check(header, () => get(S), v => Set(() => set(S, v)));

    private MenuNode Choice<T>(string header, Func<AppSettings, T> get, Action<AppSettings, T> set, params (string, T)[] options) =>
        MenuNode.Choice(header, () => get(S), v => Set(() => set(S, v)), options);

    /// <remarks>An item must not use the letter of its own menu: that key press would open the menu and choose the item at once.</remarks>
    private IReadOnlyList<MenuNode> BuildMenu() =>
    [
        MenuNode.Menu("_File",
            MenuNode.Item("_Pause or Resume Tracking", Engine.TogglePause, "Ctrl+P"),
            MenuNode.Item("_Hide Window", () => HideRequested?.Invoke()),
            MenuNode.Item("_Reset All Settings...", () => _ = ResetAsync()),
            MenuNode.Separator(),
            MenuNode.Item("E_xit", () => ExitRequested?.Invoke())),
        MenuNode.Menu("_Rulers",
            Toggle("_Show Rulers", s => s.ShowRulers, (s, v) => s.ShowRulers = v),
            Toggle("Show _Crosshair", s => s.ShowCrosshair, (s, v) => s.ShowCrosshair = v),
            Toggle("_Position Ticks", s => s.AudioTicks, (s, v) => s.AudioTicks = v),
            Choice("Coordinate C_lues", s => s.ClueMode, (s, v) => s.ClueMode = v,
                ("_Both X and Y", CoordinateClueMode.Both), ("_X Only", CoordinateClueMode.XOnly), ("_Y Only", CoordinateClueMode.YOnly), ("_Off", CoordinateClueMode.Off)),
            Choice("_Grid Step", s => s.GridStepPercent, (s, v) => s.GridStepPercent = v,
                ("_5 Percent", 5), ("_10 Percent", 10), ("_20 Percent", 20), ("_25 Percent", 25)),
            Choice("Edge _Wrap", s => s.EdgeWrap, (s, v) => s.EdgeWrap = v,
                ("_Off", EdgeWrapMode.Off), ("_Left and Right Edges", EdgeWrapMode.LeftRight), ("_All Edges", EdgeWrapMode.AllEdges))),
        MenuNode.Menu("_Vision",
            MenuNode.Item("_Describe Under Pointer", () => Engine.DescribeHere(), "Ctrl+D"),
            MenuNode.Item("_Read Text Under Pointer", Engine.ReadHere, "Ctrl+R"),
            MenuNode.Separator(),
            Toggle("Name _Controls (Accessibility)", s => s.EnableUia, (s, v) => s.EnableUia = v),
            Toggle("Recognize _Text", s => s.EnableOcr, (s, v) => s.EnableOcr = v),
            Toggle("Name C_olors", s => s.EnableColorFallback, (s, v) => s.EnableColorFallback = v),
            MenuNode.Check("Use _Local Vision AI (Ollama)", () => S.EnableOllama, v =>
            {
                Set(() => S.EnableOllama = v);
                if (v) _ = Vision.CheckReadyAsync();
            }),
            MenuNode.Item("Set _Up Vision AI...", () => _ = Vision.RunAsync()),
            MenuNode.Separator(),
            Choice("Capture _Box Size", s => s.CaptureBoxPx, (s, v) => s.CaptureBoxPx = v,
                ("_150 Pixels", 150), ("_250 Pixels", 250), ("_350 Pixels", 350), ("_512 Pixels", 512)),
            Choice("D_well Delay", s => s.DwellMs, (s, v) => s.DwellMs = v,
                ("_150 Milliseconds", 150), ("_250 Milliseconds", 250), ("_400 Milliseconds", 400), ("_600 Milliseconds", 600))),
        MenuNode.Menu("V_oice",
            Toggle("Enable _Speech", s => s.EnableSpeech, (s, v) => s.EnableSpeech = v),
            Choice("_Microphone", s => s.Microphone, (s, v) => s.Microphone = v,
                ("_Off", MicrophoneMode.Off), ("_Push to Talk", MicrophoneMode.PushToTalk), ("_Always Listening (best with a headset)", MicrophoneMode.AlwaysListening)),
            MenuNode.Item("_Talk Now", Engine.TalkNow),
            Toggle("_Pitch Follows Height", s => s.PitchMapYAxis, (s, v) => s.PitchMapYAxis = v),
            MenuNode.Separator(),
            MenuNode.Item("_What's Here", Engine.WhatsHere),
            MenuNode.Item("Where Am _I", Engine.WhereAmI, "Ctrl+Space"),
            MenuNode.Item("Stop Spea_king", Engine.StopSpeaking, "Escape")),
        MenuNode.Menu("_Settings",
            MenuNode.Item("_More Settings...", () => _dialogs.ShowSettings(new SettingsViewModel(Engine))),
            MenuNode.Separator(),
            MenuNode.Item("_Export Settings...", () => _ = ExportAsync()),
            MenuNode.Item("_Import Settings...", () => _ = ImportAsync()),
            MenuNode.Item("_Open Settings Folder", OpenSettingsFolder)),
        MenuNode.Menu("_Help",
            MenuNode.Item("_Quick Start", () => _dialogs.ShowText("Quick Start", HelpTexts.QuickStart(TalkKey, HereKey, PauseKey)), "F1"),
            MenuNode.Item("_Keyboard Shortcuts", () => _dialogs.ShowText("Keyboard Shortcuts", HelpTexts.Shortcuts(TalkKey, HereKey, PauseKey))),
            MenuNode.Item("_Voice Commands List", () => _dialogs.ShowText("Voice Commands", HelpTexts.VoiceCommands)),
            MenuNode.Item("Feature _Status", () => _dialogs.ShowText("Feature Status", HelpTexts.FeatureStatus(Engine))),
            MenuNode.Item("_Privacy", () => _dialogs.ShowText("Privacy", HelpTexts.Privacy(_store.Folder))),
            MenuNode.Item("_About CursorSight", () => _dialogs.ShowText("About CursorSight", HelpTexts.About(Program.Version))))
    ];

    private string TalkKey => Engine.Platform.Shortcuts?.TalkKey ?? "not available";
    private string HereKey => Engine.Platform.Shortcuts?.WhatsHereKey ?? "not available";
    private string PauseKey => Engine.Platform.Shortcuts?.PauseKey ?? "not available";

    // ------------------------------------------------------------------ actions

    private async Task ResetAsync()
    {
        if (!await _dialogs.ConfirmAsync("Reset All Settings", "Reset every CursorSight setting to its default?", "Reset")) return;
        Set(() => S.CopyFrom(new AppSettings()));
        Engine.Say("All settings were reset.");
    }

    private async Task ExportAsync()
    {
        if (await _dialogs.PickFileToSaveAsync("Export Settings", SettingsStore.DefaultExportFileName) is not { } path) return;
        Engine.Say(_store.Export(S, path, out string? error) ? "Settings exported." : "Settings could not be exported. " + error);
    }

    private async Task ImportAsync()
    {
        if (await _dialogs.PickFileToOpenAsync("Import Settings") is not { } path) return;
        if (!SettingsStore.TryRead(path, out AppSettings? imported, out string? error))
        {
            Engine.Say("Settings were not imported. " + error);
            return;
        }
        Set(() => S.CopyFrom(imported!));
        Engine.Say("Settings imported.");
    }

    private void OpenSettingsFolder()
    {
        try { Process.Start(new ProcessStartInfo(_store.Folder) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { Engine.Say("The settings folder is " + _store.Folder); }
    }

    /// <summary>
    /// A setup question. Its button that goes on has the focus. A screen reader reads the question with that button;
    /// without one, CursorSight says it.
    /// </summary>
    private async Task<SetupAnswer> AskSetupAsync(string title, string question, string yes, bool canChooseFolder)
    {
        SetupAnswer answer = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ShowRequested?.Invoke();
            if (Engine.Platform.Accessibility?.IsScreenReaderRunning() != true) Engine.Say($"{question} Press Enter for {yes.Replace("_", string.Empty, StringComparison.Ordinal)}, or Escape to cancel.");
            return _dialogs.AskSetupAsync(title, question, yes, canChooseFolder);
        });
        Engine.StopSpeaking();
        return answer;
    }
}
