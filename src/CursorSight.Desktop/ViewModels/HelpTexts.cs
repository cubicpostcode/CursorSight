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

using System.Text;
using CursorSight.Core.Engine;
using CursorSight.Core.Platform;

namespace CursorSight.Desktop.ViewModels;

internal static class HelpTexts
{
    public static string QuickStart(string talkKey, string hereKey, string pauseKey) => $"""
        CursorSight tells you what is under the mouse pointer and where the pointer is.

        Move the pointer and let it rest. CursorSight says the position, then what is there.

        X goes from 0 percent at the left to 100 percent at the right. Y goes from 0 percent at the bottom to 100 percent at the top. Every screen has its own 0 to 100.

        Ticks sound as the pointer crosses the grid: left and right follow X, and the pitch rises with Y.

        In any app, press {hereKey} to hear what is here, and twice quickly to hear where you are. Press {pauseKey} to pause.

        To use your voice, choose Voice, Microphone, Push to Talk. Then press {talkKey}, wait for the sound, and say "what can I say".

        For descriptions of pictures and icons, choose Vision, Set Up Vision AI. CursorSight recommends what to install and where, and does the rest after one OK. After that, rest the pointer on a picture to hear what it shows.

        If something does not work, Help, Feature Status says what this computer supports and why.
        """;

    public static string Shortcuts(string talkKey, string hereKey, string pauseKey) => $"""
        In any app:
        {talkKey}: talk, when the microphone is on
        {hereKey}: what's here, with a description if it is a picture. Twice quickly: where am I
        {pauseKey}: pause or resume

        In the CursorSight window:
        F10 or Alt: menu bar
        Tab: move between Status, Position and Under Pointer
        Control+Space: where am I
        Control+R: read the text under the pointer
        Control+D: describe with local vision AI
        Control+P: pause or resume
        Escape: stop speaking
        F1: quick start
        """;

    public const string VoiceCommands = """
        Keys: tab, shift tab, enter, escape, space, up, down, left, right, home, end, page up, page down, backspace, delete. Add "twice" or "three times" to repeat.

        Move the pointer: "move left", "three pixels left", "move up five percent", "go to x 30 y 70", "go to center", "go to top left".

        Screens: "next screen", "left screen", "main screen", "screen two".

        Ask: "what's here", "where am I", "read here", "describe this", "repeat", "spell that".

        Act: "click", "double click", "right click", "close window", "open menu".

        CursorSight: "stop", "pause tracking", "resume tracking", "toggle rulers", "what can I say", "exit CursorSight".
        """;

    public static string FeatureStatus(CursorSightEngine engine)
    {
        var sb = new StringBuilder().AppendLine($"This is {engine.Platform.Name}.").AppendLine();
        foreach ((Capability c, CapabilityStatus s) in engine.Capabilities.All)
        {
            string level = s.Level switch { SupportLevel.Available => "working", SupportLevel.Limited => "working, with a limit", _ => "not available" };
            sb.AppendLine($"{CapabilityReport.Name(c)}: {level}.{(s.Detail.Length > 0 ? " " + s.Detail : string.Empty)}");
        }
        if (!engine.OcrAvailable) sb.AppendLine("Text recognition could not start on this computer.");
        foreach (string problem in engine.Platform.Shortcuts?.Problems ?? []) sb.AppendLine($"Another app already uses {problem}.");
        return sb.ToString();
    }

    public static string Privacy(string folder) => $"""
        Everything stays on this computer.

        There is no telemetry, no advertising and no account. Screen pictures are kept in memory only while they are examined, and are never saved.

        Password fields are never read: when the pointer is on one, CursorSight says so and does not look at the screen there.

        The microphone is off until you turn it on. Speech is recognized on this computer.

        The only network connection is to Ollama on this same computer, and only after you turn on local vision AI. Addresses on other computers and online models are refused.

        Your settings and a small error log are in {folder}.
        """;

    public static string About(string version) => $"""
        CursorSight {version}
        Copyright 2026 Cubic Postcode

        CursorSight is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version. It comes with no warranty.

        Source code: https://github.com/cubicpostcode/CursorSight
        """;
}
