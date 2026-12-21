using TotalGit.Core.Git;
using TotalGit.Core.Graph;

namespace TotalGit.Core.Tests;

public class GraphLayoutTests
{
    private static CommitInfo C(string sha, params string[] parents) =>
        new(sha, parents, "A", "a@example.com", DateTimeOffset.UnixEpoch, sha);

    private static int[] Lanes(GraphLayoutResult r) => r.Rows.Select(x => x.Lane).ToArray();

    [Fact]
    public void Linear_history_stays_in_one_lane()
    {
        var r = GraphLayout.Compute([C("c", "b"), C("b", "a"), C("a")]);

        Assert.Equal([0, 0, 0], Lanes(r));
        Assert.Equal(1, r.LaneCount);
        Assert.All(r.Rows, row => Assert.Equal(r.Rows[0].ColorIndex, row.ColorIndex));
        // Root commit has only an incoming line, no outgoing one.
        Assert.DoesNotContain(r.Rows[2].Segments, s => s.From == RowAnchor.Middle);
    }

    [Fact]
    public void Branch_and_merge_uses_second_lane()
    {
        // m merges f into main; f and b both descend from a.
        var r = GraphLayout.Compute([C("m", "b", "f"), C("f", "a"), C("b", "a"), C("a")]);

        Assert.Equal([0, 1, 0, 0], Lanes(r));
        Assert.Equal(2, r.LaneCount);
        Assert.Contains(r.Rows[0].Segments, s => s is { FromLane: 0, From: RowAnchor.Middle, ToLane: 1, To: RowAnchor.Bottom });
        // Lane 1 converges back into lane 0 at the fork point.
        Assert.Contains(r.Rows[3].Segments, s => s is { FromLane: 1, From: RowAnchor.Top, ToLane: 0, To: RowAnchor.Middle });
        Assert.NotEqual(r.Rows[0].ColorIndex, r.Rows[1].ColorIndex);
    }

    [Fact]
    public void Two_branch_tips_sharing_a_parent_converge_at_parent()
    {
        var r = GraphLayout.Compute([C("x", "a"), C("y", "a"), C("a")]);

        Assert.Equal([0, 1, 0], Lanes(r));
        var converge = r.Rows[2].Segments.Where(s => s.To == RowAnchor.Middle).ToList();
        Assert.Equal(2, converge.Count);
        Assert.Contains(converge, s => s.FromLane == 1 && s.ToLane == 0);
    }

    [Fact]
    public void Octopus_merge_opens_a_lane_per_extra_parent()
    {
        var r = GraphLayout.Compute([C("m", "a", "b", "c"), C("c", "r"), C("b", "r"), C("a", "r"), C("r")]);

        Assert.Equal([0, 2, 1, 0, 0], Lanes(r));
        Assert.Equal(3, r.LaneCount);
        Assert.Equal(3, r.Rows[0].Segments.Count(s => s.From == RowAnchor.Middle));
    }

    [Fact]
    public void Multiple_roots_get_their_own_lanes()
    {
        var r = GraphLayout.Compute([C("m", "a", "z"), C("z"), C("a")]);

        Assert.Equal([0, 1, 0], Lanes(r));
        Assert.DoesNotContain(r.Rows[1].Segments, s => s.From == RowAnchor.Middle);
    }

    [Fact]
    public void Freed_lane_is_reused_by_later_branch()
    {
        // f1 branch ends (merges into a) before f2 branch starts.
        var r = GraphLayout.Compute([
            C("t2", "m2", "f2"), C("f2", "m2"), C("m2", "t1"),
            C("t1", "a", "f1"), C("f1", "a"), C("a"),
        ]);

        Assert.Equal([0, 1, 0, 0, 1, 0], Lanes(r));
        Assert.Equal(2, r.LaneCount);
    }

    [Fact]
    public void Missing_parent_leaves_lane_open_to_bottom()
    {
        var r = GraphLayout.Compute([C("b", "a")]);

        Assert.Contains(r.Rows[0].Segments, s => s is { From: RowAnchor.Middle, To: RowAnchor.Bottom });
    }

    [Fact]
    public void Trunk_lines_are_marked_and_keep_their_lane_where_branches_join()
    {
        // main is m -> b -> a; f branches off a and is laid out first, so without the trunk it would take lane 0.
        var r = GraphLayout.Compute([C("f", "a"), C("m", "b"), C("b", "a"), C("a")], new HashSet<string> { "m", "b", "a" });

        var m = r.Rows[1];
        Assert.Contains(m.Segments, s => s is { FromLane: var l, From: RowAnchor.Middle, To: RowAnchor.Bottom, Trunk: true } && l == m.Lane);
        // f's line is not trunk.
        Assert.All(r.Rows[0].Segments, s => Assert.False(s.Trunk));
        // At a, main's lane takes the node and f's line curves in.
        Assert.Equal(m.Lane, r.Rows[3].Lane);
        Assert.Contains(r.Rows[3].Segments, s => s is { From: RowAnchor.Top, To: RowAnchor.Middle, Trunk: true });
        Assert.Contains(r.Rows[3].Segments, s => s is { From: RowAnchor.Top, To: RowAnchor.Middle, Trunk: false });
    }

    /// <summary>Features' line (f2, f1), which carries on from main (m).</summary>
    private static readonly HashSet<string> Features = ["f2", "f1", "m", "r"];

    [Fact]
    public void A_merge_of_a_commit_on_another_line_runs_beside_the_merges_lane()
    {
        // main (m) was merged into bugs (b2).
        var r = GraphLayout.Compute([C("b2", "b1", "m"), C("f2", "f1"), C("f1", "m"), C("m", "r"), C("b1", "r"), C("r")], Features);

        Assert.Equal([0, 1, 1, 1, 0, 1], Lanes(r));
        Assert.Equal(2, r.LaneCount);
        var main = r.Rows[3].ColorIndex;
        Assert.Equal([
            new GraphGapLink(0, true, 1, GapLinkPart.Start, main),
            new GraphGapLink(0, true, 1, GapLinkPart.Pass, main),
            new GraphGapLink(0, true, 1, GapLinkPart.Pass, main),
            new GraphGapLink(0, true, 1, GapLinkPart.End, main),
        ], r.Rows.SelectMany(row => row.GapLinks));
        // The merge has no other line but the one to its first parent.
        Assert.Single(r.Rows[0].Segments, s => s.From == RowAnchor.Middle);
    }

    [Fact]
    public void A_merge_right_of_the_other_line_uses_the_gap_on_its_left()
    {
        var r = GraphLayout.Compute([C("f2", "f1"), C("b2", "b1", "m"), C("f1", "m"), C("m", "r"), C("b1", "r"), C("r")]);

        Assert.Equal([0, 1, 0, 0, 1, 0], Lanes(r));
        Assert.Equal([GapLinkPart.Start, GapLinkPart.Pass, GapLinkPart.End], r.Rows.SelectMany(row => row.GapLinks).Select(l => l.Part));
        Assert.All(r.Rows.SelectMany(row => row.GapLinks), l => Assert.True(l is { Lane: 1, Right: false, ToLane: 0 }));
    }

    [Fact]
    public void A_merge_keeps_its_lane_when_the_gap_is_taken_or_its_commits_follow()
    {
        // Both of bugs' merges (b3, b2) bring in a commit on f3's line, and the first line is still going at the second merge.
        var r = GraphLayout.Compute([
            C("f3", "f2"), C("b3", "b2", "f0"), C("b2", "b1", "f1"), C("f2", "f1"), C("f1", "f0"), C("f0", "r"), C("b1", "r"), C("r"),
        ]);

        Assert.Equal(["b3", "b2", "f2", "f1", "f0"], r.Rows.Where(row => row.GapLinks.Count > 0).Select(row => row.Commit.Sha));
        Assert.All(r.Rows, row => Assert.InRange(row.GapLinks.Count, 0, 1));
        // The second merge's line comes into f1 from a lane of its own.
        Assert.Equal("f1", Assert.Single(r.Rows, row => row.Segments.Any(s => s.MergeLink)).Commit.Sha);

        // An ordinary merged branch has commits on its line, so it's not one of these.
        var merged = GraphLayout.Compute([C("m", "b", "f"), C("f", "a"), C("b", "a"), C("a")]);
        Assert.All(merged.Rows, row => Assert.Empty(row.GapLinks));
    }

    [Fact]
    public void A_merge_whose_other_parent_is_not_loaded_keeps_its_lane_until_it_is()
    {
        var builder = new GraphLayoutBuilder(Features);
        builder.Append([C("b2", "b1", "m"), C("f2", "f1")]);
        var first = builder.ToResult();
        Assert.All(first.Rows, row => Assert.Empty(row.GapLinks));
        Assert.Equal(2, first.Rows[0].Segments.Count(s => s.From == RowAnchor.Middle));

        builder.Append([C("f1", "m"), C("m", "r"), C("b1", "r"), C("r")]);
        Assert.Equal(4, builder.ToResult().Rows.Count(row => row.GapLinks.Count > 0));
    }
}
