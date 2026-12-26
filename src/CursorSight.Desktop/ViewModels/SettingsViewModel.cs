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

using CommunityToolkit.Mvvm.ComponentModel;
using CursorSight.Core.Engine;
using CursorSight.Core.Settings;

namespace CursorSight.Desktop.ViewModels;

/// <summary>The settings that are not in the menus. Every change applies at once, so it can be heard or seen immediately.</summary>
public sealed class SettingsViewModel(CursorSightEngine engine) : ObservableObject
{
    private const string DefaultVoice = "System default";
    private AppSettings S => engine.Settings;

    private void Apply(Action change)
    {
        change();
        engine.ApplySettings();
        OnPropertyChanged(string.Empty);
    }

    public IReadOnlyList<string> Voices { get; } = [DefaultVoice, .. engine.Platform.Speech?.GetVoiceNames() ?? []];
    public string Voice
    {
        get => Voices.Contains(S.VoiceName) ? S.VoiceName : DefaultVoice;
        set { if (value != null && value != Voice) Apply(() => S.VoiceName = value == DefaultVoice ? string.Empty : value); }
    }

    public decimal? SpeechRate { get => S.SpeechRate; set => Number(value, S.SpeechRate, v => S.SpeechRate = v); }
    public decimal? SpeechVolume { get => S.SpeechVolume; set => Number(value, S.SpeechVolume, v => S.SpeechVolume = v); }
    public decimal? TickVolume { get => S.TickVolume; set => Number(value, S.TickVolume, v => S.TickVolume = v); }
    public decimal? LineThickness { get => (decimal)S.LineThickness; set => Number(value, (int)S.LineThickness, v => S.LineThickness = v); }
    public decimal? OpacityPercent { get => (decimal)Math.Round(S.Opacity * 100); set => Number(value, (int)Math.Round(S.Opacity * 100), v => S.Opacity = v / 100.0); }

    private void Number(decimal? value, int current, Action<int> set)
    {
        if (value is { } v && (int)v != current) Apply(() => set((int)v));
    }

    public IReadOnlyList<RulerColorPreset> Colors { get; } =
        [RulerColorPreset.AxisColors, RulerColorPreset.Cyan, RulerColorPreset.Lime, RulerColorPreset.White, RulerColorPreset.Magenta];
    public RulerColorPreset Color { get => S.RulerColor; set { if (value != S.RulerColor) Apply(() => S.RulerColor = value); } }

    public bool CanHideFromCapture => engine.Platform.Overlay?.CanHideFromCapture == true;
    public bool HideRulersFromCapture { get => S.HideRulersFromCapture; set { if (value != S.HideRulersFromCapture) Apply(() => S.HideRulersFromCapture = value); } }

    public bool AutoDescribe { get => S.AutoDescribeOnLongDwell; set { if (value != S.AutoDescribeOnLongDwell) Apply(() => S.AutoDescribeOnLongDwell = value); } }
    public IReadOnlyList<string> Models { get; } = AppSettingsModels.Presets;
    public string? Model { get => S.OllamaModel; set { if (!string.IsNullOrWhiteSpace(value) && value != S.OllamaModel) Apply(() => S.OllamaModel = value); } }
    public string ModelDescription => AppSettingsModels.Describe(S.OllamaModel);
}
