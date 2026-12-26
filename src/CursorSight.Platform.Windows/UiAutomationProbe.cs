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

using System.Runtime.InteropServices;
using System.Windows.Automation;
using CursorSight.Core.Geometry;
using CursorSight.Core.Platform;

namespace CursorSight.Platform.Windows;

/// <summary>Tier 1 on Windows: UI Automation, the same data Narrator and NVDA use.</summary>
internal sealed class UiAutomationProbe(WindowsDesktop desktop) : IAccessibilityProbe
{
    public Task<AccessibleElement?> AtPointAsync(int x, int y, CancellationToken ct) =>
        Task.Run(() => Safe(() => AutomationElement.FromPoint(new System.Windows.Point(x, y))), ct);

    public Task<AccessibleElement?> FocusedAsync(CancellationToken ct) => Task.Run(() => Safe(() => AutomationElement.FocusedElement), ct);

    public bool IsScreenReaderRunning() => Win32.SystemParametersInfo(0x0046, 0, out int running, 0) && running != 0;

    private AccessibleElement? Safe(Func<AutomationElement?> find)
    {
        try
        {
            return find() is { } e ? Describe(e) : null;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or ArgumentException or COMException
                                       or TimeoutException or UnauthorizedAccessException)
        {
            // The control vanished or its app did not answer.
            return null;
        }
    }

    private AccessibleElement? Describe(AutomationElement e)
    {
        AutomationElement.AutomationElementInformation info = e.Current;
        if (desktop.OverlayWindow != 0 && info.NativeWindowHandle == (int)desktop.OverlayWindow) return null;

        ControlType type = info.ControlType;
        string name = info.Name ?? string.Empty, role = info.LocalizedControlType ?? string.Empty;
        // Decided before any value is requested, so a password never even reaches CursorSight.
        if (info.IsPassword) return new AccessibleElement(name, role, IsProtected: true);

        string value = e.TryGetCurrentPattern(ValuePattern.Pattern, out object? v) && v is ValuePattern vp ? vp.Current.Value ?? string.Empty : string.Empty;
        string state = e.TryGetCurrentPattern(TogglePattern.Pattern, out object? t) && t is TogglePattern tp
            ? tp.Current.ToggleState switch { ToggleState.On => "checked", ToggleState.Off => "not checked", _ => "partially checked" }
            : string.Empty;
        return new AccessibleElement(name, role, value, state,
            IsContainer: type == ControlType.Pane || type == ControlType.Window || type == ControlType.Document,
            IsPlainText: type == ControlType.Text, IsPicture: type == ControlType.Image,
            Bounds: info.BoundingRectangle is { IsEmpty: false } r ? new PixelRect((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height) : null);
    }
}
