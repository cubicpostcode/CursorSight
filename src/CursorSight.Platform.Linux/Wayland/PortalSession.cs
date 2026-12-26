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
using Microsoft.Win32.SafeHandles;
using Tmds.DBus.Protocol;

namespace CursorSight.Platform.Linux.Wayland;

/// <summary>One shared screen.</summary>
/// <param name="Node">Its PipeWire node.</param>
/// <param name="Bounds">Where it is, in the desktop's own units, which are larger than pixels on a scaled screen.</param>
internal sealed record SharedScreen(uint Node, PixelRect Bounds);

internal delegate void WriteBody(ref MessageWriter w);

/// <summary>
/// Calls to the XDG Desktop Portal, which asks the user before it lets an app see the screen, use the pointer and keyboard,
/// or have shortcuts.
/// </summary>
internal sealed class PortalSession : IDisposable
{
    private const string Service = "org.freedesktop.portal.Desktop", Root = "/org/freedesktop/portal/desktop";
    public const string AppId = "io.github.cubicpostcode.CursorSight";
    private const uint Keyboard = 1, Pointer = 2, Monitors = 1, CursorAsMetadata = 4, UntilRevoked = 2;

    private readonly DBusConnection _bus;
    private string _session = string.Empty;
    private int _requests;

    private PortalSession(DBusConnection bus) => _bus = bus;

    public IReadOnlyList<SharedScreen> Screens { get; private set; } = [];
    public bool CanControl { get; private set; }

    /// <summary>The user or the desktop ended the session.</summary>
    public event Action? Closed;

    public static async Task<PortalSession?> TryConnectAsync()
    {
        if (DBusAddress.Session is not { Length: > 0 } address) return null;
        var bus = new DBusConnection(address);
        try
        {
            await bus.ConnectAsync().ConfigureAwait(false);
            // Tells the desktop which app is asking. Older portals lack this, and it fails when CursorSight is not installed.
            try { await CallAsync(bus, "org.freedesktop.host.portal.Registry", "Register", "sa{sv}", (ref w) => { w.WriteString(AppId); w.WriteDictionary(new Dictionary<string, VariantValue>()); }).ConfigureAwait(false); }
            catch (DBusExceptionBase) { }
            return new PortalSession(bus);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            bus.Dispose();
            return null;
        }
    }

    public static bool IsExpected(Exception ex) =>
        ex is DBusExceptionBase or IOException or System.Net.Sockets.SocketException or TimeoutException or InvalidOperationException;

    // ------------------------------------------------------------------ screens, pointer and keyboard

    /// <summary>
    /// Asks for all screens, the pointer and the keyboard. The desktop shows its question, unless <paramref name="token"/>
    /// stands for an earlier yes. Returns the token for next time (empty if there is none), or null when the user said no.
    /// </summary>
    public async Task<string?> OpenDesktopAsync(string token, TimeSpan patience)
    {
        uint cursorModes = (await AtSpiBus.PropertyAsync(_bus, Service, Root, "org.freedesktop.portal.ScreenCast", "AvailableCursorModes").ConfigureAwait(false)).GetUInt32();
        if ((cursorModes & CursorAsMetadata) == 0) throw new InvalidOperationException("The desktop does not report the pointer position.");

        TimeSpan quick = TimeSpan.FromSeconds(15);
        if (!await CreateAsync("org.freedesktop.portal.RemoteDesktop").ConfigureAwait(false)) return null;
        var devices = new Dictionary<string, VariantValue> { ["types"] = Keyboard | Pointer, ["persist_mode"] = UntilRevoked };
        if (token.Length > 0) devices["restore_token"] = token;
        if (await RequestAsync("org.freedesktop.portal.RemoteDesktop", "SelectDevices", "oa{sv}", (ref w) => w.WriteObjectPath(_session), devices, quick).ConfigureAwait(false) == null) return null;
        var sources = new Dictionary<string, VariantValue> { ["types"] = Monitors, ["multiple"] = true, ["cursor_mode"] = CursorAsMetadata };
        if (await RequestAsync("org.freedesktop.portal.ScreenCast", "SelectSources", "oa{sv}", (ref w) => w.WriteObjectPath(_session), sources, quick).ConfigureAwait(false) == null) return null;
        Dictionary<string, VariantValue>? answer = await RequestAsync("org.freedesktop.portal.RemoteDesktop", "Start", "osa{sv}",
            (ref w) => { w.WriteObjectPath(_session); w.WriteString(string.Empty); }, [], patience).ConfigureAwait(false);
        if (answer == null) return null;

        CanControl = answer.TryGetValue("devices", out VariantValue granted) && (granted.GetUInt32() & (Keyboard | Pointer)) == (Keyboard | Pointer);
        var screens = new List<SharedScreen>();
        if (answer.TryGetValue("streams", out VariantValue streams))
        {
            for (int i = 0; i < streams.Count; i++)
            {
                VariantValue stream = streams.GetItem(i);
                Dictionary<string, VariantValue> about = stream.GetItem(1).GetDictionary<string, VariantValue>();
                (int x, int y) = about.TryGetValue("position", out VariantValue p) ? (p.GetItem(0).GetInt32(), p.GetItem(1).GetInt32()) : (0, 0);
                (int width, int height) = about.TryGetValue("size", out VariantValue s) ? (s.GetItem(0).GetInt32(), s.GetItem(1).GetInt32()) : (0, 0);
                screens.Add(new SharedScreen(stream.GetItem(0).GetUInt32(), new PixelRect(x, y, width, height)));
            }
        }
        Screens = screens;
        return answer.TryGetValue("restore_token", out VariantValue next) ? next.GetString() : string.Empty;
    }

    /// <summary>The connection to PipeWire through which only the shared screens can be seen.</summary>
    public async Task<SafeFileHandle?> OpenPipeWireAsync()
    {
        MessageBuffer message = Message(_bus, "org.freedesktop.portal.ScreenCast", "OpenPipeWireRemote", "oa{sv}",
            (ref w) => { w.WriteObjectPath(_session); w.WriteDictionary(new Dictionary<string, VariantValue>()); });
        return await _bus.CallMethodAsync(message, static (Message m, object? _) => m.GetBodyReader().ReadHandle<SafeFileHandle>(), null).ConfigureAwait(false);
    }

    /// <param name="x">In the screen's own units, from its left edge.</param>
    /// <param name="y">In the screen's own units, from its top edge.</param>
    public Task MoveAsync(uint node, double x, double y) => NotifyAsync("NotifyPointerMotionAbsolute", "oa{sv}udd",
        (ref w) => { w.WriteUInt32(node); w.WriteDouble(x); w.WriteDouble(y); });

    public Task ButtonAsync(int button, bool down) => NotifyAsync("NotifyPointerButton", "oa{sv}iu",
        (ref w) => { w.WriteInt32(button); w.WriteUInt32(down ? 1u : 0u); });

    public Task KeyAsync(int keysym, bool down) => NotifyAsync("NotifyKeyboardKeysym", "oa{sv}iu",
        (ref w) => { w.WriteInt32(keysym); w.WriteUInt32(down ? 1u : 0u); });

    private Task NotifyAsync(string member, string signature, WriteBody rest) => CallAsync(_bus, "org.freedesktop.portal.RemoteDesktop", member, signature, (ref w) =>
    {
        w.WriteObjectPath(_session);
        w.WriteDictionary(new Dictionary<string, VariantValue>());
        rest(ref w);
    });

    // ------------------------------------------------------------------ shortcuts

    /// <summary>Asks for shortcuts. Returns what the user can press for each one granted, or null when the answer was no.</summary>
    public async Task<Dictionary<string, string>?> BindShortcutsAsync(IEnumerable<(string Id, string Description, string Trigger)> shortcuts, TimeSpan patience)
    {
        if (!await CreateAsync("org.freedesktop.portal.GlobalShortcuts").ConfigureAwait(false)) return null;
        Dictionary<string, VariantValue>? answer = await RequestAsync("org.freedesktop.portal.GlobalShortcuts", "BindShortcuts", "oa(sa{sv})sa{sv}", (ref w) =>
        {
            w.WriteObjectPath(_session);
            ArrayStart list = w.WriteArrayStart(DBusType.Struct);
            foreach ((string id, string description, string trigger) in shortcuts)
            {
                w.WriteStructureStart();
                w.WriteString(id);
                w.WriteDictionary(new Dictionary<string, VariantValue> { ["description"] = description, ["preferred_trigger"] = trigger });
            }
            w.WriteArrayEnd(list);
            w.WriteString(string.Empty);
        }, [], patience).ConfigureAwait(false);
        if (answer == null) return null;

        var bound = new Dictionary<string, string>();
        if (answer.TryGetValue("shortcuts", out VariantValue granted))
        {
            for (int i = 0; i < granted.Count; i++)
            {
                VariantValue one = granted.GetItem(i);
                bound[one.GetItem(0).GetString()] = one.GetItem(1).GetDictionary<string, VariantValue>().TryGetValue("trigger_description", out VariantValue keys) ? keys.GetString() : string.Empty;
            }
        }
        return bound;
    }

    public async Task WatchShortcutsAsync(Action<string> pressed) => await _bus.AddMatchAsync(
        new MatchRule { Type = MessageType.Signal, Sender = Service, Path = Root, Interface = "org.freedesktop.portal.GlobalShortcuts", Member = "Activated" },
        static (Message m, object? _) =>
        {
            Reader r = m.GetBodyReader();
            return (Session: r.ReadObjectPathAsString(), Id: r.ReadString());
        },
        (Notification<(string Session, string Id)> n) => { if (n.HasValue && n.Value.Session == _session) pressed(n.Value.Id); }, emitOnCapturedContext: false).ConfigureAwait(false);

    // ------------------------------------------------------------------ requests

    private async Task<bool> CreateAsync(string portal)
    {
        Dictionary<string, VariantValue>? answer = await RequestAsync(portal, "CreateSession", "a{sv}", (ref _) => { },
            new Dictionary<string, VariantValue> { ["session_handle_token"] = "cursorsight" + Environment.ProcessId }, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        if (answer == null || !answer.TryGetValue("session_handle", out VariantValue handle)) return false;
        _session = handle.Type == VariantValueType.ObjectPath ? handle.GetObjectPathAsString() : handle.GetString();
        await _bus.AddMatchAsync(new MatchRule { Type = MessageType.Signal, Sender = Service, Path = _session, Interface = "org.freedesktop.portal.Session", Member = "Closed" },
            static (Message _, object? _) => true, (Notification<bool> n) => { if (n.HasValue) Closed?.Invoke(); }, emitOnCapturedContext: false).ConfigureAwait(false);
        return true;
    }

    /// <summary>A portal answers through a signal on a request object. Null means refused, or no answer in time.</summary>
    private async Task<Dictionary<string, VariantValue>?> RequestAsync(string portal, string member, string signature, WriteBody arguments, Dictionary<string, VariantValue> options, TimeSpan patience)
    {
        string token = $"cursorsight{Environment.ProcessId}_{Interlocked.Increment(ref _requests)}";
        string path = $"{Root}/request/{_bus.UniqueName![1..].Replace('.', '_')}/{token}";
        options["handle_token"] = token;
        var answer = new TaskCompletionSource<Dictionary<string, VariantValue>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable watch = await _bus.AddMatchAsync(
            new MatchRule { Type = MessageType.Signal, Sender = Service, Path = path, Interface = "org.freedesktop.portal.Request", Member = "Response" },
            static (Message m, object? _) =>
            {
                Reader r = m.GetBodyReader();
                uint code = r.ReadUInt32();
                Dictionary<string, VariantValue> results = r.ReadDictionaryOfStringToVariantValue();
                return Accepted(code, results.ContainsKey("shortcuts")) ? results : null;
            },
            (Notification<Dictionary<string, VariantValue>?> n) =>
            {
                if (n.HasValue) answer.TrySetResult(n.Value);
                else answer.TrySetResult(null);
            }, emitOnCapturedContext: false).ConfigureAwait(false);
        await CallAsync(_bus, portal, member, signature, (ref w) => { arguments(ref w); w.WriteDictionary(options); }).ConfigureAwait(false);
        try
        {
            return await answer.Task.WaitAsync(patience).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Takes the question off the screen again.
            using MessageWriter w = _bus.GetMessageWriter();
            w.WriteMethodCallHeader(Service, path, "org.freedesktop.portal.Request", "Close", null, MessageFlags.NoReplyExpected);
            _bus.TrySendMessage(w.CreateMessage());
            return null;
        }
    }

    /// <summary>GNOME 48 forgets to set the code after it bound shortcuts, so it can be any number. It lists shortcuts only when it bound them.</summary>
    internal static bool Accepted(uint code, bool listsShortcuts) => code == 0 || listsShortcuts;

    private static Task CallAsync(DBusConnection bus, string iface, string member, string signature, WriteBody body) =>
        bus.CallMethodAsync(Message(bus, iface, member, signature, body));

    private static MessageBuffer Message(DBusConnection bus, string iface, string member, string signature, WriteBody body)
    {
        MessageWriter w = bus.GetMessageWriter();
        try
        {
            w.WriteMethodCallHeader(Service, Root, iface, member, signature, MessageFlags.None);
            body(ref w);
            return w.CreateMessage();
        }
        finally
        {
            w.Dispose();
        }
    }

    /// <summary>Leaving the bus ends the session and stops the sharing.</summary>
    public void Dispose() => _bus.Dispose();
}
