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
using CursorSight.Platform.Windows;

namespace CursorSight.Tests.Windows;

/// <summary>Only looks: these tests never move the pointer, press keys, speak or open a window on the developer's screen.</summary>
public sealed class WindowsPlatformTests : IDisposable
{
    private readonly PlatformServices _p = WindowsPlatform.Create();

    public void Dispose() => _p.Dispose();

    [Fact]
    public void Core_features_are_available()
    {
        Capability[] core = [Capability.PointerTracking, Capability.PointerControl, Capability.ScreenCapture, Capability.AccessibleObjects,
            Capability.FocusReading, Capability.KeyboardInput, Capability.Overlay];
        Assert.All(_p.Capabilities.All.Where(c => core.Contains(c.Capability)), c => Assert.Equal(SupportLevel.Available, c.Status.Level));
    }

    [Fact]
    public void There_is_a_screen_with_a_size()
    {
        Assert.NotEmpty(_p.Pointer!.GetMonitors());
        Assert.All(_p.Pointer.GetMonitors(), m => Assert.True(m.Bounds is { Width: > 0, Height: > 0 }));
    }
}
