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

using CursorSight.Core.Geometry;

namespace CursorSight.Tests;

public class ScreenLayoutTests
{
    private static MonitorInfo M(int l, int t, int w, int h, bool primary = false) => new(new PixelRect(l, t, w, h), primary);
    private static readonly ScreenLayout Two = new([M(1920, 0, 1280, 1024), M(0, 0, 1920, 1080, true)]);

    [Theory]
    [InlineData(0, 0, 0, 100)]          // top left: Y is 100 at the top
    [InlineData(0, 1079, 0, 0)]         // bottom left
    [InlineData(1919, 540, 100, 50)]
    [InlineData(1920, 1023, 0, 0)]      // the second screen starts again at 0
    [InlineData(3199, 0, 100, 100)]
    public void Percentages_are_per_screen_and_bottom_up(int x, int y, int px, int py)
    {
        CursorSnapshot s = Two.Snapshot(new PixelPoint(x, y))!.Value;
        Assert.Equal((px, py), (s.XPercent, s.YPercent));
    }

    [Fact]
    public void Every_percentage_survives_a_round_trip()
    {
        foreach (ScreenInfo screen in Two.Screens)
        {
            for (int p = 0; p <= 100; p++)
            {
                CursorSnapshot target = ScreenLayout.AtPercent(screen.Bounds, p, p);
                CursorSnapshot read = Two.Snapshot(new PixelPoint(target.X, target.Y))!.Value;
                Assert.Equal((p, p), (read.XPercent, read.YPercent));
                Assert.Equal(screen.Bounds, read.Screen);
            }
        }
    }

    [Fact]
    public void Screens_are_named_by_position()
    {
        Assert.Equal(["left screen", "right screen"], Two.Screens.Select(s => s.Name));
        Assert.Equal([""], new ScreenLayout([M(0, 0, 800, 600)]).Screens.Select(s => s.Name));
        Assert.Equal(["top screen", "bottom screen"], new ScreenLayout([M(0, 0, 800, 600), M(0, -600, 800, 600)]).Screens.Select(s => s.Name));
        Assert.Equal(["screen 1", "screen 2", "screen 3"], new ScreenLayout([M(0, 0, 800, 600), M(800, 0, 800, 600), M(0, 600, 800, 600)]).Screens.Select(s => s.Name));
        Assert.Empty(new ScreenLayout([]).Screens);
    }

    [Fact]
    public void Neighbour_exists_only_across_a_shared_edge()
    {
        CursorSnapshot left = Two.Snapshot(new PixelPoint(1919, 10))!.Value;
        Assert.Equal("right screen", Two.Neighbour(left, 1, 0)?.Name);
        Assert.Null(Two.Neighbour(left, -1, 0));
        Assert.Null(Two.Neighbour(left, 0, 1));
    }

    [Fact]
    public void Edge_wrap_only_at_outer_edges()
    {
        CursorSnapshot outer = Two.Snapshot(new PixelPoint(0, 500))!.Value;
        Assert.Equal(new PixelPoint(3199, 500), Two.EdgeWrapTarget(outer, -1, 0, false));
        Assert.Null(Two.EdgeWrapTarget(outer, 1, 0, false));
        CursorSnapshot inner = Two.Snapshot(new PixelPoint(1919, 500))!.Value;
        Assert.Null(Two.EdgeWrapTarget(inner, 1, 0, false));
        CursorSnapshot top = Two.Snapshot(new PixelPoint(300, 0))!.Value;
        Assert.Null(Two.EdgeWrapTarget(top, 0, -1, false));
        Assert.Equal(new PixelPoint(300, 1079), Two.EdgeWrapTarget(top, 0, -1, true));
    }

    [Fact]
    public void Capture_box_stays_on_the_pointers_screen()
    {
        CursorSnapshot corner = Two.Snapshot(new PixelPoint(1920, 0))!.Value;
        Assert.Equal(new PixelRect(1920, 0, 250, 250), ScreenLayout.BoxAround(corner, 250));
        var tiny = new ScreenLayout([M(0, 0, 10, 8)]);
        Assert.Equal(new PixelRect(0, 0, 8, 8), ScreenLayout.BoxAround(tiny.Snapshot(new PixelPoint(3, 3))!.Value, 250));
    }
}
