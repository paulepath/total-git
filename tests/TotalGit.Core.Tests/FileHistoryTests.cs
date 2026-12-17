using TotalGit.Core.Git;

namespace TotalGit.Core.Tests;

public class FileHistoryTests
{
    [Fact]
    public async Task Lists_the_commits_that_changed_the_file_newest_first()
    {
        using var repo = new TestRepo();
        var first = repo.Commit("Add the invoice", "invoice.txt", "one\n");
        var unrelated = repo.Commit("Unrelated", "other.txt");
        var second = repo.Commit("Two lines", "invoice.txt", "one\ntwo\n");

        var history = await FileHistory.LoadAsync(repo.Root, "invoice.txt");

        Assert.Equal([second, first], history.Select(e => e.Sha));
        Assert.Equal("Two lines", history[0].Subject);
        Assert.Equal("Test User", history[0].AuthorName);
        Assert.Equal("test@example.com", history[0].AuthorEmail);
        Assert.Equal((1, 0), (history[0].Additions, history[0].Deletions));
        Assert.Equal([unrelated], history[0].ParentShas);
        Assert.All(history, e => Assert.Equal("invoice.txt", e.Path));
        Assert.All(history, e => Assert.Null(e.OffBranch));
    }

    [Fact]
    public async Task Follows_a_rename_and_gives_each_commit_the_path_it_had()
    {
        using var repo = new TestRepo();
        var content = string.Join('\n', Enumerable.Range(1, 20).Select(i => $"line {i}")) + "\n";
        var added = repo.Commit("Add builder", "src/Old Name.cs", content);
        repo.Git("mv", "src/Old Name.cs", "src/New.cs");
        repo.Write("src/New.cs", content + "line 21\n");
        repo.Git("add", "-A");
        repo.Git("commit", "-q", "-m", "Rename it");
        var renamed = repo.Git("rev-parse", "HEAD");
        var edited = repo.Commit("Edit it", "src/New.cs", content + "line 21\nline 22\n");

        var history = await FileHistory.LoadAsync(repo.Root, "src/New.cs");

        Assert.Equal([edited, renamed, added], history.Select(e => e.Sha));
        Assert.Equal(["src/New.cs", "src/New.cs", "src/Old Name.cs"], history.Select(e => e.Path));
        Assert.True(history[1].IsRename);
        Assert.Equal("src/Old Name.cs", history[1].OldPath);
        Assert.False(history[0].IsRename);

        var unfollowed = await FileHistory.LoadAsync(repo.Root, "src/New.cs", followRenames: false);
        Assert.Equal([edited, renamed], unfollowed.Select(e => e.Sha));

        // Opened from the first commit, under the old name: it's called src/New.cs now.
        Assert.Equal("src/New.cs", await FileHistory.RenamedSinceAsync(repo.Root, "src/Old Name.cs", added));
        Assert.Null(await FileHistory.RenamedSinceAsync(repo.Root, "src/New.cs", added));
    }

    [Fact]
    public async Task Finds_the_new_name_through_two_renames_and_many_changes()
    {
        using var repo = new TestRepo();
        string Lines(int from) => string.Join('\n', Enumerable.Range(from, 20).Select(i => $"line {i}")) + "\n";
        var start = repo.Commit("Add", "a.txt", Lines(1));
        repo.Git("mv", "a.txt", "b.txt");
        repo.Git("commit", "-q", "-m", "a to b");
        repo.Commit("Rewrite most of it", "b.txt", Lines(15));
        Directory.CreateDirectory(Path.Combine(repo.Root, "dir"));
        repo.Git("mv", "b.txt", "dir/c.txt");
        repo.Git("commit", "-q", "-m", "b to c");
        repo.Commit("Rewrite it again", "dir/c.txt", Lines(30));

        Assert.Equal("dir/c.txt", await FileHistory.RenamedSinceAsync(repo.Root, "a.txt", start));
    }

    [Fact]
    public async Task A_deleted_file_has_no_new_name()
    {
        using var repo = new TestRepo();
        var added = repo.Commit("Add", "gone.txt", "bye\n");
        repo.Git("rm", "-q", "gone.txt");
        repo.Git("commit", "-q", "-m", "Delete");

        Assert.Null(await FileHistory.RenamedSinceAsync(repo.Root, "gone.txt", added));
        Assert.Equal(2, (await FileHistory.LoadAsync(repo.Root, "gone.txt")).Count);
    }

    [Fact]
    public async Task Marks_commits_on_other_branches_with_the_branch_they_are_on()
    {
        using var repo = new TestRepo();
        var start = repo.Commit("Start", "invoice.txt", "one\n");
        repo.Git("checkout", "-q", "-b", "TG-418-vat");
        var onBranch = repo.Commit("Round VAT", "invoice.txt", "one\nvat\n");
        repo.Commit("Branch work elsewhere", "notes.txt");
        repo.Git("checkout", "-q", "main");
        var onMain = repo.Commit("Main change", "invoice.txt", "zero\none\n");

        var current = await FileHistory.LoadAsync(repo.Root, "invoice.txt");
        Assert.Equal([onMain, start], current.Select(e => e.Sha));

        var all = await FileHistory.LoadAsync(repo.Root, "invoice.txt", allBranches: true);
        Assert.Equal(new[] { onMain, onBranch, start }.Order(), all.Select(e => e.Sha).Order());
        Assert.Equal("TG-418-vat", all.Single(e => e.Sha == onBranch).OffBranch);
        Assert.Null(all.Single(e => e.Sha == onMain).OffBranch);
        Assert.Null(all.Single(e => e.Sha == start).OffBranch);
    }

    [Fact]
    public async Task Reports_a_binary_file_without_line_counts()
    {
        using var repo = new TestRepo();
        File.WriteAllBytes(Path.Combine(repo.Root, "logo.png"), [0x89, 0x50, 0x4E, 0x47, 0, 0, 1, 2]);
        repo.Git("add", "-A");
        repo.Git("commit", "-q", "-m", "Logo");

        var history = await FileHistory.LoadAsync(repo.Root, "logo.png");

        Assert.True(Assert.Single(history).IsBinary);
    }

    [Theory]
    [InlineData("TG-418-vat~2", "TG-418-vat")]
    [InlineData("feature/x^2~1", "feature/x")]
    [InlineData("remotes/origin/fix-it~4", "origin/fix-it")]
    [InlineData("main", "main")]
    [InlineData("undefined", null)]
    public void Reads_the_branch_from_name_rev(string nameRev, string? branch) =>
        Assert.Equal(branch, FileHistory.BranchOf(nameRev));
}
