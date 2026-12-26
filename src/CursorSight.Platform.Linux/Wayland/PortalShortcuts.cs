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

using CursorSight.Core.Platform;

namespace CursorSight.Platform.Linux.Wayland;

/// <summary>System-wide shortcuts through the portal. The user confirms them once and may choose other keys.</summary>
internal sealed class PortalShortcuts : IGlobalShortcuts
{
    private static readonly (GlobalShortcut Shortcut, string Id, string Description, string Trigger, string Name)[] Wanted =
    [
        (GlobalShortcut.Talk, "talk", "Give a voice command", "CTRL+ALT+space", "Control+Alt+Space"),
        (GlobalShortcut.WhatsHere, "whats-here", "Say what is under the pointer", "CTRL+ALT+Return", "Control+Alt+Enter"),
        // Not Escape as on other systems: GNOME uses that itself, and takes the key without saying so.
        (GlobalShortcut.Pause, "pause", "Pause or resume CursorSight", "CTRL+ALT+p", "Control+Alt+P")
    ];

    private readonly PortalSession _portal;
    private readonly Dictionary<string, string> _bound;

    private PortalShortcuts(PortalSession portal, Dictionary<string, string> bound) => (_portal, _bound) = (portal, bound);

    public event Action<GlobalShortcut>? Pressed;

    public static async Task<PortalShortcuts?> TryOpenAsync()
    {
        if (await PortalSession.TryConnectAsync().ConfigureAwait(false) is not { } portal) return null;
        try
        {
            if (await portal.BindShortcutsAsync(Wanted.Select(w => (w.Id, w.Description, w.Trigger)), TimeSpan.FromMinutes(3)).ConfigureAwait(false) is { Count: > 0 } bound)
            {
                var shortcuts = new PortalShortcuts(portal, bound);
                await portal.WatchShortcutsAsync(shortcuts.OnPressed).ConfigureAwait(false);
                return shortcuts;
            }
        }
        catch (Exception ex) when (PortalSession.IsExpected(ex))
        {
        }
        portal.Dispose();
        return null;
    }

    private void OnPressed(string id)
    {
        foreach (var w in Wanted.Where(w => w.Id == id)) Pressed?.Invoke(w.Shortcut);
    }

    /// <summary>What the desktop says the user chose, or the usual keys if it does not say.</summary>
    private string KeyOf(int index) => _bound.GetValueOrDefault(Wanted[index].Id) is { Length: > 0 } keys ? Readable(keys) : Wanted[index].Name;

    public string TalkKey => KeyOf(0);
    public string WhatsHereKey => KeyOf(1);
    public string PauseKey => KeyOf(2);

    /// <summary>GNOME says "Press &lt;Control&gt;&lt;Alt&gt;space", which is no use to anyone who hears it.</summary>
    internal static string Readable(string keys)
    {
        string plain = keys.StartsWith("Press ", StringComparison.Ordinal) ? keys[6..] : keys;
        if (!plain.StartsWith('<')) return plain;
        return string.Join('+', plain.Split('<', '>').Where(k => k.Length > 0).Select(k => k == "Return" ? "Enter" : char.ToUpperInvariant(k[0]) + k[1..]));
    }

    public IReadOnlyList<string> Problems => Wanted.Where(w => !_bound.ContainsKey(w.Id)).Select(w => w.Name).ToList();

    /// <summary>Already done: the desktop asks before the window opens.</summary>
    public void Register() { }

    public void Dispose() => _portal.Dispose();
}
