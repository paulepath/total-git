using TotalGit.Core.Git;

namespace TotalGit.Core.Tests;

public class FileBlameTests
{
    [Fact]
    public async Task Gives_each_line_the_commit_that_last_changed_it_in_runs()
    {
        using var repo = new TestRepo();
        var first = repo.Commit("Add the invoice", "invoice.txt", "one\ntwo\nthree\nfour\n");
        var second = repo.Commit("Change the middle", "invoice.txt", "one\nTWO\nTHREE\nfour\n");

        var blame = await FileBlame.LoadAsync(repo.Root, "invoice.txt", "HEAD");

        Assert.Equal(["one", "TWO", "THREE", "four"], blame.Lines.Select(l => l.Text));
        Assert.Equal([1, 2, 3, 4], blame.Lines.Select(l => l.Number));
        Assert.Equal([first, second, second, first], blame.Lines.Select(l => l.Commit.Sha));
        Assert.Equal([(0, 1, first), (1, 2, second), (3, 1, first)], blame.Runs.Select(r => (r.Start, r.Count, r.Commit.Sha)));

        var change = blame.Lines[1].Commit;
        Assert.Equal("Change the middle", change.Summary);
        Assert.Equal("Test User", change.AuthorName);
        Assert.Equal("test@example.com", change.AuthorEmail);
        Assert.Equal(first, change.PreviousSha);
        Assert.Equal("invoice.txt", change.PreviousPath);
        Assert.True(change.HasPrevious);
        Assert.False(blame.Lines[0].Commit.HasPrevious);
        // One commit, one record: the runs can compare them.
        Assert.Same(blame.Lines[1].Commit, blame.Lines[2].Commit);
        // (Both commits are in the same second here, so their order isn't tested.)
        Assert.Equal(new HashSet<(string, int)> { (first, 2), (second, 2) }, blame.Commits.Select(c => (c.Commit.Sha, c.Lines)).ToHashSet());
    }

    [Fact]
    public async Task Blaming_the_previous_version_goes_back_past_a_change()
    {
        using var repo = new TestRepo();
        var first = repo.Commit("Add", "a.txt", "one\ntwo\n");
        repo.Commit("Change two", "a.txt", "one\n2\n");

        var now = await FileBlame.LoadAsync(repo.Root, "a.txt", "HEAD");
        var change = now.Lines[1].Commit;
        var before = await FileBlame.LoadAsync(repo.Root, change.PreviousPath!, change.PreviousSha);

        Assert.Equal(["one", "two"], before.Lines.Select(l => l.Text));
        Assert.All(before.Lines, l => Assert.Equal(first, l.Commit.Sha));
    }

    [Fact]
    public async Task Lines_moved_in_from_a_renamed_file_keep_their_old_path_and_number()
    {
        using var repo = new TestRepo();
        var content = string.Join('\n', Enumerable.Range(1, 20).Select(i => $"line {i}")) + "\n";
        var added = repo.Commit("Add", "src/Old Name.cs", content);
        repo.Git("mv", "src/Old Name.cs", "src/New.cs");
        repo.Git("commit", "-q", "-m", "Rename");
        repo.Commit("Insert a line", "src/New.cs", "new first line\n" + content);

        var blame = await FileBlame.LoadAsync(repo.Root, "src/New.cs", "HEAD");

        Assert.Equal(21, blame.Lines.Count);
        Assert.Equal(added, blame.Lines[1].Commit.Sha);
        Assert.Equal("src/Old Name.cs", blame.Lines[1].OriginalPath);
        Assert.Equal(1, blame.Lines[1].OriginalNumber);
        Assert.Equal(2, blame.Lines[1].Number);
    }

    [Fact]
    public async Task The_working_copy_shows_uncommitted_lines()
    {
        using var repo = new TestRepo();
        var first = repo.Commit("Add", "a.txt", "one\ntwo\n");
        repo.Write("a.txt", "one\nchanged\n");

        var blame = await FileBlame.LoadAsync(repo.Root, "a.txt");

        Assert.Null(blame.Revision);
        Assert.Equal(first, blame.Lines[0].Commit.Sha);
        Assert.True(blame.Lines[1].Commit.IsUncommitted);
        Assert.False(blame.Lines[0].Commit.IsUncommitted);
    }

    [Fact]
    public async Task Ignoring_whitespace_looks_past_a_reindent()
    {
        using var repo = new TestRepo();
        var first = repo.Commit("Add", "a.txt", "if (x)\ncall();\n");
        var indent = repo.Commit("Indent", "a.txt", "if (x)\n    call();\n");

        var plain = await FileBlame.LoadAsync(repo.Root, "a.txt", "HEAD");
        var ignoring = await FileBlame.LoadAsync(repo.Root, "a.txt", "HEAD", ignoreWhitespace: true);

        Assert.Equal(indent, plain.Lines[1].Commit.Sha);
        Assert.Equal(first, ignoring.Lines[1].Commit.Sha);
    }

    [Fact]
    public async Task An_empty_file_has_no_lines_or_runs()
    {
        using var repo = new TestRepo();
        repo.Commit("Add", "empty.txt", "");

        var blame = await FileBlame.LoadAsync(repo.Root, "empty.txt", "HEAD");

        Assert.Empty(blame.Lines);
        Assert.Empty(blame.Runs);
    }

    [Fact]
    public async Task A_path_the_commit_does_not_have_is_an_error()
    {
        using var repo = new TestRepo();
        repo.Commit("Add", "a.txt", "one\n");

        await Assert.ThrowsAsync<GitCommandException>(() => FileBlame.LoadAsync(repo.Root, "missing.txt", "HEAD"));
    }

    [Theory]
    [InlineData("plain/path.cs", "plain/path.cs")]
    [InlineData("\"with \\\"quotes\\\".cs\"", "with \"quotes\".cs")]
    [InlineData("\"tab\\there\"", "tab\there")]
    [InlineData("\"caf\\303\\251.txt\"", "café.txt")]
    public void Unquotes_paths_git_quoted(string quoted, string expected) =>
        Assert.Equal(expected, FileBlame.Unquote(quoted));
}
