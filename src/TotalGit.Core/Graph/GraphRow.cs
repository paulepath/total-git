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
public readonly record struct GraphSegment(int FromLane, RowAnchor From, int ToLane, RowAnchor To, int ColorIndex, bool Trunk = false);

/// <summary>One merge's dot on the row of a sweep of update merges.</summary>
public readonly record struct GraphDot(int Lane, int ColorIndex);

public sealed class GraphRow(CommitInfo commit, int lane, int colorIndex, IReadOnlyList<GraphSegment> segments, IReadOnlyList<GraphDot>? dots = null)
{
    public CommitInfo Commit { get; } = commit;
    public int Lane { get; } = lane;
    public int ColorIndex { get; } = colorIndex;
    public IReadOnlyList<GraphSegment> Segments { get; } = segments;

    /// <summary>For a sweep of update merges, a dot per merge (<see cref="Lane"/> is the rightmost one's); else empty.</summary>
    public IReadOnlyList<GraphDot> Dots { get; } = dots ?? [];
}

public sealed class GraphLayoutResult(IReadOnlyList<GraphRow> rows, int laneCount)
{
    public IReadOnlyList<GraphRow> Rows { get; } = rows;
    public int LaneCount { get; } = laneCount;
}
