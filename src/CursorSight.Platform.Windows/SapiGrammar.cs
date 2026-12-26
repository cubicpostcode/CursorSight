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
using CursorSight.Core.Speech;

namespace CursorSight.Platform.Windows;

/// <summary>The shared command vocabulary as a Windows speech recognition grammar.</summary>
internal static class SapiGrammar
{
    private static Choices Numbers(IEnumerable<int> values) => new(values.SelectMany(VoiceGrammar.NumberForms).Distinct().ToArray());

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
        var keys = new Choices(VoiceGrammar.KeyPhrases.Keys.ToArray());
        var repeat = new Choices(
            new GrammarBuilder("once"),
            new GrammarBuilder("twice"),
            Seq(Numbers(Enumerable.Range(2, 19)), "times"));
        var direction = new Choices(VoiceGrammar.Directions);
        var pixelUnit = new Choices("pixel", "pixels");
        var pixels = Numbers(VoiceGrammar.PixelAmounts);
        var percents = Numbers(Enumerable.Range(1, 100));
        var coordinate = Numbers(Enumerable.Range(0, 101));

        var all = new Choices(
            Seq(Optional(new GrammarBuilder("press")), keys, Optional(new GrammarBuilder(repeat))),
            Seq("move", direction),
            Seq("move", direction, pixels, pixelUnit),
            Seq(pixels, pixelUnit, direction),
            Seq("move", direction, percents, "percent"),
            Seq(percents, "percent", direction),
            Seq("go to", new Choices(VoiceGrammar.Places.Keys.ToArray())),
            new GrammarBuilder("center screen"),
            Seq("go to x", coordinate, "y", coordinate),
            Seq(Optional(new GrammarBuilder("go to")), new Choices(VoiceGrammar.ScreenPhrases)),
            new GrammarBuilder(new Choices(VoiceGrammar.Words.Keys.ToArray())));

        var root = new GrammarBuilder(all) { Culture = culture };
        return new Grammar(root) { Name = "CursorSightCommands" };
    }
}
