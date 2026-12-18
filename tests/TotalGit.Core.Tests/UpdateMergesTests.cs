using TotalGit.Core.Git;
using TotalGit.Core.Graph;

namespace TotalGit.Core.Tests;

public class UpdateMergesTests
{
    private static CommitInfo C(string sha, params string[] parents) =>
        new(sha, parents, "a", "a@example.com", DateTimeOffset.UnixEpoch, sha);

    private static HashSet<string> Set(params string[] shas) => new(shas, StringComparer.Ordinal);

    private static string[] Shas(IReadOnlyList<CommitInfo> commits) => commits.Select(c => c.Sha).ToArray();

    private static string[] Parents(IReadOnlyList<CommitInfo> commits, string sha) => commits.Single(c => c.Sha == sha).ParentShas.ToArray();

    /// <summary>features is f3-f2-f1; branches a and b (one commit each) have had f2 then f3 merged in.</summary>
    private static readonly IReadOnlyList<CommitInfo> Swept =
    [
        C("a+f3", "a+f2", "f3"), C("b+f3", "b+f2", "f3"), C("f3", "f2"),
        C("a+f2", "a1", "f2"), C("b+f2", "b1", "f2"), C("f2", "f1"),
        C("a1", "f1"), C("b1", "f1"), C("f1"),
    ];

    private static readonly HashSet<string> Features = Set("f3", "f2", "f1");
    private static readonly HashSet<string> Updates = Set("a+f3", "b+f3", "a+f2", "b+f2");

    [Fact]
    public void Finds_merges_of_a_main_line_into_a_branch()
    {
        Assert.Equal(["a+f3", "b+f3", "a+f2", "b+f2"], Shas(UpdateMerges.Find(Swept, Features)));
    }

    [Fact]
    public void Pull_requests_merged_and_branches_merged_into_each_other_are_not_updates()
    {
        IReadOnlyList<CommitInfo> commits = [C("pr", "f1", "b+a"), C("b+a", "b1", "a1"), C("b1", "f1"), C("a1", "f1"), C("f1")];

        Assert.Empty(UpdateMerges.Find(commits, Set("pr", "f1")));
    }

    [Fact]
    public void Hiding_puts_each_branch_back_on_its_last_commit()
    {
        var p = UpdateMerges.Hide(Swept, Updates, Features, Set());

        Assert.Equal(["f3", "f2", "a1", "b1", "f1"], Shas(p.Commits));
        Assert.Equal("a1", p.ShownAs["a+f3"]);
        Assert.Equal("a1", p.ShownAs["a+f2"]);
        Assert.Equal(["b+f3", "b+f2"], p.Groups["b1"]);
    }

    [Fact]
    public void A_commit_above_an_update_follows_on_from_the_commit_below_it()
    {
        var p = UpdateMerges.Hide([C("a2", "a+f1"), C("a+f1", "a1", "f1"), C("a1", "f0"), C("f1", "f0"), C("f0")],
            Set("a+f1"), Set("f1", "f0"), Set());

        Assert.Equal(["a1"], Parents(p.Commits, "a2"));
    }

    [Fact]
    public void A_merged_pull_request_joins_its_branchs_last_commit()
    {
        var p = UpdateMerges.Hide([C("pr", "f2", "a+f2"), C("a+f2", "a1", "f2"), C("f2", "f1"), C("a1", "f1"), C("f1")],
            Set("a+f2"), Set("pr", "f2", "f1"), Set());

        Assert.Equal(["f2", "a1"], Parents(p.Commits, "pr"));
    }

    [Fact]
    public void A_merge_kept_for_its_own_changes_takes_the_updates_above_it()
    {
        // a+f2 had a conflict fixed, so it isn't in the list to hide.
        var p = UpdateMerges.Hide(Swept, Set("a+f3"), Features, Set());

        Assert.Equal("a+f2", p.ShownAs["a+f3"]);
        Assert.Contains("a+f2", Shas(p.Commits));
    }

    [Fact]
    public void Opening_a_commits_updates_shows_all_of_them_and_no_others()
    {
        var p = UpdateMerges.Hide(Swept, Updates, Features, Set("a1"));

        Assert.Equal(["a+f3", "f3", "a+f2", "f2", "a1", "b1", "f1"], Shas(p.Commits));
        Assert.Equal(["a+f2", "f3"], Parents(p.Commits, "a+f3"));
        Assert.Equal(2, p.Groups["a1"].Count);
    }

    [Fact]
    public void A_branch_that_starts_with_an_update_keeps_it()
    {
        // Nothing of the branch's own below it: hiding it would put the branch's name on a main line's commit.
        var p = UpdateMerges.Hide([C("a+f3", "a+f2", "f3"), C("f3", "f2"), C("a+f2", "f1", "f2"), C("f2", "f1"), C("f1")],
            Set("a+f3", "a+f2"), Features, Set());

        Assert.Equal(["f3", "a+f2", "f2", "f1"], Shas(p.Commits));
        Assert.Equal("a+f2", p.ShownAs["a+f3"]);
    }

    [Fact]
    public void An_update_on_a_commit_not_loaded_yet_stays()
    {
        var p = UpdateMerges.Hide([C("a+f1", "older", "f1"), C("f1")], Set("a+f1"), Set("f1"), Set());

        Assert.Equal(["a+f1", "f1"], Shas(p.Commits));
    }

    [Fact]
    public void A_sweep_folds_into_one_row()
    {
        var p = UpdateMerges.Fold(Swept, Updates, Set());

        var top = CommitInfo.UpdateSweepSha("b+f3");
        Assert.Equal([top, "f3", CommitInfo.UpdateSweepSha("b+f2"), "f2", "a1", "b1", "f1"], Shas(p.Rows));
        Assert.Equal(top, p.ShownAs["a+f3"]);
        Assert.Equal(["a+f3", "b+f3"], Shas(p.Rows[0].Sweep!));
        Assert.True(p.Rows[0].IsPlaceholder);
        Assert.True(CommitInfo.IsPlaceholderSha(top));
    }

    [Fact]
    public void An_opened_sweep_shows_its_merges()
    {
        var p = UpdateMerges.Fold(Swept, Updates, Set("b+f3"));

        Assert.Equal(["a+f3", "b+f3", "f3"], Shas(p.Rows)[..3]);
        Assert.Equal(2, p.Sweeps.Count);
    }

    [Fact]
    public void One_update_alone_or_of_another_commit_does_not_fold()
    {
        IReadOnlyList<CommitInfo> rows = [C("a+f2", "a1", "f2"), C("b+f1", "b1", "f1")];

        Assert.Equal(rows, UpdateMerges.Fold(rows, Set("a+f2", "b+f1"), Set()).Rows);
    }

    [Fact]
    public void A_folded_sweep_is_laid_out_with_a_dot_on_each_branchs_line()
    {
        var rows = GraphLayout.Compute(UpdateMerges.Fold(Swept, Updates, Set()).Rows, Features).Rows;
        var unfolded = GraphLayout.Compute(Swept, Features).Rows;

        var top = rows[0];
        Assert.Equal(2, top.Dots.Count);
        Assert.Equal(2, top.Dots.Select(d => d.Lane).Distinct().Count());
        Assert.Equal(top.Dots.Max(d => d.Lane), top.Lane);
        // Nothing comes down into the branches' newest merges.
        Assert.DoesNotContain(top.Segments, s => s.From == RowAnchor.Top);
        // The second sweep's dots sit on the lines the first one started, and the lines carry on to the branches' commits.
        Assert.Equal(top.Dots.Select(d => d.Lane), rows[2].Dots.Select(d => d.Lane));
        Assert.Equal(top.Dots[0].Lane, rows.Single(r => r.Commit.Sha == "a1").Lane);
        Assert.Equal(top.Dots[1].Lane, rows.Single(r => r.Commit.Sha == "b1").Lane);
        // One line each into features, which they share.
        Assert.Single(top.Segments.Where(s => s.From == RowAnchor.Middle && s.FromLane != s.ToLane).Select(s => s.ToLane).Distinct());
        Assert.All(unfolded, r => Assert.Empty(r.Dots));
    }

    [Theory]
    [InlineData("Merge branch 'features' into TG-1-x", "features", "TG-1-x")]
    [InlineData("Merge remote-tracking branch 'origin/features' into feature/TG-1-x", "features", "feature/TG-1-x")]
    [InlineData("Merge branch 'features' of https://example.com/a/b into TG-1-x", "features", "TG-1-x")]
    [InlineData("Merge branch 'main'", "main", null)]
    [InlineData("Merge pull request #378 from acme/features", "features", null)]
    [InlineData("Merge pull request #12 from acme/feature/TG-1-x", "feature/TG-1-x", null)]
    [InlineData("Bring it up to date", null, null)]
    public void Reads_the_branches_from_a_merges_message(string message, string? from, string? into)
    {
        Assert.Equal(from, UpdateMerges.SourceBranch(message));
        Assert.Equal(into, UpdateMerges.TargetBranch(message));
    }

    [Fact]
    public async Task Tells_a_clean_merge_from_one_with_changes_of_its_own()
    {
        using var repo = new TestRepo();
        repo.Commit("start", "shared.txt", "one\n");
        foreach (var branch in (string[])["clean", "conflict", "extra"]) repo.Git("branch", branch);

        void On(string branch) => repo.Git("checkout", "-q", branch);
        On("clean");
        repo.Commit("clean work", "clean.txt");
        On("extra");
        repo.Commit("extra work", "extra.txt");
        On("conflict");
        repo.Commit("conflict work", "shared.txt", "branch\n");
        On("main");
        repo.Commit("main work", "shared.txt", "main\n");

        On("clean");
        repo.Git("merge", "-q", "--no-edit", "main");
        var clean = repo.Git("rev-parse", "HEAD");
        On("extra");
        repo.Git("merge", "-q", "--no-commit", "main");
        var extra = repo.Commit("merge with a change slipped in", "slipped.txt");
        On("conflict");
        Assert.Throws<InvalidOperationException>(() => repo.Git("merge", "-q", "main"));
        var conflict = repo.Commit("merge with the conflict fixed", "shared.txt", "both\n");

        var found = await MergeChanges.WithOwnChangesAsync(repo.Root, [clean, extra, conflict]);

        Assert.Equal(new[] { extra, conflict }.Order(), found.Order());
    }

    private static CommitInfo M(string sha, string message, params string[] parents) =>
        new(sha, parents, "a", "a@example.com", DateTimeOffset.UnixEpoch, message);

    /// <summary>
    /// features (f1-f2) was released into main (r), then moved up to r and carried on (f3). Branch a had f2 merged in
    /// before the release: f2 is no longer on features' first-parent line, only on r's other side.
    /// </summary>
    private static readonly IReadOnlyList<CommitInfo> Released =
    [
        C("f3", "r"), M("a+f2", "Merge branch 'features' into feature/a", "a1", "f2"),
        M("r", "Merge pull request #9 from acme/features", "m1", "f2"), C("f2", "f1"), C("a1", "f1"), C("f1", "m1"), C("m1"),
    ];

    [Fact]
    public void A_main_line_released_into_another_keeps_its_earlier_commits()
    {
        var line = UpdateMerges.MainLine(Released, ["f3", "r"], name => name is "main" or "features");

        Assert.Equal(Set("f3", "r", "m1", "f2", "f1"), line);
        Assert.Equal(["a+f2"], Shas(UpdateMerges.Find(Released, line)));
    }

    [Fact]
    public void Only_merges_from_a_main_line_bring_their_other_side_in()
    {
        IReadOnlyList<CommitInfo> commits =
        [
            M("pr", "Merge pull request #5 from acme/feature/b", "m1", "b1"), C("b1", "m1"), C("m1"),
        ];

        Assert.Equal(Set("pr", "m1"), UpdateMerges.MainLine(commits, ["pr"], name => name is "main" or "features"));
    }
}
