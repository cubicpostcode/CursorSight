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

using CursorSight.Core.Settings;

namespace CursorSight.Core.Engine;

[Flags]
public enum TrackerSignals
{
    None = 0,
    Moved = 1,
    /// <summary>The user moved the pointer onto another screen.</summary>
    CrossedScreen = 2,
    /// <summary>The pointer entered another cell of the percentage grid.</summary>
    Tick = 4,
    /// <summary>The pointer has just come to rest.</summary>
    Dwell = 8,
    /// <summary>The pointer is still resting; look again in case the screen changed.</summary>
    Recheck = 16,
    /// <summary>The pointer has rested long enough for an automatic description.</summary>
    LongDwell = 32
}

/// <summary>Turns a stream of pointer positions into events. Holds no timers, so every rule can be tested with plain numbers.</summary>
public sealed class PointerTracker
{
    private CursorSnapshot? _last;
    private long _lastMove, _lastRecheck;
    private bool _dwellFired = true, _longDwellFired = true;
    private int _step, _cellX, _cellY;

    /// <param name="ownMove">CursorSight moved the pointer itself; that command already announces the result.</param>
    public TrackerSignals Update(in CursorSnapshot snap, long nowMs, AppSettings s, bool ownMove)
    {
        var signals = TrackerSignals.None;
        int cellX = snap.XPercent / s.GridStepPercent, cellY = snap.YPercent / s.GridStepPercent;

        if (_last is not CursorSnapshot previous || previous.X != snap.X || previous.Y != snap.Y || !previous.IsSameScreen(snap))
        {
            signals |= TrackerSignals.Moved;
            if (_last is CursorSnapshot p && !p.IsSameScreen(snap) && !ownMove) signals |= TrackerSignals.CrossedScreen;
            _last = snap;
            _lastMove = nowMs;
            _longDwellFired = false;
            _dwellFired = ownMove;
            if (ownMove)
            {
                _lastRecheck = nowMs;
                (_step, _cellX, _cellY) = (s.GridStepPercent, cellX, cellY);
                return signals;
            }
        }

        if (_step != s.GridStepPercent) _step = s.GridStepPercent;
        else if (cellX != _cellX || cellY != _cellY) signals |= TrackerSignals.Tick;
        (_cellX, _cellY) = (cellX, cellY);

        long still = nowMs - _lastMove;
        if (still >= s.DwellMs)
        {
            if (!_dwellFired)
            {
                _dwellFired = true;
                _lastRecheck = nowMs;
                signals |= TrackerSignals.Dwell;
            }
            else if (nowMs - _lastRecheck >= Math.Max(500, s.DwellMs))
            {
                _lastRecheck = nowMs;
                signals |= TrackerSignals.Recheck;
            }
        }
        if (!_longDwellFired && still >= s.LongDwellMs)
        {
            _longDwellFired = true;
            signals |= TrackerSignals.LongDwell;
        }
        return signals;
    }
}
