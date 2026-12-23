using Kritzel.Core.Configuration;
using Kritzel.Core.Dock;

namespace Kritzel.Core.Tests;

public sealed class DockGeometryTests
{
    private static readonly DockBox Area = new(0, 0, 1000, 600);

    [Theory]
    [InlineData(DockEdge.Right, 960, 300)]
    [InlineData(DockEdge.Left, 10, 300)]
    [InlineData(DockEdge.Bottom, 500, 580)]
    public void A_point_over_a_zone_is_in_that_zone(DockEdge edge, double x, double y)
    {
        Assert.Equal(edge, DockGeometry.ZoneAt(new DockPoint(x, y), Area));
        Assert.True(DockGeometry.Zone(edge, Area).Contains(new DockPoint(x, y)));
    }

    [Fact]
    public void The_zones_are_the_whole_edges_not_spots_in_the_middle()
    {
        Assert.Equal(new DockBox(952, 0, 48, 600), DockGeometry.Zone(DockEdge.Right, Area));
        Assert.Equal(new DockBox(0, 0, 48, 600), DockGeometry.Zone(DockEdge.Left, Area));
        Assert.Equal(new DockBox(0, 552, 1000, 48), DockGeometry.Zone(DockEdge.Bottom, Area));
        // Both ends and the middle of each edge are inside it.
        Assert.Equal(DockEdge.Right, DockGeometry.ZoneAt(new DockPoint(999, 1), Area));
        Assert.Equal(DockEdge.Right, DockGeometry.ZoneAt(new DockPoint(999, 300), Area));
        Assert.Equal(DockEdge.Left, DockGeometry.ZoneAt(new DockPoint(0, 300), Area));
        Assert.Equal(DockEdge.Left, DockGeometry.ZoneAt(new DockPoint(0, 1), Area));
        Assert.Equal(DockEdge.Bottom, DockGeometry.ZoneAt(new DockPoint(30, 599), Area));
        Assert.Equal(DockEdge.Bottom, DockGeometry.ZoneAt(new DockPoint(998, 599), Area));
        // The middle of the screen is no zone.
        Assert.Null(DockGeometry.ZoneAt(new DockPoint(500, 300), Area));
        // Nor is the top edge: there is nothing to dock to there.
        Assert.Null(DockGeometry.ZoneAt(new DockPoint(500, 2), Area));
    }

    [Fact]
    public void At_a_corner_the_nearer_edge_wins()
    {
        Assert.Equal(DockEdge.Bottom, DockGeometry.ZoneAt(new DockPoint(40, 595), Area));
        Assert.Equal(DockEdge.Left, DockGeometry.ZoneAt(new DockPoint(3, 560), Area));
        Assert.Equal(DockEdge.Right, DockGeometry.ZoneAt(new DockPoint(997, 570), Area));
    }

    [Fact]
    public void A_drop_that_misses_every_zone_docks_to_the_nearest_edge()
    {
        Assert.Equal(DockEdge.Left, DockGeometry.Nearest(new DockPoint(200, 250), Area));
        Assert.Equal(DockEdge.Right, DockGeometry.Nearest(new DockPoint(800, 250), Area));
        Assert.Equal(DockEdge.Bottom, DockGeometry.Nearest(new DockPoint(480, 500), Area));
        // Near the top it takes the closest of the three, not a fourth.
        Assert.Equal(DockEdge.Left, DockGeometry.Nearest(new DockPoint(300, 5), Area));
        Assert.Equal(new DockSpot(DockEdge.Left, 0.25), DockGeometry.Drop(new DockPoint(200, 150), Area));
    }

    [Fact]
    public void The_place_along_an_edge_is_a_share_from_the_top_or_from_the_left()
    {
        Assert.Equal(0.25, DockGeometry.PositionAlong(DockEdge.Right, new DockPoint(990, 150), Area), 6);
        Assert.Equal(0.75, DockGeometry.PositionAlong(DockEdge.Left, new DockPoint(5, 450), Area), 6);
        Assert.Equal(0.3, DockGeometry.PositionAlong(DockEdge.Bottom, new DockPoint(300, 590), Area), 6);
        Assert.Equal(0, DockGeometry.PositionAlong(DockEdge.Bottom, new DockPoint(-50, 590), Area));
        Assert.Equal(1, DockGeometry.PositionAlong(DockEdge.Right, new DockPoint(990, 5000), Area));
        // Dropped on the bottom edge, the position is the horizontal one.
        Assert.Equal(new DockSpot(DockEdge.Bottom, 0.5), DockGeometry.Drop(new DockPoint(500, 590), Area));
    }

    [Fact]
    public void A_docked_window_is_flush_with_its_edge_and_stays_on_the_area()
    {
        Assert.Equal(new DockBox(968, 270, 32, 60), DockGeometry.Place(DockEdge.Right, Area, 32, 60, 0.5));
        Assert.Equal(new DockBox(0, 270, 32, 60), DockGeometry.Place(DockEdge.Left, Area, 32, 60, 0.5));
        Assert.Equal(new DockBox(470, 568, 60, 32), DockGeometry.Place(DockEdge.Bottom, Area, 60, 32, 0.5));
        // Past either end it stops at the end, flush.
        Assert.Equal(0, DockGeometry.Place(DockEdge.Right, Area, 32, 60, 0).Top);
        Assert.Equal(540, DockGeometry.Place(DockEdge.Left, Area, 32, 60, 1).Top);
        Assert.Equal(0, DockGeometry.Place(DockEdge.Bottom, Area, 60, 32, -3).Left);
        Assert.Equal(940, DockGeometry.Place(DockEdge.Bottom, Area, 60, 32, 1).Left);
        // A work area that does not start at the origin.
        var offset = new DockBox(-9000, -9000, 1200, 800);
        Assert.Equal(new DockBox(-9000, -8800 - 30, 32, 60), DockGeometry.Place(DockEdge.Left, offset, 32, 60, 0.25));
    }

    [Fact]
    public void The_docked_glass_floats_a_gap_off_its_edge_and_off_the_ends()
    {
        var gap = DockGeometry.Gap;
        Assert.InRange(gap, 6, 8);
        Assert.Equal(new DockBox(1000 - gap - 32, 270, 32, 60), DockGeometry.Place(DockEdge.Right, Area, 32, 60, 0.5, gap));
        Assert.Equal(new DockBox(gap, 270, 32, 60), DockGeometry.Place(DockEdge.Left, Area, 32, 60, 0.5, gap));
        Assert.Equal(new DockBox(470, 600 - gap - 32, 60, 32), DockGeometry.Place(DockEdge.Bottom, Area, 60, 32, 0.5, gap));
        // At either end of the edge it keeps the same gap from the corner.
        Assert.Equal(gap, DockGeometry.Place(DockEdge.Right, Area, 32, 60, 0, gap).Top);
        Assert.Equal(600 - gap - 60, DockGeometry.Place(DockEdge.Left, Area, 32, 60, 1, gap).Top);
        Assert.Equal(gap, DockGeometry.Place(DockEdge.Bottom, Area, 60, 32, 0, gap).Left);
        Assert.Equal(1000 - gap - 60, DockGeometry.Place(DockEdge.Bottom, Area, 60, 32, 1, gap).Left);
    }

    [Fact]
    public void The_folded_strip_lies_down_on_the_bottom_edge()
    {
        Assert.Equal((32.0, 60.0), DockGeometry.FoldedSize(DockEdge.Right, quiet: false));
        Assert.Equal((32.0, 60.0), DockGeometry.FoldedSize(DockEdge.Left, quiet: false));
        Assert.Equal((60.0, 32.0), DockGeometry.FoldedSize(DockEdge.Bottom, quiet: false));
        Assert.Equal((12.0, 48.0), DockGeometry.FoldedSize(DockEdge.Right, quiet: true));
        Assert.Equal((48.0, 12.0), DockGeometry.FoldedSize(DockEdge.Bottom, quiet: true));
    }

    [Fact]
    public void The_bar_opens_inward_and_the_buttons_run_with_the_record_button_first()
    {
        Assert.Equal(new DockPoint(-1, 0), DockGeometry.Inward(DockEdge.Right));
        Assert.Equal(new DockPoint(1, 0), DockGeometry.Inward(DockEdge.Left));
        Assert.Equal(new DockPoint(0, -1), DockGeometry.Inward(DockEdge.Bottom));
        // Stacked, top to bottom, on the side edges; in a row, left to right, at the bottom.
        Assert.True(DockGeometry.ButtonsStackVertically(DockEdge.Right));
        Assert.True(DockGeometry.ButtonsStackVertically(DockEdge.Left));
        Assert.False(DockGeometry.ButtonsStackVertically(DockEdge.Bottom));
        foreach (var edge in DockGeometry.Edges)
            Assert.Equal(["record", "home"], DockGeometry.InButtonOrder(edge, "record", "home"));
        // The meter's bars: stacked on the upright strip, side by side on the lying one.
        Assert.True(DockGeometry.BarsStackVertically(DockEdge.Left));
        Assert.False(DockGeometry.BarsStackVertically(DockEdge.Bottom));
    }

    [Fact]
    public void Only_a_pull_away_from_the_edge_detaches_and_a_slide_along_it_never_does()
    {
        Assert.True(DockGeometry.Detaches(DockEdge.Right, -40, 0));
        Assert.True(DockGeometry.Detaches(DockEdge.Left, 40, 3));
        Assert.True(DockGeometry.Detaches(DockEdge.Bottom, 2, -40));
        Assert.False(DockGeometry.Detaches(DockEdge.Right, -10, 300));
        Assert.False(DockGeometry.Detaches(DockEdge.Right, 40, 0));
        Assert.False(DockGeometry.Detaches(DockEdge.Left, -40, 0));
        Assert.False(DockGeometry.Detaches(DockEdge.Bottom, 400, 5));
        Assert.Equal(300, DockGeometry.Along(DockEdge.Right, -10, 300));
        Assert.Equal(400, DockGeometry.Along(DockEdge.Bottom, 400, 5));
    }

    [Fact]
    public void The_edge_setting_reads_back_and_anything_else_is_the_right_edge()
    {
        foreach (var edge in DockGeometry.Edges) Assert.Equal(edge, DockGeometry.Parse(DockGeometry.Name(edge)));
        Assert.Equal(DockEdge.Left, DockGeometry.Parse(" Left "));
        Assert.Equal(DockEdge.Right, DockGeometry.Parse("top"));
        Assert.Equal(DockEdge.Right, DockGeometry.Parse(null));
        Assert.Equal("right", AppSettings.CreateDefault("C:\\Docs").Dock.Edge);
    }
}
