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
using System.Security;
using System.Text;
using CursorSight.Core.Platform;
using CursorSight.Core.Settings;

namespace CursorSight.Core.Speech;

/// <summary>Wording shared by speech and the screen, so both always say the same thing.</summary>
public static class Phrases
{
    public const string WhatCanISay =
        "Say tab, enter, escape, what's here, or where am I. " +
        "To move: move left, three pixels left, five percent up, go to center, go to x 30 y 70, or next screen. " +
        "Also: click, right click, double click, repeat, spell that, describe this, close window, and stop. " +
        "The full list is in Help, Voice Commands List.";

    /// <summary>Collapses whitespace and cuts long text with an ellipsis.</summary>
    public static string Shorten(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        string t = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return t.Length <= max ? t : t[..max].TrimEnd() + "…";
    }

    public static string EnsureSentence(string text)
    {
        string t = text.Trim();
        return t.Length == 0 || t[^1] is '.' or '!' or '?' or '…' or ':' ? t : t + ".";
    }

    public static string Capitalize(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    public static string? Clue(CoordinateClueMode mode, int x, int y) => mode switch
    {
        CoordinateClueMode.Both => $"X {x}%, Y {y}%.",
        CoordinateClueMode.XOnly => $"X {x}%.",
        CoordinateClueMode.YOnly => $"Y {y}%.",
        _ => null
    };

    public static string Position(in CursorSnapshot snap) => $"X {snap.XPercent}%, Y {snap.YPercent}%";

    public static string EdgeName(int dirX, int dirY) =>
        dirX < 0 ? "Left edge" : dirX > 0 ? "Right edge" : dirY > 0 ? "Top edge" : "Bottom edge";

    /// <summary>"Save button", "Name edit, John", "Wrap text check box, checked". A password field never includes its value.</summary>
    public static string Element(AccessibleElement e)
    {
        string name = Shorten(e.Name, 150);
        string role = e.Role.Trim();
        if (e.IsProtected)
        {
            return EnsureSentence((name.Length > 0 ? name + ", password field" : "Password field") + ". Its content is not read");
        }
        string value = Shorten(e.Value, 150);
        if (name.Length == 0 && value.Length == 0) return string.Empty;

        var sb = new StringBuilder(name.Length > 0 ? name : value);
        if (!e.IsPlainText)
        {
            if (role.Length > 0) sb.Append(' ').Append(role);
            if (name.Length > 0 && value.Length > 0 && !string.Equals(name, value, StringComparison.Ordinal)) sb.Append(", ").Append(value);
        }
        if (e.State.Length > 0) sb.Append(", ").Append(e.State);
        return EnsureSentence(sb.ToString());
    }

    /// <summary>
    /// SSML 1.0 for an utterance. With pitch mapping, the coordinates are spoken higher near the top of the screen and
    /// lower near the bottom (plus or minus 20%).
    /// </summary>
    public static string ToSsml(Utterance u, string? language = null)
    {
        string coordinates = (u.Coordinates ?? string.Empty).Trim();
        string text = u.Text.Trim();
        var sb = new StringBuilder(256);
        sb.Append("<speak version=\"1.0\" xmlns=\"http://www.w3.org/2001/10/synthesis\"");
        if (!string.IsNullOrEmpty(language)) sb.Append(" xml:lang=\"").Append(Escape(language)).Append('"');
        sb.Append('>');
        if (coordinates.Length > 0)
        {
            if (u.PitchMap)
            {
                int pitch = (int)Math.Round((Math.Clamp(u.YPercent, 0, 100) - 50) * 0.4);
                sb.Append("<prosody pitch=\"").Append(pitch.ToString("+0;-0;+0", CultureInfo.InvariantCulture)).Append("%\">")
                  .Append(Escape(coordinates)).Append("</prosody>");
            }
            else
            {
                sb.Append(Escape(coordinates));
            }
            if (text.Length > 0) sb.Append(' ');
        }
        return sb.Append(Escape(text)).Append("</speak>").ToString();
    }

    public static string ToPlainText(Utterance u) => $"{u.Coordinates?.Trim()} {u.Text.Trim()}".Trim();

    private static string Escape(string text) => SecurityElement.Escape(text) ?? string.Empty;

    /// <summary>Letter-by-letter spelling with capitals and common symbols named, for codes, email addresses and names.</summary>
    public static string SpellOut(string text)
    {
        var sb = new StringBuilder();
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
}
