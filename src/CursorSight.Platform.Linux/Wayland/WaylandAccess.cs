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
using CursorSight.Platform.Linux.AtSpi;

namespace CursorSight.Platform.Linux.Wayland;

/// <summary>What a Wayland desktop offers, what the user allowed, and how to say so.</summary>
internal sealed class WaylandAccess(Portals portals, bool ask)
{
    private string _problem = string.Empty;

    public Portals Portals => portals;
    public WaylandDesktop? Desktop { get; private set; }
    public PortalShortcuts? Shortcuts { get; private set; }

    public async Task AskAsync(AtSpiProbe probe, ISpeechOutput? speech)
    {
        (Desktop, _problem) = await WaylandDesktop.OpenAsync(PermissionFile.Default(), () => speech?.Speak(new Utterance(
            "CursorSight needs your permission to see the screen. Your desktop is asking now. Switch on Allow Remote Interaction, then press Share. " +
            "If you have more than one display, select them all first. What CursorSight sees never leaves this computer.")), probe.ActiveWindowAsync).ConfigureAwait(false);
        if (Desktop != null) Desktop.Closed += () => speech?.Enqueue("Your desktop has stopped sharing the screen with CursorSight. To use it again, close CursorSight and start it again.");
        else speech?.Enqueue(_problem);
        if (portals.GlobalShortcuts > 0) Shortcuts = await PortalShortcuts.TryOpenAsync().ConfigureAwait(false);
    }

    private const string WillAsk = "Your desktop asks for your permission when CursorSight starts.";

    private CapabilityStatus Missing(string portal) => CapabilityStatus.Unavailable($"On Wayland, this needs version 2 of the {portal} portal, which your desktop does not offer. An X11 session works.");

    public CapabilityStatus Screen =>
        !portals.CanShareScreen ? Missing("RemoteDesktop")
        : !ask ? CapabilityStatus.Limited(WillAsk)
        : Desktop != null ? CapabilityStatus.Available : CapabilityStatus.Unavailable(_problem);

    public CapabilityStatus Control =>
        Screen.Level == SupportLevel.Unavailable || Desktop is null or { CanControl: true } ? Screen
        : CapabilityStatus.Unavailable("Allow Remote Interaction was not switched on when your desktop asked. To change that, forget CursorSight in your desktop's privacy settings, then start it again.");

    public CapabilityStatus Keys =>
        portals.GlobalShortcuts == 0 ? CapabilityStatus.Unavailable("On Wayland, this needs the GlobalShortcuts portal, which your desktop does not offer.")
        : !ask ? CapabilityStatus.Limited(WillAsk)
        : Shortcuts != null ? CapabilityStatus.Available : CapabilityStatus.Unavailable("Your desktop did not give CursorSight its shortcuts.");
}
