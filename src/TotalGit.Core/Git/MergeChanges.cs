namespace TotalGit.Core.Git;

/// <summary>Finds merges that changed something themselves, beyond what merging the two sides gives.</summary>
public static class MergeChanges
{
    private const char Mark = '\x01';

    /// <summary>
    /// Those of <paramref name="merges"/> whose files differ from git redoing the merge: somebody fixed a conflict, or
    /// added a change to the merge. Reads only; needs git 2.35 or newer (older ones fail with a
    /// <see cref="GitCommandException"/>).
    /// </summary>
    public static async Task<IReadOnlySet<string>> WithOwnChangesAsync(string worktree, IReadOnlyCollection<string> merges, CancellationToken ct = default)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        if (merges.Count == 0) return found;
        var result = await GitCli.RunAsync(worktree,
            ["log", "--no-walk=unsorted", "--stdin", "--remerge-diff", "--name-only", "--no-show-signature", "--no-ext-diff", $"--format={Mark}%H"],
            stdin: string.Join('\n', merges) + "\n", ct: ct,
            // In a partial clone, don't download files just to check: those merges stay in the graph.
            env: new Dictionary<string, string> { ["GIT_NO_LAZY_FETCH"] = "1" });

        // Each merge is a marked line with its SHA, then the files that differ, if any.
        string? merge = null;
        foreach (var line in result.StdOut.Split('\n').Select(l => l.TrimEnd('\r')))
        {
            if (line.StartsWith(Mark)) merge = line[1..];
            else if (line.Length > 0 && merge is not null) found.Add(merge);
        }
        return found;
    }
}
