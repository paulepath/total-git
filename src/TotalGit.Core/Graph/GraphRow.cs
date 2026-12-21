using TotalGit.Core.Git;

namespace TotalGit.Core.Graph;

/// <summary>Vertical anchor inside a row: top edge, node centre, or bottom edge.</summary>
public enum RowAnchor
{
    Top,
    Middle,
    Bottom,
}

/// <summary>A line drawn within a single row, from one lane/anchor to another.</summary>
/// <param name="Trunk">Part of a main-line branch's line (main, features, bugs), drawn heavier.</param>
/// <param name="MergeLink">Runs from a merge to its other parent, in a column with no commits of its own.</param>
public readonly record struct GraphSegment(int FromLane, RowAnchor From, int ToLane, RowAnchor To, int ColorIndex, bool Trunk = false, bool MergeLink = false);

/// <summary>Which part of a <see cref="GraphGapLink"/> a row holds.</summary>
public enum GapLinkPart
{
    /// <summary>Leaves the merge's node sideways and turns down into the gap.</summary>
    Start,

    /// <summary>Straight down the gap.</summary>
    Pass,

    /// <summary>Comes down the gap and turns across into the other parent's node.</summary>
    End,
}

/// <summary>
/// One row's part of a merge's line to its other parent, run in the gap beside the merge's lane rather than in a
/// column of its own.
/// </summary>
/// <param name="Lane">The merge's lane.</param>
/// <param name="Right">The gap is on that lane's right, else its left: the side the other parent is on.</param>
/// <param name="ToLane">The other parent's lane.</param>
/// <param name="ColorIndex">The other parent's colour.</param>
public readonly record struct GraphGapLink(int Lane, bool Right, int ToLane, GapLinkPart Part, int ColorIndex);

/// <summary>One merge's dot on the row of a sweep of update merges.</summary>
public readonly record struct GraphDot(int Lane, int ColorIndex);

public sealed class GraphRow(CommitInfo commit, int lane, int colorIndex, IReadOnlyList<GraphSegment> segments, IReadOnlyList<GraphDot>? dots = null,
    IReadOnlyList<GraphGapLink>? gapLinks = null)
{
    public CommitInfo Commit { get; } = commit;
    public int Lane { get; } = lane;
    public int ColorIndex { get; } = colorIndex;
    public IReadOnlyList<GraphSegment> Segments { get; } = segments;

    /// <summary>For a sweep of update merges, a dot per merge (<see cref="Lane"/> is the rightmost one's); else empty.</summary>
    public IReadOnlyList<GraphDot> Dots { get; } = dots ?? [];

    /// <summary>Merge lines that run between lanes on this row.</summary>
    public IReadOnlyList<GraphGapLink> GapLinks { get; } = gapLinks ?? [];
}

public sealed class GraphLayoutResult(IReadOnlyList<GraphRow> rows, int laneCount)
{
    public IReadOnlyList<GraphRow> Rows { get; } = rows;
    public int LaneCount { get; } = laneCount;
}
