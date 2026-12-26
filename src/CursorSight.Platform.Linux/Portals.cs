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

using CursorSight.Platform.Linux.AtSpi;
using Tmds.DBus.Protocol;

namespace CursorSight.Platform.Linux;

/// <summary>Which XDG Desktop Portals this desktop offers. They are the only permitted way to these features on Wayland.</summary>
internal sealed record Portals(uint ScreenCast, uint RemoteDesktop, uint GlobalShortcuts)
{
    /// <summary>Version 2 of the RemoteDesktop portal remembers the answer, so the user is not asked at every start.</summary>
    public bool CanShareScreen => ScreenCast >= 4 && RemoteDesktop >= 2;

    public static async Task<Portals> DetectAsync()
    {
        if (DBusAddress.Session is not { Length: > 0 } address) return new Portals(0, 0, 0);
        try
        {
            using var bus = new DBusConnection(address);
            await bus.ConnectAsync().ConfigureAwait(false);
            return new Portals(await Version("ScreenCast").ConfigureAwait(false), await Version("RemoteDesktop").ConfigureAwait(false), await Version("GlobalShortcuts").ConfigureAwait(false));

            async Task<uint> Version(string name)
            {
                try
                {
                    return (await AtSpiBus.PropertyAsync(bus, "org.freedesktop.portal.Desktop", "/org/freedesktop/portal/desktop",
                        "org.freedesktop.portal." + name, "version").WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false)).GetUInt32();
                }
                catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException or InvalidOperationException)
                {
                    return 0;
                }
            }
        }
        catch (Exception ex) when (ex is DBusExceptionBase or IOException or System.Net.Sockets.SocketException)
        {
            return new Portals(0, 0, 0);
        }
    }
}
