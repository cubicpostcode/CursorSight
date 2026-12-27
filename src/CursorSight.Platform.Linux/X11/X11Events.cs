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

using CursorSight.Core.Diagnostics;
using CursorSight.Core.Platform;
using static CursorSight.Platform.Linux.X11.Xlib;

namespace CursorSight.Platform.Linux.X11;

/// <summary>
/// Global shortcuts (key grabs) and relative pointer movement (XInput2 raw motion), on their own connection and thread
/// so that a busy user interface never delays them.
/// </summary>
internal sealed unsafe class X11Events : IGlobalShortcuts, IPointerMotion
{
    private const uint Enter = 0xFF0D, Escape = 0xFF1B, Space = 0x20, Backspace = 0xFF08, P = 0x70;
    private readonly X11Connection _x;
    private readonly Dictionary<uint, GlobalShortcut> _grabbed = [];
    private readonly List<string> _problems = [];
    private readonly int _xiOpcode;
    private Thread? _thread;
    private volatile bool _stop;

    public X11Events(X11Connection x)
    {
        _x = x;
        int major = 2, minor = 0;
        if (XQueryExtension(x.Display, "XInputExtension", out int opcode, out _, out _) != 0 && XIQueryVersion(x.Display, ref major, ref minor) == 0) _xiOpcode = opcode;
    }

    public event Action<GlobalShortcut>? Pressed;
    public event Action<int, int>? Moved;

    public bool HasRawMotion => _xiOpcode != 0;
    public string TalkKey { get; private set; } = "Control+Alt+Space";
    public string PauseKey { get; private set; } = "Control+Alt+P";
    public IReadOnlyList<string> Problems => _problems;

    public void Register()
    {
        lock (_x.Gate)
        {
            if (!Grab(Space, GlobalShortcut.Talk))
            {
                if (Grab(Backspace, GlobalShortcut.Talk)) TalkKey = "Control+Alt+Backspace";
                else _problems.Add("Control+Alt+Space and Control+Alt+Backspace (talk)");
            }
            if (!Grab(Enter, GlobalShortcut.WhatsHere)) _problems.Add("Control+Alt+Enter (what's here)");
            // P as on Wayland, because GNOME uses Escape itself. Where Escape is free, it works too, as on Windows.
            bool p = Grab(P, GlobalShortcut.Pause), escape = Grab(Escape, GlobalShortcut.Pause);
            if (!p && escape) PauseKey = "Control+Alt+Escape";
            else if (!p) _problems.Add("Control+Alt+P and Control+Alt+Escape (pause)");
        }
        EnsureThread();
    }

    /// <summary>Grabs Control+Alt with a key, also while Caps Lock or Num Lock is on. False if another app owns it.</summary>
    private bool Grab(uint keysym, GlobalShortcut shortcut)
    {
        int code = XKeysymToKeycode(_x.Display, keysym);
        if (code == 0) return false;
        uint[] locks = [0, LockMask, Mod2Mask, LockMask | Mod2Mask];
        int error = _x.Check(() =>
        {
            foreach (uint l in locks) _ = XGrabKey(_x.Display, code, ControlMask | Mod1Mask | l, _x.Root, 0, 1, 1);
        });
        if (error != 0)
        {
            _ = _x.Check(() =>
            {
                foreach (uint l in locks) _ = XUngrabKey(_x.Display, code, ControlMask | Mod1Mask | l, _x.Root);
            });
            return false;
        }
        _grabbed[(uint)code] = shortcut;
        return true;
    }

    public void SetEnabled(bool enabled)
    {
        if (_xiOpcode == 0) return;
        lock (_x.Gate)
        {
            byte* bits = stackalloc byte[4];
            new Span<byte>(bits, 4).Clear();
            if (enabled) bits[XI_RawMotion >> 3] = 1 << (XI_RawMotion & 7);
            // Device 1: every master pointer.
            var mask = new XIEventMask { DeviceId = 1, MaskLen = 4, Mask = bits };
            XIEventMask* p = &mask;
            _ = _x.Check(() => _ = XISelectEvents(_x.Display, _x.Root, p, 1));
        }
        if (enabled) EnsureThread();
    }

    private void EnsureThread()
    {
        if (_thread != null || _stop) return;
        _thread = new Thread(Run) { IsBackground = true, Name = "X11 events" };
        _thread.Start();
    }

    private void Run()
    {
        var fd = new PollFd { Fd = XConnectionNumber(_x.Display), Events = 1 };
        while (!_stop)
        {
            _ = poll(&fd, 1, 200);
            while (!_stop && Next() is { } raise)
            {
                try { raise(); }
                catch (Exception ex) { ErrorLog.Write(ex); }
            }
        }
    }

    /// <summary>Takes one event off the queue; the returned action runs without the lock.</summary>
    private Action? Next()
    {
        lock (_x.Gate)
        {
            if (XPending(_x.Display) == 0) return null;
            XEvent e;
            _ = XNextEvent(_x.Display, &e);
            if (e.Type == KeyPress && _grabbed.TryGetValue(e.KeyCode, out GlobalShortcut shortcut)) return () => Pressed?.Invoke(shortcut);
            if (e.Type == GenericEvent && e.CookieExtension == _xiOpcode && XGetEventData(_x.Display, &e) != 0)
            {
                try
                {
                    if (e.CookieEvType == XI_RawMotion && ReadMotion((XIRawEvent*)e.CookieData, out int dx, out int dy)) return () => Moved?.Invoke(dx, dy);
                }
                finally
                {
                    XFreeEventData(_x.Display, &e);
                }
            }
            return static () => { };
        }
    }

    /// <summary>Valuators 0 and 1 are X and Y; only those whose mask bit is set are present.</summary>
    private static bool ReadMotion(XIRawEvent* raw, out int dx, out int dy)
    {
        dx = dy = 0;
        if (raw->MaskLen < 1) return false;
        double* value = raw->Values;
        if ((raw->Mask[0] & 1) != 0) dx = (int)Math.Round(*value++);
        if ((raw->Mask[0] & 2) != 0) dy = (int)Math.Round(*value);
        return dx != 0 || dy != 0;
    }

    public void Dispose()
    {
        if (_stop) return;
        _stop = true;
        _thread?.Join(1000);
        // Closing the connection releases every grab.
        _x.Dispose();
    }
}
