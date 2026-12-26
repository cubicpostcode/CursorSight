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

namespace CursorSight.Core.Speech;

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

    /// <summary>Spoken key name → key id understood by IInputController.</summary>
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

    /// <summary>Fixed phrases → action.</summary>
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

    public static readonly string[] Directions = { "left", "right", "up", "down" };

    public static readonly Dictionary<string, (int X, int Y)> Places = new(StringComparer.Ordinal)
    {
        ["center"] = (50, 50),
        ["top left"] = (3, 97),
        ["top right"] = (97, 97),
        ["bottom left"] = (3, 3),
        ["bottom right"] = (97, 3)
    };

    public static readonly string[] ScreenPhrases =
    {
        "next screen", "previous screen", "left screen", "middle screen", "right screen", "top screen", "bottom screen",
        "main screen", "screen one", "screen two", "screen three", "screen four", "screen five", "screen six"
    };

    public static readonly int[] PixelAmounts = Enumerable.Range(1, 100).Concat(new[] { 150, 200, 250, 300, 400, 500 }).ToArray();

    private static readonly Dictionary<string, int> NumberLookup = BuildNumberLookup();

    /// <summary>English words for 0-999, e.g. 21 → "twenty one", 150 → "one hundred fifty".</summary>
    public static string NumberWords(int n)
    {
        if (n < 20) return Ones[n];
        if (n < 100) return Tens[n / 10] + (n % 10 > 0 ? " " + Ones[n % 10] : string.Empty);
        int rest = n % 100;
        return Ones[n / 100] + " hundred" + (rest > 0 ? " " + NumberWords(rest) : string.Empty);
    }

    public static IEnumerable<string> NumberForms(int n)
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

    /// <summary>
    /// Every command, for recognizers that learn from example sentences which word can follow which. Numbers in pairs are
    /// examples only: "go to x 30 y 70" is understood without being listed.
    /// </summary>
    public static IReadOnlyCollection<string> SamplePhrases()
    {
        var all = new SortedSet<string>(Words.Keys, StringComparer.Ordinal) { "center screen" };
        foreach (string key in KeyPhrases.Keys)
        {
            // Some vocabularies know "backspace" only as two words.
            foreach (string k in key == "backspace" ? new[] { key, "back space" } : [key])
            {
                all.UnionWith([k, "press " + k, k + " once", k + " twice"]);
                all.UnionWith(Enumerable.Range(2, 19).Select(n => $"{k} {NumberWords(n)} times"));
            }
        }
        foreach (string d in Directions)
        {
            all.Add("move " + d);
            foreach (string amount in PixelAmounts.SelectMany(n => NumberForms(n).Select(w => w + (n == 1 ? " pixel" : " pixels")))
                         .Concat(Enumerable.Range(1, 100).Select(n => NumberWords(n) + " percent")))
            {
                all.UnionWith([$"move {d} {amount}", $"{amount} {d}"]);
            }
        }
        all.UnionWith(Places.Keys.Select(p => "go to " + p));
        all.UnionWith(ScreenPhrases.Concat(ScreenPhrases.Select(s => "go to " + s)));
        for (int n = 0; n <= 100; n++) all.UnionWith([$"go to x {NumberWords(n)} y {NumberWords(100 - n)}", $"go to x {NumberWords(n)} y {NumberWords(n)}"]);
        return all;
    }

    /// <summary>Turns recognized text into a command, or null if it is not a CursorSight command.</summary>
    public static VoiceCommand? Parse(string? recognized)
    {
        string t = string.Join(' ', (recognized ?? string.Empty).ToLowerInvariant()
            .Split(new[] { ' ', '\t', ',', '.' }, StringSplitOptions.RemoveEmptyEntries)).Replace("back space", "backspace", StringComparison.Ordinal);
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
