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

using Tmds.DBus.Protocol;

namespace CursorSight.Platform.Linux.AtSpi;

/// <summary>An accessible object: the app's bus name and the object's path.</summary>
internal readonly record struct NodeRef(string Bus, string Path)
{
    public bool IsNull => Bus is null || Path is null || Bus.Length == 0 || Path.EndsWith("/null", StringComparison.Ordinal);
}

/// <summary>Typed calls to the AT-SPI accessibility bus, the interface Orca uses.</summary>
internal sealed class AtSpiBus : IDisposable
{
    private const string Accessible = "org.a11y.atspi.Accessible", Component = "org.a11y.atspi.Component", TextInterface = "org.a11y.atspi.Text";
    public const uint ScreenCoordinates = 0, WindowCoordinates = 1;
    public static readonly NodeRef Desktop = new("org.a11y.atspi.Registry", "/org/a11y/atspi/accessible/root");

    private readonly DBusConnection _bus;

    private AtSpiBus(DBusConnection bus) => _bus = bus;

    /// <summary>Connects to the accessibility bus, or returns null if this session has none.</summary>
    public static async Task<AtSpiBus?> TryConnectAsync()
    {
        if (DBusAddress.Session is not { Length: > 0 } sessionAddress) return null;
        DBusConnection? bus = null;
        try
        {
            using var session = new DBusConnection(sessionAddress);
            await session.ConnectAsync().ConfigureAwait(false);
            string address = await session.CallMethodAsync(
                Call(session, "org.a11y.Bus", "/org/a11y/bus", "org.a11y.Bus", "GetAddress"),
                static (Message m, object? _) => m.GetBodyReader().ReadString(), null).ConfigureAwait(false);

            // Qt and Chromium apps describe themselves only while an assistive technology says it is present.
            try { await session.CallMethodAsync(SetEnabled(session)).ConfigureAwait(false); }
            catch (DBusExceptionBase) { }

            bus = new DBusConnection(address);
            await bus.ConnectAsync().ConfigureAwait(false);
            var result = new AtSpiBus(bus);
            bus = null;
            return result;
        }
        catch (Exception ex) when (ex is DBusExceptionBase or IOException or System.Net.Sockets.SocketException or ArgumentException)
        {
            return null;
        }
        finally
        {
            bus?.Dispose();
        }

        static MessageBuffer SetEnabled(DBusConnection c)
        {
            using MessageWriter w = c.GetMessageWriter();
            w.WriteMethodCallHeader("org.a11y.Bus", "/org/a11y/bus", "org.freedesktop.DBus.Properties", "Set", "ssv", MessageFlags.None);
            w.WriteString("org.a11y.Status");
            w.WriteString("IsEnabled");
            w.WriteVariantBool(true);
            return w.CreateMessage();
        }
    }

    /// <summary>Reads org.a11y.Status.ScreenReaderEnabled, which Orca sets while it runs.</summary>
    public static async Task<bool> ScreenReaderEnabledAsync()
    {
        if (DBusAddress.Session is not { Length: > 0 } address) return false;
        try
        {
            using var session = new DBusConnection(address);
            await session.ConnectAsync().ConfigureAwait(false);
            return (await PropertyAsync(session, "org.a11y.Bus", "/org/a11y/bus", "org.a11y.Status", "ScreenReaderEnabled").ConfigureAwait(false)).GetBool();
        }
        catch (Exception ex) when (ex is DBusExceptionBase or IOException or System.Net.Sockets.SocketException or InvalidOperationException)
        {
            return false;
        }
    }

    private static MessageBuffer Call(DBusConnection c, string destination, string path, string iface, string member)
    {
        using MessageWriter w = c.GetMessageWriter();
        w.WriteMethodCallHeader(destination, path, iface, member, null, MessageFlags.None);
        return w.CreateMessage();
    }

    internal static Task<VariantValue> PropertyAsync(DBusConnection c, string destination, string path, string iface, string name)
    {
        MessageBuffer message;
        using (MessageWriter w = c.GetMessageWriter())
        {
            w.WriteMethodCallHeader(destination, path, "org.freedesktop.DBus.Properties", "Get", "ss", MessageFlags.None);
            w.WriteString(iface);
            w.WriteString(name);
            message = w.CreateMessage();
        }
        return c.CallMethodAsync(message, static (Message m, object? _) => m.GetBodyReader().ReadVariantValue(), null);
    }

    private static NodeRef ReadNode(Message m, object? _)
    {
        Reader r = m.GetBodyReader();
        r.AlignStruct();
        return new NodeRef(r.ReadString(), r.ReadObjectPathAsString());
    }

    public async Task<string> NameAsync(NodeRef n) => (await PropertyAsync(_bus, n.Bus, n.Path, Accessible, "Name").ConfigureAwait(false)).GetString();

    public Task<uint> RoleAsync(NodeRef n) => _bus.CallMethodAsync(Call(_bus, n.Bus, n.Path, Accessible, "GetRole"),
        static (Message m, object? _) => m.GetBodyReader().ReadUInt32(), null);

    /// <summary>The role in the user's language where the app provides it, for example "push button".</summary>
    public Task<string> RoleNameAsync(NodeRef n) => _bus.CallMethodAsync(Call(_bus, n.Bus, n.Path, Accessible, "GetLocalizedRoleName"),
        static (Message m, object? _) => m.GetBodyReader().ReadString(), null);

    /// <summary>The 64 state bits of an object.</summary>
    public Task<ulong> StatesAsync(NodeRef n) => _bus.CallMethodAsync(Call(_bus, n.Bus, n.Path, Accessible, "GetState"),
        static (Message m, object? _) =>
        {
            uint[] words = m.GetBodyReader().ReadArrayOfUInt32();
            return (words.Length > 0 ? words[0] : 0UL) | (words.Length > 1 ? (ulong)words[1] << 32 : 0UL);
        }, null);

    public Task<List<NodeRef>> ChildrenAsync(NodeRef n) => _bus.CallMethodAsync(Call(_bus, n.Bus, n.Path, Accessible, "GetChildren"),
        static (Message m, object? _) =>
        {
            Reader r = m.GetBodyReader();
            var list = new List<NodeRef>();
            ArrayEnd end = r.ReadArrayStart(DBusType.Struct);
            while (r.HasNext(end))
            {
                r.AlignStruct();
                list.Add(new NodeRef(r.ReadString(), r.ReadObjectPathAsString()));
            }
            return list;
        }, null);

    public Task<NodeRef> ChildAtPointAsync(NodeRef n, int x, int y, uint coordinates)
    {
        MessageBuffer message;
        using (MessageWriter w = _bus.GetMessageWriter())
        {
            w.WriteMethodCallHeader(n.Bus, n.Path, Component, "GetAccessibleAtPoint", "iiu", MessageFlags.None);
            w.WriteInt32(x);
            w.WriteInt32(y);
            w.WriteUInt32(coordinates);
            message = w.CreateMessage();
        }
        return _bus.CallMethodAsync(message, ReadNode, null);
    }

    public Task<PixelRect> ExtentsAsync(NodeRef n, uint coordinates)
    {
        MessageBuffer message;
        using (MessageWriter w = _bus.GetMessageWriter())
        {
            w.WriteMethodCallHeader(n.Bus, n.Path, Component, "GetExtents", "u", MessageFlags.None);
            w.WriteUInt32(coordinates);
            message = w.CreateMessage();
        }
        return _bus.CallMethodAsync(message, static (Message m, object? _) =>
        {
            Reader r = m.GetBodyReader();
            r.AlignStruct();
            return new PixelRect(r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
        }, null);
    }

    /// <summary>True if the object has text. Asking others for text makes some toolkits log errors.</summary>
    public async Task<bool> HasTextAsync(NodeRef n) => (await _bus.CallMethodAsync(Call(_bus, n.Bus, n.Path, Accessible, "GetInterfaces"),
        static (Message m, object? _) => m.GetBodyReader().ReadArrayOfString(), null).ConfigureAwait(false)).Contains(TextInterface);

    /// <summary>Up to <paramref name="max"/> characters of an object's text. Never call this for a password field.</summary>
    public async Task<string> TextAsync(NodeRef n, int max)
    {
        int length = (await PropertyAsync(_bus, n.Bus, n.Path, TextInterface, "CharacterCount").ConfigureAwait(false)).GetInt32();
        MessageBuffer message;
        using (MessageWriter w = _bus.GetMessageWriter())
        {
            w.WriteMethodCallHeader(n.Bus, n.Path, TextInterface, "GetText", "ii", MessageFlags.None);
            w.WriteInt32(0);
            w.WriteInt32(Math.Min(length, max));
            message = w.CreateMessage();
        }
        return await _bus.CallMethodAsync(message, static (Message m, object? _) => m.GetBodyReader().ReadString(), null).ConfigureAwait(false);
    }

    /// <summary>The process behind a bus name, to match an app with the window under the pointer.</summary>
    public Task<uint> ProcessIdAsync(string busName)
    {
        MessageBuffer message;
        using (MessageWriter w = _bus.GetMessageWriter())
        {
            w.WriteMethodCallHeader("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "GetConnectionUnixProcessID", "s", MessageFlags.None);
            w.WriteString(busName);
            message = w.CreateMessage();
        }
        return _bus.CallMethodAsync(message, static (Message m, object? _) => m.GetBodyReader().ReadUInt32(), null);
    }

    /// <summary>Reports every object that gains keyboard focus. Only the object is reported, never what is typed.</summary>
    public async Task WatchFocusAsync(Action<NodeRef> focused)
    {
        var rule = new MatchRule { Type = MessageType.Signal, Interface = "org.a11y.atspi.Event.Object", Member = "StateChanged" };
        await _bus.AddMatchAsync(rule, static (Message m, object? _) =>
        {
            Reader r = m.GetBodyReader();
            bool gained = r.ReadString() == "focused" && r.ReadInt32() == 1;
            return gained ? new NodeRef(m.SenderAsString ?? string.Empty, m.PathAsString ?? string.Empty) : default;
        }, (Notification<NodeRef> n) =>
        {
            if (n.HasValue && n.Value.Bus is { Length: > 0 }) focused(n.Value);
        }, emitOnCapturedContext: false).ConfigureAwait(false);

        MessageBuffer message;
        using (MessageWriter w = _bus.GetMessageWriter())
        {
            w.WriteMethodCallHeader("org.a11y.atspi.Registry", "/org/a11y/atspi/registry", "org.a11y.atspi.Registry", "RegisterEvent", "sass", MessageFlags.None);
            w.WriteString("object:state-changed:focused");
            w.WriteArray(Array.Empty<string>());
            w.WriteString(string.Empty);
            message = w.CreateMessage();
        }
        await _bus.CallMethodAsync(message).ConfigureAwait(false);
    }

    public void Dispose() => _bus.Dispose();
}
