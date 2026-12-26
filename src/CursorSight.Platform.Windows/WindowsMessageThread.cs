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

using System.Collections.Concurrent;
using CursorSight.Core.Diagnostics;
using CursorSight.Core.Platform;
using static CursorSight.Platform.Windows.Win32;

namespace CursorSight.Platform.Windows;

/// <summary>
/// Global shortcuts and relative mouse movement (Raw Input), received by an invisible message-only window on its own
/// thread. Raw Input only reports movement; unlike a mouse hook it can never slow the mouse down.
/// </summary>
internal sealed unsafe class WindowsMessageThread : IGlobalShortcuts, IPointerMotion
{
    private const uint WmHotKey = 0x0312, WmInput = 0x00FF, WmRunJobs = 0x8001, WmQuitThread = 0x8002;
    private readonly ConcurrentQueue<Action> _jobs = new();
    private readonly List<string> _problems = [];
    private readonly ManualResetEventSlim _ready = new();
    private readonly Thread _thread;
    private nint _window;
    private bool _disposed;

    public WindowsMessageThread()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "Shortcuts" };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
    }

    public event Action<GlobalShortcut>? Pressed;
    public event Action<int, int>? Moved;

    public string TalkKey { get; private set; } = "Control+Alt+Space";
    public IReadOnlyList<string> Problems => _problems;

    /// <summary>Shortcuts belong to the thread that registers them, so registration runs there.</summary>
    public void Register() => Invoke(() =>
    {
        if (!Hook(GlobalShortcut.Talk, 0x20))
        {
            // Some launchers and assistant apps already own Control+Alt+Space.
            if (Hook(GlobalShortcut.Talk, 0x08)) TalkKey = "Control+Alt+Backspace";
            else _problems.Add("Control+Alt+Space and Control+Alt+Backspace (talk)");
        }
        if (!Hook(GlobalShortcut.WhatsHere, 0x0D)) _problems.Add("Control+Alt+Enter (what's here)");
        if (!Hook(GlobalShortcut.Pause, 0x1B)) _problems.Add("Control+Alt+Escape (pause)");

        // Control + Alt, without repeats while held.
        bool Hook(GlobalShortcut s, uint vk) => RegisterHotKey(_window, (int)s + 1, 0x0001 | 0x0002 | 0x4000, vk);
    });

    public void SetEnabled(bool enabled) => Invoke(() =>
    {
        var device = new RAWINPUTDEVICE { UsagePage = 1, Usage = 2, Flags = enabled ? 0x100u : 1u, Target = enabled ? _window : 0 };
        RegisterRawInputDevices(&device, 1, (uint)sizeof(RAWINPUTDEVICE));
    });

    private void Invoke(Action job)
    {
        if (_window == 0 || _disposed) return;
        using var done = new ManualResetEventSlim();
        _jobs.Enqueue(() =>
        {
            try { job(); }
            finally { done.Set(); }
        });
        if (PostMessage(_window, WmRunJobs, 0, 0)) done.Wait(TimeSpan.FromSeconds(5));
    }

    private void Run()
    {
        const nint MessageOnly = -3;
        _window = CreateWindowEx(0, "STATIC", null, 0, 0, 0, 0, 0, MessageOnly, 0, 0, 0);
        _ready.Set();
        if (_window == 0) return;
        while (GetMessage(out MSG m, 0, 0, 0) > 0)
        {
            try
            {
                switch (m.Message)
                {
                    case WmRunJobs:
                        while (_jobs.TryDequeue(out Action? job)) job();
                        break;
                    case WmHotKey:
                        Pressed?.Invoke((GlobalShortcut)((int)m.WParam - 1));
                        break;
                    case WmQuitThread:
                        for (int id = 1; id <= 3; id++) UnregisterHotKey(_window, id);
                        DestroyWindow(_window);
                        return;
                    default:
                        if (m.Message == WmInput && ReadMotion(m.LParam, out int dx, out int dy)) Moved?.Invoke(dx, dy);
                        DispatchMessage(m);
                        break;
                }
            }
            catch (Exception ex)
            {
                ErrorLog.Write(ex);
            }
        }
    }

    /// <summary>Relative mouse movement. Absolute devices (pens, some touch screens) are ignored.</summary>
    private static bool ReadMotion(nint raw, out int dx, out int dy)
    {
        dx = dy = 0;
        uint header = (uint)sizeof(RAWINPUTHEADER), size = 256;
        byte* buffer = stackalloc byte[(int)size];
        uint read = GetRawInputData(raw, 0x10000003, buffer, ref size, header);
        if (read == uint.MaxValue || read < header + 20 || ((RAWINPUTHEADER*)buffer)->Type != 0) return false;
        byte* mouse = buffer + header;
        if ((*(ushort*)mouse & 1) != 0) return false;
        dx = *(int*)(mouse + 12);
        dy = *(int*)(mouse + 16);
        return dx != 0 || dy != 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_window != 0 && PostMessage(_window, WmQuitThread, 0, 0)) _thread.Join(1000);
    }
}
