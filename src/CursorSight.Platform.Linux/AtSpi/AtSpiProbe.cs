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
using CursorSight.Platform.Linux.X11;
using Tmds.DBus.Protocol;

namespace CursorSight.Platform.Linux.AtSpi;

/// <summary>
/// Tier 1 on GNU/Linux: asks apps, over AT-SPI, what is at a point or has the focus. Points need X11, because Wayland
/// gives apps no screen coordinates; reading the focus works on both.
/// </summary>
internal sealed class AtSpiProbe(AtSpiBus bus, X11Connection? x) : IAccessibilityProbe, IDisposable
{
    private const uint RolePassword = 40, RoleIcon = 26, RoleImage = 27;
    private const int StateActive = 1, StateChecked = 4, StateExpandable = 9, StateExpanded = 10, StateFocused = 12, StateIndeterminate = 32, StateCheckable = 41;

    /// <summary>Label, static text, paragraph, heading: the role adds nothing when the text itself is spoken.</summary>
    private static readonly HashSet<uint> PlainText = [29, 73, 83, 116];

    /// <summary>
    /// Too general to answer "what is here": desktop frame, dialog, filler, frame, internal frame, layered pane, panel,
    /// root pane, scroll pane, split pane, unknown, viewport, window, application, documents, section, redundant, grouping.
    /// </summary>
    private static readonly HashSet<uint> Containers = [14, 16, 20, 23, 28, 30, 39, 46, 49, 53, 67, 68, 69, 75, 82, 85, 86, 94, 95, 99];

    private readonly Lock _lock = new();
    private NodeRef _focus;
    private bool _screenReader;
    private long _screenReaderAt = long.MinValue / 2;

    public Task StartAsync() => bus.WatchFocusAsync(n =>
    {
        lock (_lock) _focus = n;
    });

    public bool IsScreenReaderRunning()
    {
        // Asked after each spoken key press; Orca starting or stopping is rare.
        long now = Environment.TickCount64;
        if (now - _screenReaderAt > 5000)
        {
            _screenReaderAt = now;
            try { _screenReader = Task.Run(AtSpiBus.ScreenReaderEnabledAsync).WaitAsync(TimeSpan.FromMilliseconds(300)).GetAwaiter().GetResult(); }
            catch (TimeoutException) { }
        }
        return _screenReader;
    }

    // ------------------------------------------------------------------ at a point

    public async Task<AccessibleElement?> AtPointAsync(int px, int py, CancellationToken ct)
    {
        if (x == null) return await FocusedPasswordAsync(ct).ConfigureAwait(false);
        if (x.WindowUnderPointer() is not var (_, pid, bounds)) return null;
        try
        {
            NodeRef best = default;
            foreach (NodeRef app in await AppsAsync(pid, ct).ConfigureAwait(false))
            {
                foreach (NodeRef top in await Try(bus.ChildrenAsync(app), []).ConfigureAwait(false))
                {
                    ct.ThrowIfCancellationRequested();
                    if (await HitAsync(top, px, py, bounds, matched: pid != 0, ct).ConfigureAwait(false) is { IsNull: false } hit) best = hit;
                    if (!best.IsNull) return await DescribeAsync(best).ConfigureAwait(false);
                }
            }
            return null;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// Wayland does not say what is at a point, so a password field under the pointer cannot be recognised. While one has the
    /// focus, it counts as being everywhere: nothing on the screen is read.
    /// </summary>
    private async Task<AccessibleElement?> FocusedPasswordAsync(CancellationToken ct) => await FocusedAsync(ct).ConfigureAwait(false) is { IsProtected: true } password ? password : null;

    /// <summary>The window that has the focus, for sessions where the display server does not tell.</summary>
    public async Task<ForegroundWindow> ActiveWindowAsync(CancellationToken ct)
    {
        try
        {
            foreach (NodeRef app in await AppsAsync(0, ct).ConfigureAwait(false))
            {
                foreach (NodeRef top in await Try(bus.ChildrenAsync(app), []).ConfigureAwait(false))
                {
                    if (!Has(await Try(bus.StatesAsync(top), 0UL).ConfigureAwait(false), StateActive)) continue;
                    bool own = await Try(bus.ProcessIdAsync(app.Bus), 0u).ConfigureAwait(false) == (uint)Environment.ProcessId;
                    bool shell = await Try(bus.NameAsync(app), string.Empty).ConfigureAwait(false) is "gnome-shell" or "plasmashell";
                    return new ForegroundWindow(await Try(bus.NameAsync(top), string.Empty).ConfigureAwait(false), true, shell, own);
                }
            }
        }
        catch (Exception ex) when (IsExpected(ex)) { }
        return new ForegroundWindow(string.Empty, true, false, false);
    }

    /// <summary>Apps of the given process, or every app when the process is unknown (sandboxed apps report another number).</summary>
    private async Task<List<NodeRef>> AppsAsync(int pid, CancellationToken ct)
    {
        List<NodeRef> apps = (await bus.ChildrenAsync(AtSpiBus.Desktop).ConfigureAwait(false)).Where(a => !a.IsNull).ToList();
        if (pid == 0) return apps;
        var matching = new List<NodeRef>();
        foreach (NodeRef app in apps)
        {
            ct.ThrowIfCancellationRequested();
            if (await Try(bus.ProcessIdAsync(app.Bus), 0u).ConfigureAwait(false) == (uint)pid) matching.Add(app);
        }
        return matching;
    }

    /// <summary>
    /// The deepest object at the point inside one top-level window. Window coordinates come first: GTK 4 and some other
    /// toolkits no longer know where they are on the screen.
    /// </summary>
    private async Task<NodeRef> HitAsync(NodeRef top, int px, int py, PixelRect window, bool matched, CancellationToken ct)
    {
        PixelRect screen = await Try(bus.ExtentsAsync(top, AtSpiBus.ScreenCoordinates), default).ConfigureAwait(false);
        bool knowsScreen = screen.Contains(px, py) && Math.Abs(screen.Left - window.Left) < 64 && Math.Abs(screen.Top - window.Top) < 64;
        if (knowsScreen) return await DescendAsync(top, px, py, AtSpiBus.ScreenCoordinates, ct).ConfigureAwait(false);
        if (!matched) return default;

        // A window of another size is another window of the same app.
        PixelRect own = await Try(bus.ExtentsAsync(top, AtSpiBus.WindowCoordinates), default).ConfigureAwait(false);
        if (own.Width <= 0 || Math.Abs(own.Width - window.Width) > 128 || Math.Abs(own.Height - window.Height) > 128) return default;
        return await DescendAsync(top, px - window.Left, py - window.Top, AtSpiBus.WindowCoordinates, ct).ConfigureAwait(false);
    }

    private async Task<NodeRef> DescendAsync(NodeRef node, int px, int py, uint coordinates, CancellationToken ct)
    {
        for (int depth = 0; depth < 64; depth++)
        {
            ct.ThrowIfCancellationRequested();
            NodeRef next = await Try(bus.ChildAtPointAsync(node, px, py, coordinates), default).ConfigureAwait(false);
            if (next.Bus is null || next.IsNull || next == node) break;
            node = next;
        }
        return node;
    }

    // ------------------------------------------------------------------ focus

    public async Task<AccessibleElement?> FocusedAsync(CancellationToken ct)
    {
        NodeRef focus;
        lock (_lock) focus = _focus;
        try
        {
            if (focus.Bus is { Length: > 0 } && Has(await Try(bus.StatesAsync(focus), 0UL).ConfigureAwait(false), StateFocused))
            {
                return await DescribeAsync(focus).ConfigureAwait(false);
            }

            // Nothing has moved the focus since CursorSight started: look for it once in the active window.
            foreach (NodeRef app in await AppsAsync(0, ct).ConfigureAwait(false))
            {
                foreach (NodeRef top in await Try(bus.ChildrenAsync(app), []).ConfigureAwait(false))
                {
                    if (!Has(await Try(bus.StatesAsync(top), 0UL).ConfigureAwait(false), StateActive)) continue;
                    if (await FindFocusAsync(top, ct).ConfigureAwait(false) is { IsNull: false } found) return await DescribeAsync(found).ConfigureAwait(false);
                }
            }
            return null;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return null;
        }
    }

    private async Task<NodeRef> FindFocusAsync(NodeRef root, CancellationToken ct)
    {
        const int MaxNodes = 500;
        var queue = new Queue<NodeRef>([root]);
        for (int visited = 0; visited < MaxNodes && queue.TryDequeue(out NodeRef node); visited++)
        {
            ct.ThrowIfCancellationRequested();
            if (node != root && Has(await Try(bus.StatesAsync(node), 0UL).ConfigureAwait(false), StateFocused)) return node;
            foreach (NodeRef child in await Try(bus.ChildrenAsync(node), []).ConfigureAwait(false))
            {
                if (!child.IsNull) queue.Enqueue(child);
            }
        }
        return new NodeRef(string.Empty, string.Empty);
    }

    // ------------------------------------------------------------------ description

    private async Task<AccessibleElement> DescribeAsync(NodeRef n)
    {
        uint role = await bus.RoleAsync(n).ConfigureAwait(false);
        string name = await Try(bus.NameAsync(n), string.Empty).ConfigureAwait(false);
        string roleName = await Try(bus.RoleNameAsync(n), string.Empty).ConfigureAwait(false);

        // The role decides before any text is requested, so a password never even reaches CursorSight.
        if (role == RolePassword) return new AccessibleElement(name, roleName, IsProtected: true);

        ulong states = await Try(bus.StatesAsync(n), 0UL).ConfigureAwait(false);
        string state = Has(states, StateIndeterminate) ? "partially checked"
            : Has(states, StateChecked) ? "checked"
            : Has(states, StateCheckable) ? "not checked"
            : Has(states, StateExpanded) ? "expanded"
            : Has(states, StateExpandable) ? "collapsed"
            : string.Empty;
        bool container = Containers.Contains(role);
        string value = !container && await Try(bus.HasTextAsync(n), false).ConfigureAwait(false)
            ? await Try(bus.TextAsync(n, 200), string.Empty).ConfigureAwait(false) : string.Empty;
        return new AccessibleElement(name, roleName, value, state, IsContainer: container, IsPlainText: PlainText.Contains(role),
            IsPicture: role is RoleIcon or RoleImage,
            Bounds: await Try(bus.ExtentsAsync(n, AtSpiBus.ScreenCoordinates), default).ConfigureAwait(false) is { Width: > 0, Height: > 0 } b ? b : null);
    }

    private static bool Has(ulong states, int bit) => (states & (1UL << bit)) != 0;

    private static bool IsExpected(Exception ex) =>
        ex is DBusExceptionBase or IOException or InvalidOperationException or ObjectDisposedException;

    /// <summary>Apps may lack an interface or close at any moment; that only means "unknown".</summary>
    private static async Task<T> Try<T>(Task<T> call, T fallback)
    {
        try { return await call.ConfigureAwait(false); }
        catch (Exception ex) when (IsExpected(ex)) { return fallback; }
    }

    public void Dispose() => bus.Dispose();
}
