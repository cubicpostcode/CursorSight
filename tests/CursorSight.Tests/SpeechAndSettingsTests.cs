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

using System.Xml.Linq;
using CursorSight.Core.Audio;
using CursorSight.Core.Platform;
using CursorSight.Core.Settings;
using CursorSight.Core.Speech;
using CursorSight.Core.Vision;

namespace CursorSight.Tests;

public class SpeechAndSettingsTests
{
    [Theory]
    [InlineData("tab", VoiceAction.Key, "tab", 1)]
    [InlineData("press shift tab three times", VoiceAction.Key, "shift tab", 3)]
    [InlineData("cancel", VoiceAction.Key, "escape", 1)]
    [InlineData("left twice", VoiceAction.Key, "left", 2)]
    [InlineData("What's here", VoiceAction.WhatsHere, "", 1)]
    [InlineData("close window", VoiceAction.CloseWindow, "", 1)]
    public void Commands_are_understood(string heard, VoiceAction action, string key, int count)
    {
        VoiceCommand c = VoiceGrammar.Parse(heard)!;
        Assert.Equal((action, key, count), (c.Action, c.Key, c.Count));
    }

    [Fact]
    public void Moves_are_understood()
    {
        Assert.Equal((VoiceAction.MovePixels, -1, 0, 3), Move("three pixels left"));
        Assert.Equal((VoiceAction.MovePercent, 0, 1, 25), Move("move up twenty five percent"));
        Assert.Equal((VoiceAction.MoveGrid, 1, 0, 0), Move("move right"));
        VoiceCommand go = VoiceGrammar.Parse("go to x thirty y seventy")!;
        Assert.Equal((VoiceAction.GoTo, 30, 70), (go.Action, go.X, go.Y));
        Assert.Equal("next screen", VoiceGrammar.Parse("go to next screen")!.Target);

        static (VoiceAction, int, int, int) Move(string t) => VoiceGrammar.Parse(t) is { } c ? (c.Action, c.DirX, c.DirY, c.Amount) : default;
    }

    [Fact]
    public void Every_sample_sentence_is_a_command()
    {
        Assert.DoesNotContain(VoiceGrammar.SamplePhrases(), p => VoiceGrammar.Parse(p) == null);
        Assert.Equal("backspace", VoiceGrammar.Parse("press back space twice")!.Key);
    }

    [Theory]
    [InlineData(""), InlineData(null), InlineData("hello there"), InlineData("go to x five"), InlineData("tab ninety times"), InlineData("move sideways")]
    public void Anything_else_is_ignored(string? heard) => Assert.Null(VoiceGrammar.Parse(heard));

    [Fact]
    public void Password_fields_never_speak_their_value()
    {
        string said = Phrases.Element(new AccessibleElement("PIN", "edit", "hunter2", IsProtected: true));
        Assert.DoesNotContain("hunter2", said);
        Assert.StartsWith("PIN, password field", said);
    }

    [Fact]
    public void Ssml_is_well_formed_and_pitch_follows_height()
    {
        var u = new Utterance("Save <all> & \"exit\"", "X 5%, Y 100%.", 100, PitchMap: true);
        XElement root = XElement.Parse(Phrases.ToSsml(u, "en-GB"));
        Assert.Equal("+20%", root.Elements().Single().Attribute("pitch")!.Value);
        Assert.EndsWith("Save <all> & \"exit\"", root.Value);
        Assert.Contains("pitch=\"-20%\"", Phrases.ToSsml(u with { YPercent = 0 }));
        Assert.Contains("pitch=\"+0%\"", Phrases.ToSsml(u with { YPercent = 50 }));
    }

    [Fact]
    public void Ticks_pan_with_x()
    {
        (int left, int right) = Energy(ToneBuilder.BuildTickWav(0, 50, 100));
        Assert.True(left > 1000 && right < 10);
        (left, right) = Energy(ToneBuilder.BuildTickWav(100, 50, 100));
        Assert.True(right > 1000 && left < 10);

        static (int, int) Energy(byte[] wav)
        {
            int l = 0, r = 0;
            for (int i = 44; i + 3 < wav.Length; i += 4)
            {
                l = Math.Max(l, Math.Abs((int)BitConverter.ToInt16(wav, i)));
                r = Math.Max(r, Math.Abs((int)BitConverter.ToInt16(wav, i + 2)));
            }
            return (l, r);
        }
    }

    [Fact]
    public void Settings_round_trip_and_damaged_files_give_defaults()
    {
        string folder = Directory.CreateTempSubdirectory("cursorsight-test").FullName;
        try
        {
            var store = new SettingsStore(folder);
            Assert.Equal(250, store.Load().DwellMs);
            Assert.True(store.Save(new AppSettings { DwellMs = 400, EdgeWrap = EdgeWrapMode.AllEdges }));
            Assert.Equal((400, EdgeWrapMode.AllEdges), (store.Load().DwellMs, store.Load().EdgeWrap));

            File.WriteAllText(store.FilePath, "{ \"DwellMs\": ");
            Assert.Equal(250, store.Load().DwellMs);
            File.WriteAllText(store.FilePath, "{ \"unrelated\": 1 }");
            Assert.False(SettingsStore.TryRead(store.FilePath, out _, out string? error));
            Assert.Contains("does not contain", error);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Settings_written_by_1_0_still_load()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """{ "EnableVoiceCommands": true, "RulerColor": "Yellow", "DwellMs": 99999, "OllamaEndpoint": "http://evil.example:11434" }""");
            Assert.True(SettingsStore.TryRead(path, out AppSettings? s, out _));
            Assert.Equal((MicrophoneMode.PushToTalk, RulerColorPreset.AxisColors, 2000), (s!.Microphone, s.RulerColor, s.DwellMs));
            Assert.Equal(AppSettings.DefaultOllamaEndpoint, s.OllamaEndpoint);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("http://localhost:11434", true), InlineData("http://127.0.0.1:1", true), InlineData("http://[::1]:11434", true)]
    [InlineData("http://192.168.1.5:11434", false), InlineData("http://localhost.evil.example", false), InlineData("http://user@localhost", false), InlineData("ftp://localhost", false)]
    public void Screen_images_only_go_to_this_computer(string endpoint, bool allowed) => Assert.Equal(allowed, AppSettings.IsLocalEndpoint(endpoint));

    [Fact]
    public async Task Cloud_models_are_refused_before_any_request()
    {
        var vision = new OllamaVisionService(() => "http://127.0.0.1:9", () => "qwen3-vl:235b-cloud");
        using var image = new SkiaSharp.SKBitmap(64, 64);
        var ex = await Assert.ThrowsAsync<OllamaUnavailableException>(() => vision.DescribeCropAsync(image, CancellationToken.None));
        Assert.Contains("online model", ex.Message);
    }
}
