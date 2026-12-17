namespace TotalGit.Core.Git;

/// <summary>One commit that changed a file, with the file's path in that commit.</summary>
public sealed record FileHistoryEntry(
    string Sha,
    IReadOnlyList<string> ParentShas,
    string AuthorName,
    string AuthorEmail,
    DateTimeOffset AuthorDate,
    string Subject,
    string Path,
    string? OldPath,
    int Additions,
    int Deletions,
    bool IsBinary)
{
    public string ShortSha => Sha[..7];
    public bool IsMerge => ParentShas.Count > 1;

    /// <summary>The commit renamed the file from <see cref="OldPath"/>.</summary>
    public bool IsRename => OldPath is not null && OldPath != Path;

    /// <summary>
    /// Set when the history covers every branch and this commit isn't on the starting revision: the branch it is
    /// on ("" when no branch name was found).
    /// </summary>
    public string? OffBranch { get; init; }
}

/// <summary>The commits that changed one file, newest first, from git log.</summary>
public static class FileHistory
{
    /// <summary>Commits read at most: past this the list says there are more.</summary>
    public const int Limit = 1000;

    // Branch names are asked for in one git call; past this many commits off the branch, the rest go unnamed.
    private const int MaxNamed = 300;

    private const char Record = '\x1e', Field = '\x1f';
    private const string Format = "--format=%x1e%H%x1f%P%x1f%an%x1f%ae%x1f%aI%x1f%s";

    /// <param name="path">The file's path in <paramref name="revision"/> (or in the working tree).</param>
    /// <param name="revision">Where the history starts, usually HEAD.</param>
    /// <param name="allBranches">
    /// Also take in every local and remote branch and tag, marking each commit that isn't on <paramref name="revision"/>
    /// with <see cref="FileHistoryEntry.OffBranch"/>.
    /// </param>
    /// <param name="followRenames">Carry on past a rename, under the file's old name.</param>
    public static async Task<IReadOnlyList<FileHistoryEntry>> LoadAsync(
        string worktree, string path, string revision = "HEAD", bool allBranches = false, bool followRenames = true,
        int limit = Limit, CancellationToken ct = default)
    {
        string[] from = allBranches ? ["--branches", "--remotes", "--tags", revision] : [revision];
        var log = await GitCli.RunAsync(worktree, Args(path, from, followRenames, limit, Format), ct: ct);
        var entries = Parse(log.StdOut, path);
        if (!allBranches || entries.Count == 0) return entries;

        var onRevision = Parse((await GitCli.RunAsync(worktree, Args(path, [revision], followRenames, limit, Format), ct: ct)).StdOut, path)
            .Select(e => e.Sha).ToHashSet(StringComparer.Ordinal);
        var off = entries.Where(e => !onRevision.Contains(e.Sha)).Select(e => e.Sha).ToList();
        if (off.Count == 0) return entries;

        var names = await BranchNamesAsync(worktree, off.Take(MaxNamed).ToList(), ct);
        return entries.Select(e => onRevision.Contains(e.Sha) ? e : e with { OffBranch = names.GetValueOrDefault(e.Sha, "") }).ToList();
    }

    /// <summary>
    /// The name a file has now, when it was renamed after <paramref name="since"/> (history follows renames only
    /// backwards, so a history opened from an old commit has to start from the new name). Each rename is found in the
    /// commit that took the old name away, so a file much changed since is still matched. Null when the file is still
    /// there under <paramref name="path"/>, or was deleted rather than renamed.
    /// </summary>
    public static async Task<string?> RenamedSinceAsync(string worktree, string path, string since, string revision = "HEAD", CancellationToken ct = default)
    {
        var current = path;
        for (var hop = 0; hop < 10; hop++)
        {
            var exists = await GitCli.RunAsync(worktree, ["cat-file", "-e", $"{revision}:{current}"], throwOnError: false, ct: ct);
            if (exists.ExitCode == 0) return current == path ? null : current;

            // The oldest commit after `since` that took this name away.
            var gone = await GitCli.RunAsync(worktree,
                ["log", "--format=%H", "--diff-filter=D", $"{since}..{revision}", "--", ":(literal)" + current], throwOnError: false, ct: ct);
            if (gone.ExitCode != 0 || gone.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim() is not { Length: > 0 } sha)
                return null;
            var diff = await GitCli.RunAsync(worktree, ["diff", "-M", "--name-status", "-z", "--no-ext-diff", sha + "^", sha], throwOnError: false, ct: ct);
            if (diff.ExitCode != 0 || RenameOf(diff.StdOut, current) is not { } renamed) return null;
            current = renamed;
            since = sha;
        }
        return null;
    }

    /// <summary>The new name of <paramref name="path"/> in git diff --name-status -z output, or null.</summary>
    private static string? RenameOf(string nameStatus, string path)
    {
        var tokens = nameStatus.Split('\0');
        for (var i = 0; i < tokens.Length && tokens[i].Length > 0;)
        {
            var status = tokens[i++];
            if (status.StartsWith('R') && i + 1 < tokens.Length)
            {
                var (from, to) = (tokens[i], tokens[i + 1]);
                i += 2;
                if (from == path) return to;
            }
            else
            {
                i += status.StartsWith('C') ? 2 : 1;
            }
        }
        return null;
    }

    private static string[] Args(string path, string[] from, bool follow, int limit, string format) =>
    [
        "log", format, "--numstat", "-z", "-M", "--diff-merges=first-parent", "--no-textconv", $"--max-count={limit}",
        .. follow ? new[] { "--follow" } : [],
        .. from, "--", ":(literal)" + path,
    ];

    /// <summary>The nearest branch (local first, then remote) each commit is on, from git name-rev.</summary>
    private static async Task<Dictionary<string, string>> BranchNamesAsync(string worktree, IReadOnlyList<string> shas, CancellationToken ct)
    {
        var result = await GitCli.RunAsync(worktree,
            ["name-rev", "--name-only", "--refs=refs/heads/*", "--refs=refs/remotes/*", .. shas], throwOnError: false, ct: ct);
        var lines = result.StdOut.Split('\n');
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < shas.Count && i < lines.Length; i++)
            if (BranchOf(lines[i]) is { } name) names[shas[i]] = name;
        return names;
    }

    /// <summary>"feature/x~3" or "remotes/origin/x^2~1" to the branch name; null for "undefined".</summary>
    public static string? BranchOf(string nameRev)
    {
        var name = nameRev.Trim();
        var cut = name.IndexOfAny(['~', '^']);
        if (cut >= 0) name = name[..cut];
        if (name.Length == 0 || name == "undefined") return null;
        return name.StartsWith("remotes/", StringComparison.Ordinal) ? name["remotes/".Length..] : name;
    }

    /// <summary>
    /// Reads git log's records: a header, a NUL, then the file's numstat (with -z a rename is "added\tdeleted\t",
    /// NUL, old path, NUL, new path). A commit without numstat (a merge git shows no diff for) keeps the path of
    /// the commit after it.
    /// </summary>
    public static List<FileHistoryEntry> Parse(string output, string path)
    {
        var entries = new List<FileHistoryEntry>();
        var current = path;
        foreach (var record in output.Split(Record))
        {
            var end = record.IndexOf('\0');
            var header = (end < 0 ? record : record[..end]).Split(Field, 6);
            if (header.Length < 6 || header[0].Length < 7) continue;

            var entryPath = current;
            string? oldPath = null;
            int additions = 0, deletions = 0;
            var binary = false;
            var tokens = end < 0 ? Array.Empty<string>() : record[(end + 1)..].TrimStart('\n', '\r').Split('\0');
            if (tokens.Length > 0 && tokens[0].Split('\t', 3) is [var added, var deleted, var named])
            {
                binary = added == "-";
                _ = int.TryParse(added, out additions);
                _ = int.TryParse(deleted, out deletions);
                if (named.Length > 0) entryPath = named;
                else if (tokens.Length >= 3)
                {
                    oldPath = tokens[1];
                    entryPath = tokens[2];
                }
            }

            entries.Add(new FileHistoryEntry(
                header[0],
                header[1].Split(' ', StringSplitOptions.RemoveEmptyEntries),
                header[2],
                header[3],
                DateTimeOffset.TryParse(header[4], out var date) ? date : default,
                header[5].TrimEnd('\n', '\r'),
                entryPath,
                oldPath,
                additions,
                deletions,
                binary));
            current = oldPath ?? entryPath;
        }
        return entries;
    }
}
