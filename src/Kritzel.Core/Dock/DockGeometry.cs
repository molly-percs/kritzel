namespace Kritzel.Core.Dock;

/// <summary>The screen edges the bar can dock to. The top is left out on purpose: title bars and menus live there.</summary>
public enum DockEdge
{
    Right,
    Left,
    Bottom,
}

public readonly record struct DockPoint(double X, double Y);

/// <summary>A rectangle in device-independent pixels; Core has no WPF, so the geometry brings its own.</summary>
public readonly record struct DockBox(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
    public DockPoint Centre => new(Left + Width / 2, Top + Height / 2);

    public bool Contains(DockPoint point) => point.X >= Left && point.X < Right && point.Y >= Top && point.Y < Bottom;
}

/// <summary>Where a bar dropped somewhere ends up: the edge it docks to and its place along that edge, 0 to 1.</summary>
public readonly record struct DockSpot(DockEdge Edge, double Position);

/// <summary>
/// Everything about where the bar may stand that needs no window: which edge
/// takes a drop, how far along it the bar sits, how big the folded strip is and
/// which way the buttons run on each edge. The window code only asks.
/// </summary>
/// <remarks>
/// The one rule of the layout is that the record button is always the one
/// toward the middle of the screen read the natural way: top to bottom on the
/// side edges, and on the bottom edge, where the buttons lie in a row, on the
/// left with the home button on its right. The bar always opens inward, away
/// from its edge, and it floats a <see cref="Gap"/> off that edge with all
/// four corners round, rather than standing flush on it.
/// </remarks>
public static class DockGeometry
{
    /// <summary>How thick the folded recording strip is, seen from its edge: the screen-edge-to-inside extent.</summary>
    public const double StripThickness = 32;
    /// <summary>How long that strip is along its edge.</summary>
    public const double StripLength = 60;
    public const double IdleThickness = 12;
    public const double IdleLength = 48;

    /// <summary>
    /// How far the glass floats off its screen edge, and off the ends of that
    /// edge. Flush on the edge, the bar looked like a piece of the screen's
    /// frame with one square side; six pixels, twelve of the screen's own at
    /// 200 %, make it read as a small object of its own, like the floating
    /// pills people know from other tools, and keep the quiet strip close
    /// enough to the edge that it never stands out over a window's content.
    /// </summary>
    public const double Gap = 6;

    /// <summary>
    /// How deep each drop zone reaches into the screen. Deep enough that a bar
    /// whose middle is 16 pixels from the edge is plainly over it, shallow
    /// enough that the zones stay at the edges and never cover the work.
    /// </summary>
    public const double ZoneThickness = 48;

    /// <summary>
    /// How far the pointer must go inward from where it pressed before the bar
    /// leaves its edge. Sliding along the edge never gets there, so the two
    /// drags cannot be mistaken for each other.
    /// </summary>
    public const double DetachDistance = 28;

    public static IReadOnlyList<DockEdge> Edges { get; } = [DockEdge.Right, DockEdge.Left, DockEdge.Bottom];

    /// <summary>The setting's word for an edge.</summary>
    public static string Name(DockEdge edge) => edge switch
    {
        DockEdge.Left => "left",
        DockEdge.Bottom => "bottom",
        _ => "right",
    };

    public static readonly IReadOnlyList<string> Names = ["right", "left", "bottom"];

    /// <summary>The edge a setting names; anything else is the right edge, where the bar always was.</summary>
    public static DockEdge Parse(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        "left" => DockEdge.Left,
        "bottom" => DockEdge.Bottom,
        _ => DockEdge.Right,
    };

    /// <summary>Whether the strip lies along a horizontal edge, so its long side runs left to right.</summary>
    public static bool IsHorizontal(DockEdge edge) => edge == DockEdge.Bottom;

    /// <summary>The folded strip: long along the edge, thin across it.</summary>
    public static (double Width, double Height) FoldedSize(DockEdge edge, bool quiet)
    {
        var (thickness, length) = quiet ? (IdleThickness, IdleLength) : (StripThickness, StripLength);
        return IsHorizontal(edge) ? (length, thickness) : (thickness, length);
    }

    /// <summary>Which way the bar opens, as a unit step: always away from its edge.</summary>
    public static DockPoint Inward(DockEdge edge) => edge switch
    {
        DockEdge.Left => new(1, 0),
        DockEdge.Bottom => new(0, -1),
        _ => new(-1, 0),
    };

    /// <summary>Whether the quiet strip's buttons stand one above the other (the side edges) or side by side (the bottom).</summary>
    public static bool ButtonsStackVertically(DockEdge edge) => !IsHorizontal(edge);

    /// <summary>
    /// Whether the recording meter's bars are stacked top to bottom, each growing
    /// sideways from the middle line, as on a thin upright strip; on the bottom
    /// edge they stand side by side and grow up and down.
    /// </summary>
    public static bool BarsStackVertically(DockEdge edge) => !IsHorizontal(edge);

    /// <summary>
    /// The quiet strip's two buttons in the order they are laid out, first being
    /// the top one on a side edge and the left one on the bottom: record first,
    /// kritzel's home after, on every edge.
    /// </summary>
    public static IReadOnlyList<T> InButtonOrder<T>(DockEdge edge, T record, T home) => [record, home];

    /// <summary>The whole edge as a drop zone: its full length, <see cref="ZoneThickness"/> deep.</summary>
    public static DockBox Zone(DockEdge edge, DockBox area) => edge switch
    {
        DockEdge.Left => new(area.Left, area.Top, ZoneThickness, area.Height),
        DockEdge.Bottom => new(area.Left, area.Bottom - ZoneThickness, area.Width, ZoneThickness),
        _ => new(area.Right - ZoneThickness, area.Top, ZoneThickness, area.Height),
    };

    /// <summary>How far a point is from an edge of the area; negative past it.</summary>
    public static double Distance(DockEdge edge, DockPoint point, DockBox area) => edge switch
    {
        DockEdge.Left => point.X - area.Left,
        DockEdge.Bottom => area.Bottom - point.Y,
        _ => area.Right - point.X,
    };

    /// <summary>
    /// The zone a point is over, or none. At a corner, where two zones overlap,
    /// the nearer edge wins, so the highlight is the one a drop would dock to.
    /// </summary>
    public static DockEdge? ZoneAt(DockPoint point, DockBox area)
    {
        DockEdge? found = null;
        var best = double.MaxValue;
        foreach (var edge in Edges)
        {
            if (!Zone(edge, area).Contains(point)) continue;
            var distance = Distance(edge, point, area);
            if (distance >= best) continue;
            best = distance;
            found = edge;
        }
        return found;
    }

    /// <summary>The edge nearest a point, for a drop that missed every zone.</summary>
    public static DockEdge Nearest(DockPoint point, DockBox area)
    {
        var nearest = DockEdge.Right;
        var best = double.MaxValue;
        foreach (var edge in Edges)
        {
            var distance = Distance(edge, point, area);
            if (distance >= best) continue;
            best = distance;
            nearest = edge;
        }
        return nearest;
    }

    /// <summary>Where a drop with the bar's middle at <paramref name="centre"/> docks: onto the zone it is over, else the nearest edge.</summary>
    public static DockSpot Drop(DockPoint centre, DockBox area)
    {
        var edge = ZoneAt(centre, area) ?? Nearest(centre, area);
        return new DockSpot(edge, PositionAlong(edge, centre, area));
    }

    /// <summary>A point's place along an edge as a share of its length: from the top on the side edges, from the left on the bottom.</summary>
    public static double PositionAlong(DockEdge edge, DockPoint point, DockBox area)
    {
        var (along, start, length) = IsHorizontal(edge) ? (point.X, area.Left, area.Width) : (point.Y, area.Top, area.Height);
        return length > 0 ? Math.Clamp((along - start) / length, 0, 1) : 0.5;
    }

    /// <summary>
    /// Where a box of <paramref name="width"/> by <paramref name="height"/>
    /// stands when docked: <paramref name="gap"/> off its edge, its middle at
    /// <paramref name="position"/> along it, but never nearer either end of the
    /// area than that same gap.
    /// </summary>
    /// <param name="gap">
    /// None for the window, which stands flush on the edge so that the room
    /// between the glass and the edge is inside it; <see cref="Gap"/> for the
    /// glass. The share along the edge is always of the whole area, so one
    /// position means the same place for the window and for the glass.
    /// </param>
    public static DockBox Place(DockEdge edge, DockBox area, double width, double height, double position, double gap = 0)
    {
        var share = double.IsFinite(position) ? Math.Clamp(position, 0, 1) : 0.5;
        if (IsHorizontal(edge))
        {
            var left = Math.Clamp(area.Left + share * area.Width - width / 2, area.Left + gap, Math.Max(area.Left + gap, area.Right - gap - width));
            return new DockBox(left, area.Bottom - gap - height, width, height);
        }
        var top = Math.Clamp(area.Top + share * area.Height - height / 2, area.Top + gap, Math.Max(area.Top + gap, area.Bottom - gap - height));
        return new DockBox(edge == DockEdge.Left ? area.Left + gap : area.Right - gap - width, top, width, height);
    }

    /// <summary>How far the pointer has moved away from the edge since it pressed, in pixels: negative toward the edge.</summary>
    public static double Away(DockEdge edge, double dx, double dy) => edge switch
    {
        DockEdge.Left => dx,
        DockEdge.Bottom => -dy,
        _ => -dx,
    };

    /// <summary>How far it has moved along the edge since it pressed.</summary>
    public static double Along(DockEdge edge, double dx, double dy) => IsHorizontal(edge) ? dx : dy;

    /// <summary>Whether a drag that has moved the pointer by this much has pulled the bar off its edge.</summary>
    public static bool Detaches(DockEdge edge, double dx, double dy) => Away(edge, dx, dy) >= DetachDistance;
}
