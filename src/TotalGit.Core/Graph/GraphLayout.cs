using TotalGit.Core.Git;

namespace TotalGit.Core.Graph;

/// <summary>
/// Assigns commits to lanes and produces the line segments for each row. Commits must be in
/// topological order (children before parents). Lanes keep a fixed column for their lifetime
/// so branches do not shift sideways as others end.
/// <para>
/// A merge's line to its other parent gets a lane too, for the commits that may follow on it. When that parent turns
/// out to be on another line already (main merged into bugs, while features carries on from main), the lane would hold
/// no commit at all: such a line runs in the gap beside the merge's own lane instead (<see cref="GraphGapLink"/>).
/// </para>
/// </summary>
public static class GraphLayout
{
    public const int PaletteSize = 10;

    public static GraphLayoutResult Compute(IReadOnlyList<CommitInfo> commits, IReadOnlySet<string>? trunk = null)
    {
        var builder = new GraphLayoutBuilder(trunk);
        builder.Append(commits);
        return builder.ToResult();
    }
}

/// <summary>
/// Incremental form of <see cref="GraphLayout"/>: keeps lane state between <see cref="Append"/>
/// calls so further pages of history extend the graph without recomputing earlier rows.
/// </summary>
/// <param name="trunk">
/// Commits on a main-line branch's first-parent line: the line from such a commit down to its first parent, when
/// that is one too, is marked <see cref="GraphSegment.Trunk"/>.
/// </param>
public sealed class GraphLayoutBuilder(IReadOnlySet<string>? trunk = null)
{
    /// <summary>How often the lanes are laid out again before giving up on running lines in gaps.</summary>
    private const int MaxPasses = 8;

    /// <summary>A merge's line to one of its other parents.</summary>
    private readonly record struct MergeLine(string Merge, string Parent);

    private sealed class Lane(string expectedSha, int color)
    {
        public string ExpectedSha { get; set; } = expectedSha;
        public int Color { get; } = color;

        /// <summary>The lane carries a main-line branch from one of its commits down to the next.</summary>
        public bool Trunk { get; set; }

        /// <summary>The merge line the lane was started for, until it reaches the parent.</summary>
        public MergeLine? For { get; set; }
    }

    private readonly List<Lane?> _lanes = [];
    private readonly List<GraphRow> _rows = [];
    private int _nextColor;
    private int _maxLanes;

    /// <summary>Merge lines whose lane reached a parent that another line had already got to.</summary>
    private readonly List<MergeLine> _emptyLanes = [];

    /// <summary>Merge lines to give no lane, as they run in a gap.</summary>
    private IReadOnlySet<MergeLine> _inGaps = new HashSet<MergeLine>();

    public int RowCount => _rows.Count;

    public GraphLayoutResult ToResult()
    {
        // Lines with an empty lane go in a gap, which needs the lanes laid out again without them. That can bring out
        // more: a merge that shared one of those lanes now has its own. A line whose gap is taken keeps its lane.
        var layout = this;
        var inGaps = new HashSet<MergeLine>();
        var keepLane = new HashSet<MergeLine>();
        for (var pass = 0; pass < MaxPasses; pass++)
        {
            var found = layout._emptyLanes.Where(l => !keepLane.Contains(l)).ToList();
            var (rows, blocked) = layout.WithGapLinks(inGaps);
            if (found.Count == 0 && blocked.Count == 0) return new GraphLayoutResult(rows, layout._maxLanes);

            inGaps.UnionWith(found);
            inGaps.ExceptWith(blocked);
            keepLane.UnionWith(blocked);
            layout = new GraphLayoutBuilder(trunk) { _inGaps = inGaps.ToHashSet() };
            layout.Append(_rows.Select(r => r.Commit));
        }
        return new GraphLayoutResult(_rows.ToArray(), _maxLanes);
    }

    /// <summary>The rows with these merge lines in the gaps, and the lines whose gap another one is in.</summary>
    private (GraphRow[] Rows, List<MergeLine> Blocked) WithGapLinks(IReadOnlySet<MergeLine> lines)
    {
        var rows = _rows.ToArray();
        var blocked = new List<MergeLine>();
        if (lines.Count == 0) return (rows, blocked);

        var rowOf = new Dictionary<string, int>(rows.Length, StringComparer.Ordinal);
        for (var i = 0; i < rows.Length; i++) rowOf.TryAdd(rows[i].Commit.Sha, i);

        // Each gap (by the lane on its left) and the last row a line in it gets to.
        var takenTo = new Dictionary<int, int>();
        var links = new Dictionary<int, List<GraphGapLink>>();
        foreach (var line in lines.OrderBy(l => rowOf[l.Merge]))
        {
            var (start, end) = (rowOf[line.Merge], rowOf[line.Parent]);
            var (lane, to) = (rows[start].Lane, rows[end].Lane);
            var right = to >= lane;
            var gap = right ? lane : lane - 1;
            if (takenTo.TryGetValue(gap, out var last) && last >= start)
            {
                blocked.Add(line);
                continue;
            }
            takenTo[gap] = end;
            for (var i = start; i <= end; i++)
            {
                if (!links.TryGetValue(i, out var onRow)) links[i] = onRow = [];
                onRow.Add(new GraphGapLink(lane, right, to, i == start ? GapLinkPart.Start : i == end ? GapLinkPart.End : GapLinkPart.Pass,
                    rows[end].ColorIndex));
            }
        }
        foreach (var (i, onRow) in links)
            rows[i] = new GraphRow(rows[i].Commit, rows[i].Lane, rows[i].ColorIndex, rows[i].Segments, rows[i].Dots, onRow);
        return (rows, blocked);
    }

    public void Append(IEnumerable<CommitInfo> commits)
    {
        foreach (var commit in commits) _rows.Add(Layout(commit));
    }

    /// <summary>A commit's node: its lane, and the lanes that come down into it.</summary>
    private sealed record Node(CommitInfo Commit, int Lane, int Color, List<int> Converging);

    /// <summary>Lays out one row: one commit's node, or a node for each merge of a sweep.</summary>
    private GraphRow Layout(CommitInfo commit)
    {
        var lanes = _lanes;
        var segments = new List<GraphSegment>();
        var nodes = new List<Node>();
        // Lanes that start on this row, so have no line coming down from above.
        var started = new HashSet<int>();
        foreach (var c in commit.Sweep ?? [commit])
        {
            var converging = new List<int>();
            for (var i = 0; i < lanes.Count; i++)
                if (lanes[i]?.ExpectedSha == c.Sha) converging.Add(i);

            if (converging.Count > 0)
            {
                // A main-line branch keeps its lane where others join it, so its line stays straight.
                var lane = converging.FirstOrDefault(i => lanes[i]!.Trunk, converging[0]);
                nodes.Add(new Node(c, lane, lanes[lane]!.Color, converging));
            }
            else
            {
                var lane = FirstFree(exclude: null);
                var color = _nextColor++ % GraphLayout.PaletteSize;
                Set(lane, new Lane(c.Sha, color));
                started.Add(lane);
                nodes.Add(new Node(c, lane, color, converging));
            }
        }

        // Top half: converging lanes curve into their node, all others pass straight through.
        for (var i = 0; i < lanes.Count; i++)
        {
            var lane = lanes[i];
            if (lane is null || started.Contains(i)) continue;
            segments.Add(nodes.FirstOrDefault(n => n.Converging.Contains(i)) is { } node
                ? new GraphSegment(i, RowAnchor.Top, node.Lane, RowAnchor.Middle, lane.Color, lane.Trunk && i == node.Lane,
                    lane.For is not null && i != node.Lane)
                : new GraphSegment(i, RowAnchor.Top, i, RowAnchor.Bottom, lane.Color, lane.Trunk));
        }

        var freedThisRow = new HashSet<int>();
        foreach (var node in nodes)
        {
            foreach (var i in node.Converging.Where(i => i != node.Lane))
            {
                // A sweep's row has several nodes, so its lines stay in lanes.
                if (lanes[i]!.For is { } line && commit.Sweep is null) _emptyLanes.Add(line);
                lanes[i] = null;
                freedThisRow.Add(i);
            }
        }

        // Bottom half: first parent continues in the node's lane, extra parents branch out.
        foreach (var (c, nodeLane, nodeColor, _) in nodes)
        {
            var parents = c.ParentShas;
            if (parents.Count == 0)
            {
                lanes[nodeLane] = null;
                continue;
            }

            var onTrunk = trunk is not null && trunk.Contains(c.Sha) && trunk.Contains(parents[0]);
            lanes[nodeLane]!.ExpectedSha = parents[0];
            lanes[nodeLane]!.For = null;
            lanes[nodeLane]!.Trunk = onTrunk;
            segments.Add(new GraphSegment(nodeLane, RowAnchor.Middle, nodeLane, RowAnchor.Bottom, nodeColor, onTrunk));

            foreach (var parent in parents.Skip(1))
            {
                var line = new MergeLine(c.Sha, parent);
                if (_inGaps.Contains(line)) continue;

                var existing = -1;
                for (var i = 0; i < lanes.Count; i++)
                    if (i != nodeLane && lanes[i]?.ExpectedSha == parent) { existing = i; break; }

                if (existing >= 0)
                {
                    segments.Add(new GraphSegment(nodeLane, RowAnchor.Middle, existing, RowAnchor.Bottom, lanes[existing]!.Color));
                    continue;
                }

                var target = FirstFree(freedThisRow);
                var color = _nextColor++ % GraphLayout.PaletteSize;
                Set(target, new Lane(parent, color) { For = commit.Sweep is null ? line : null });
                segments.Add(new GraphSegment(nodeLane, RowAnchor.Middle, target, RowAnchor.Bottom, color));
            }
        }

        _maxLanes = Math.Max(_maxLanes, lanes.Count);
        while (lanes.Count > 0 && lanes[^1] is null) lanes.RemoveAt(lanes.Count - 1);

        var last = nodes.MaxBy(n => n.Lane)!;
        return new GraphRow(commit, last.Lane, last.Color, segments,
            commit.Sweep is null ? null : nodes.Select(n => new GraphDot(n.Lane, n.Color)).ToArray());
    }

    private int FirstFree(HashSet<int>? exclude)
    {
        for (var i = 0; i < _lanes.Count; i++)
            if (_lanes[i] is null && (exclude is null || !exclude.Contains(i))) return i;
        return _lanes.Count;
    }

    private void Set(int index, Lane lane)
    {
        while (_lanes.Count <= index) _lanes.Add(null);
        _lanes[index] = lane;
    }
}
