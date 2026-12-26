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
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CursorSight.Models;
using CursorSight.Services;

namespace CursorSight.Views
{
    /// <summary>
    /// Accessible customization dialog. Every change is written to the live settings, persisted immediately and
    /// live-applied through <see cref="MainWindow.ApplySettings"/>.
    /// </summary>
    public partial class SettingsWindow : Window
    {
        private readonly MainWindow _host;
        private readonly AppSettings _settings;
        private readonly CancellationTokenSource _cts = new();
        private readonly List<string> _detectedModels = new();
        private bool _loading;
        private bool _busy;

        public SettingsWindow(MainWindow host)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _settings = host.Settings;
            InitializeComponent();
            FontFamily = App.UiFont;

            PopulateVoices();
            PopulateModels();
            foreach (object item in MicCombo.Items)
            {
                if (item is ComboBoxItem { Tag: "PushToTalk" } ptt) ptt.Content = $"Push to talk: press {_host.TalkKeyShort}, then speak (recommended)";
            }
            RefreshFromSettings();

            Loaded += (_, _) =>
            {
                Tabs.Focus();
                if (!ScreenCaptureService.IsScreenReaderRunning()) _host.Speech.Speak("Settings. Use Control Tab to switch between categories.");
            };
            Closed += (_, _) =>
            {
                _cts.Cancel();
                _cts.Dispose();
            };
        }

        /// <summary>Reloads every control from the live settings without triggering change handlers.</summary>
        public void RefreshFromSettings()
        {
            _loading = true;
            try
            {
                SelectByTag(MicCombo, _settings.Microphone.ToString());
                SelectByTag(WrapCombo, _settings.EdgeWrap.ToString());
                DwellSlider.Value = _settings.DwellMs;
                CaptureSlider.Value = _settings.CaptureBoxPx;
                DiffSlider.Value = _settings.PixelDiffThreshold;
                PollSlider.Value = _settings.PollIntervalMs;

                ShowRulersCheck.IsChecked = _settings.ShowRulers;
                ShowCrosshairCheck.IsChecked = _settings.ShowCrosshair;
                HideCaptureCheck.IsChecked = _settings.HideRulersFromCapture;
                SelectByTag(ClueCombo, _settings.ClueMode.ToString());
                SelectByTag(GridCombo, _settings.GridStepPercent.ToString(CultureInfo.InvariantCulture));
                ThicknessSlider.Value = _settings.LineThickness;
                OpacitySlider.Value = Math.Round(_settings.Opacity * 100);
                SelectByTag(ColorCombo, _settings.RulerColor.ToString());

                SpeechCheck.IsChecked = _settings.EnableSpeech;
                SelectVoice(_settings.VoiceName);
                RateSlider.Value = _settings.SpeechRate;
                VolumeSlider.Value = _settings.SpeechVolume;
                PitchCheck.IsChecked = _settings.PitchMapYAxis;
                TicksCheck.IsChecked = _settings.AudioTicks;
                TickSlider.Value = _settings.TickVolume;

                UiaCheck.IsChecked = _settings.EnableUia;
                OcrCheck.IsChecked = _settings.EnableOcr;
                ColorCheck.IsChecked = _settings.EnableColorFallback;
                OllamaCheck.IsChecked = _settings.EnableOllama;
                AutoDescribeCheck.IsChecked = _settings.AutoDescribeOnLongDwell;
                LongDwellSlider.Value = _settings.LongDwellMs;
                if (!EndpointBox.IsKeyboardFocusWithin) EndpointBox.Text = _settings.OllamaEndpoint;
                if (!ModelCombo.IsKeyboardFocusWithin)
                {
                    EnsureModelListed(_settings.OllamaModel);
                    ModelCombo.Text = _settings.OllamaModel;
                }
                UpdateModelHint();
            }
            finally
            {
                _loading = false;
            }
        }

        // ------------------------------------------------------------------ population helpers

        private void PopulateVoices()
        {
            VoiceCombo.Items.Clear();
            IReadOnlyList<string> voices = _host.Speech.GetVoiceNames();
            if (voices.Count == 0)
            {
                VoiceCombo.Items.Add(new ComboBoxItem { Content = "(no voices available)", Tag = string.Empty });
                VoiceCombo.IsEnabled = false;
                return;
            }
            VoiceCombo.Items.Add(new ComboBoxItem { Content = "Windows default voice", Tag = string.Empty });
            foreach (string v in voices) VoiceCombo.Items.Add(new ComboBoxItem { Content = v, Tag = v });
        }

        private void PopulateModels()
        {
            string current = ModelCombo.Text;
            ModelCombo.Items.Clear();
            foreach (string m in AppSettings.PresetOllamaModels.Concat(_detectedModels).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                ModelCombo.Items.Add(m);
            }
            if (!string.IsNullOrWhiteSpace(current)) ModelCombo.Text = current;
        }

        private void EnsureModelListed(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return;
            if (!ModelCombo.Items.Cast<object>().Any(i => string.Equals(i as string, model, StringComparison.OrdinalIgnoreCase)))
            {
                ModelCombo.Items.Add(model);
            }
        }

        private void SelectVoice(string name)
        {
            foreach (object item in VoiceCombo.Items)
            {
                if (item is ComboBoxItem cbi && string.Equals(cbi.Tag as string, name ?? string.Empty, StringComparison.Ordinal))
                {
                    VoiceCombo.SelectedItem = cbi;
                    return;
                }
            }
            if (VoiceCombo.Items.Count > 0) VoiceCombo.SelectedIndex = 0;
        }

        private static void SelectByTag(ComboBox combo, string tag)
        {
            foreach (object item in combo.Items)
            {
                if (item is ComboBoxItem cbi && string.Equals(cbi.Tag as string, tag, StringComparison.Ordinal))
                {
                    combo.SelectedItem = cbi;
                    return;
                }
            }
        }

        private static string? SelectedTag(ComboBox combo) => (combo.SelectedItem as ComboBoxItem)?.Tag as string;

        private void Commit()
        {
            if (_loading) return;
            _host.ApplySettings();
        }

        // ------------------------------------------------------------------ change handlers

        private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_loading || !IsInitialized) return;
            if (ReferenceEquals(sender, DwellSlider)) _settings.DwellMs = (int)Math.Round(DwellSlider.Value);
            else if (ReferenceEquals(sender, CaptureSlider)) _settings.CaptureBoxPx = (int)Math.Round(CaptureSlider.Value);
            else if (ReferenceEquals(sender, DiffSlider)) _settings.PixelDiffThreshold = (int)Math.Round(DiffSlider.Value);
            else if (ReferenceEquals(sender, PollSlider)) _settings.PollIntervalMs = (int)Math.Round(PollSlider.Value);
            else if (ReferenceEquals(sender, ThicknessSlider)) _settings.LineThickness = ThicknessSlider.Value;
            else if (ReferenceEquals(sender, OpacitySlider)) _settings.Opacity = OpacitySlider.Value / 100.0;
            else if (ReferenceEquals(sender, RateSlider)) _settings.SpeechRate = (int)Math.Round(RateSlider.Value);
            else if (ReferenceEquals(sender, VolumeSlider)) _settings.SpeechVolume = (int)Math.Round(VolumeSlider.Value);
            else if (ReferenceEquals(sender, TickSlider)) _settings.TickVolume = (int)Math.Round(TickSlider.Value);
            else if (ReferenceEquals(sender, LongDwellSlider)) _settings.LongDwellMs = (int)Math.Round(LongDwellSlider.Value);
            else return;
            Commit();
        }

        private void Check_Click(object sender, RoutedEventArgs e)
        {
            if (_loading || sender is not CheckBox cb) return;
            bool value = cb.IsChecked == true;
            if (ReferenceEquals(cb, ShowRulersCheck)) _settings.ShowRulers = value;
            else if (ReferenceEquals(cb, ShowCrosshairCheck)) _settings.ShowCrosshair = value;
            else if (ReferenceEquals(cb, HideCaptureCheck)) _settings.HideRulersFromCapture = value;
            else if (ReferenceEquals(cb, SpeechCheck)) _settings.EnableSpeech = value;
            else if (ReferenceEquals(cb, PitchCheck)) _settings.PitchMapYAxis = value;
            else if (ReferenceEquals(cb, TicksCheck)) _settings.AudioTicks = value;
            else if (ReferenceEquals(cb, UiaCheck)) _settings.EnableUia = value;
            else if (ReferenceEquals(cb, OcrCheck)) _settings.EnableOcr = value;
            else if (ReferenceEquals(cb, ColorCheck)) _settings.EnableColorFallback = value;
            else if (ReferenceEquals(cb, OllamaCheck)) _settings.EnableOllama = value;
            else if (ReferenceEquals(cb, AutoDescribeCheck)) _settings.AutoDescribeOnLongDwell = value;
            else return;
            Commit();
            if (ReferenceEquals(cb, OllamaCheck) && value) _ = _host.CheckVisionReadyAsync();
        }

        private void Combo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || !IsInitialized) return;
            if (ReferenceEquals(sender, MicCombo) && Enum.TryParse(SelectedTag(MicCombo), out MicrophoneMode mic))
            {
                if (mic == _settings.Microphone) return;
                _host.SetMicrophoneMode(mic);
                RefreshFromSettings();
                return;
            }
            if (ReferenceEquals(sender, WrapCombo) && Enum.TryParse(SelectedTag(WrapCombo), out EdgeWrapMode wrap))
            {
                if (wrap == _settings.EdgeWrap) return;
                _host.SetEdgeWrap(wrap);
                return;
            }
            if (ReferenceEquals(sender, ClueCombo) && Enum.TryParse(SelectedTag(ClueCombo), out CoordinateClueMode mode))
            {
                _settings.ClueMode = mode;
            }
            else if (ReferenceEquals(sender, GridCombo) && int.TryParse(SelectedTag(GridCombo), out int step))
            {
                _settings.GridStepPercent = step;
            }
            else if (ReferenceEquals(sender, ColorCombo) && Enum.TryParse(SelectedTag(ColorCombo), out RulerColorPreset color))
            {
                _settings.RulerColor = color;
            }
            else if (ReferenceEquals(sender, VoiceCombo) && SelectedTag(VoiceCombo) is string voice)
            {
                _settings.VoiceName = voice;
                Commit();
                if (voice.Length > 0) _host.Speech.Speak($"Voice changed to {voice}.");
                return;
            }
            else
            {
                return;
            }
            Commit();
        }

        private void Endpoint_LostFocus(object sender, RoutedEventArgs e) => CommitEndpoint();

        private void Endpoint_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                CommitEndpoint();
                e.Handled = true;
            }
        }

        private void CommitEndpoint()
        {
            if (_loading) return;
            string text = EndpointBox.Text.Trim();
            if (!AppSettings.IsLocalEndpoint(text))
            {
                // Show what is actually in use, so Test and Download never act on an address other than the one on screen.
                EndpointBox.Text = _settings.OllamaEndpoint;
                SetOllamaStatus("CursorSight only uses Ollama on this PC, so the address must start with http://localhost or http://127.0.0.1, " +
                                "for example http://localhost:11434. The previous address is kept.", speak: true);
                return;
            }
            if (string.Equals(text.TrimEnd('/'), _settings.OllamaEndpoint, StringComparison.OrdinalIgnoreCase)) return;
            _settings.OllamaEndpoint = text;
            Commit();
            SetOllamaStatus("Endpoint saved.");
        }

        private void Model_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || !IsInitialized) return;
            if (ModelCombo.SelectedItem is string model) CommitModel(model);
        }

        private void Model_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            CommitModel(ModelCombo.Text);
        }

        private void CommitModel(string model)
        {
            string m = (model ?? string.Empty).Trim();
            if (m.Length == 0 || string.Equals(m, _settings.OllamaModel, StringComparison.Ordinal)) return;
            if (OllamaVisionService.IsCloudModel(m))
            {
                // Cloud models send the screen to someone else's servers: never allowed.
                SetOllamaStatus($"{m} is a cloud model that would send your screen over the internet. CursorSight only uses models that run on this PC.", speak: true);
                ModelCombo.Text = _settings.OllamaModel;
                return;
            }
            _settings.OllamaModel = m;
            Commit();
            UpdateModelHint();
        }

        private void UpdateModelHint()
        {
            string model = _settings.OllamaModel;
            ModelHint.Text = AppSettingsModels.DownloadSize(model) != null
                ? AppSettingsModels.Describe(model)
                : AppSettingsModels.Describe(model) + " CursorSight checks that it can see images during setup.";
        }

        private async void SetUp_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Close();
                await _host.SetUpVisionAsync();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                App.LogError(ex);
            }
        }

        // ------------------------------------------------------------------ Ollama buttons

        private async void Test_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            CommitEndpoint();
            SetBusy(true);
            SetOllamaStatus("Checking Ollamaâ€¦");
            try
            {
                OllamaStatus status = await _host.Ollama.CheckStatusAsync(_cts.Token);
                if (status.IsRunning)
                {
                    _detectedModels.Clear();
                    _detectedModels.AddRange(status.Models);
                    PopulateModels();
                    bool installed = status.Models.Any(m => ModelMatches(m, _settings.OllamaModel));
                    string message = status.Models.Count == 0
                        ? "Connected to Ollama. No models are installed yet."
                        : $"Connected to Ollama. Installed models: {string.Join(", ", status.Models)}.";
                    message += installed ? $" {_settings.OllamaModel} is ready." : $" {_settings.OllamaModel} is not downloaded yet; press Download Model or Set Up Vision AI.";
                    SetOllamaStatus(message, speak: true);
                }
                else
                {
                    SetOllamaStatus("Local vision is offline. " + (status.Error ?? string.Empty), speak: true);
                }
            }
            catch (OperationCanceledException)
            {
                // Window closed.
            }
            finally
            {
                if (!_cts.IsCancellationRequested) SetBusy(false);
            }
        }

        private async void Download_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            CommitEndpoint();
            CommitModel(ModelCombo.Text);
            string model = _settings.OllamaModel;
            if (OllamaVisionService.IsCloudModel(model)) return;
            if (!_host.ConfirmModelDownload(model, this)) return;

            SetBusy(true);
            PullProgress.Value = 0;
            PullProgress.Visibility = Visibility.Visible;
            SetOllamaStatus($"Downloading {model}â€¦");
            var progress = new Progress<int>(p =>
            {
                if (_cts.IsCancellationRequested) return;
                PullProgress.Value = p;
                OllamaStatusText.Text = $"Downloading {model}: {p}%";
            });

            try
            {
                bool ok = await _host.PullModelWithAnnouncementsAsync(model, progress);
                if (_cts.IsCancellationRequested) return;
                SetOllamaStatus(ok ? $"{model} is installed and ready." : "The download did not complete. Check that Ollama is running.");
                if (ok)
                {
                    EnsureModelListed(model);
                    if (!_detectedModels.Contains(model, StringComparer.OrdinalIgnoreCase)) _detectedModels.Add(model);
                }
            }
            finally
            {
                if (!_cts.IsCancellationRequested)
                {
                    PullProgress.Visibility = Visibility.Collapsed;
                    SetBusy(false);
                }
            }
        }

        private static bool ModelMatches(string installed, string wanted)
        {
            if (string.Equals(installed, wanted, StringComparison.OrdinalIgnoreCase)) return true;
            // Ollama reports untagged models as "name:latest".
            return !wanted.Contains(':') && string.Equals(installed, wanted + ":latest", StringComparison.OrdinalIgnoreCase);
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            TestButton.IsEnabled = !busy;
            DownloadButton.IsEnabled = !busy;
        }

        private void SetOllamaStatus(string message, bool speak = false)
        {
            OllamaStatusText.Text = message;
            if (speak) _host.Speech.Speak(message);
        }

        // ------------------------------------------------------------------ bottom buttons

        private void Reset_Click(object sender, RoutedEventArgs e)
        {
            if (!_host.ConfirmReset(this)) return;
            _host.ResetAllSettings();
            RefreshFromSettings();
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
    }
}

