using System.Text.RegularExpressions;
using TotalGit.Core.Git;

namespace TotalGit.Core.Graph;

/// <summary>The history without its update merges.</summary>
/// <param name="ShownAs">Each hidden merge, mapped to the commit it sat on: the last one before the updates.</param>
/// <param name="Groups">Every run of updates by the commit it sits on (opened ones too), each newest first.</param>
public sealed record HiddenUpdates(
    IReadOnlyList<CommitInfo> Commits,
    IReadOnlyDictionary<string, string> ShownAs,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Groups);

/// <summary>The graph's rows with each sweep of update merges as one row.</summary>
/// <param name="ShownAs">Each folded merge, mapped to its sweep's row.</param>
/// <param name="Sweeps">Every sweep found (opened ones too), each newest first. Its last commit names it.</param>
public sealed record FoldedUpdates(
    IReadOnlyList<CommitInfo> Rows,
    IReadOnlyDictionary<string, string> ShownAs,
    IReadOnlyList<IReadOnlyList<CommitInfo>> Sweeps);

/// <summary>
/// Update merges: merges on a branch that only bring in a main line (features merged into a feature branch). People
/// who update many branches again and again fill the graph with them, so they can be hidden, or folded so that one
/// main line merged into several branches is one row.
/// </summary>
public static partial class UpdateMerges
{
    /// <summary>The fewest merges worth folding.</summary>
    public const int MinSweep = 2;

    /// <summary>
    /// The merges that bring a main line into another branch. Whether one also changes something of its own (a
    /// conflict somebody fixed) isn't in the history: ask <see cref="MergeChanges"/>.
    /// </summary>
    /// <param name="mainLine">The main-line branches' first-parent lines.</param>
    public static IReadOnlyList<CommitInfo> Find(IReadOnlyList<CommitInfo> commits, IReadOnlySet<string> mainLine) =>
        commits.Where(c => !c.IsPlaceholder && c.ParentShas.Count == 2 && !mainLine.Contains(c.Sha) && mainLine.Contains(c.ParentShas[1])).ToList();

    /// <summary>
    /// Hides update merges: the commits above one follow on from the commit it sat on. A merge with no commit of its
    /// branch below it (none loaded, or the branch starts with it) stays, so a branch is never shown on a main line's commit.
    /// </summary>
    /// <param name="commits">The history, children before parents.</param>
    /// <param name="hide">The update merges to hide.</param>
    /// <param name="open">Commits whose updates the user opened: those merges show.</param>
    public static HiddenUpdates Hide(IReadOnlyList<CommitInfo> commits, IReadOnlySet<string> hide, IReadOnlySet<string> mainLine, IReadOnlySet<string> open)
    {
        var loaded = commits.Select(c => c.Sha).ToHashSet(StringComparer.Ordinal);
        // Parents come after children, so going backwards a merge's first parent has been placed already.
        var sitsOn = new Dictionary<string, string>(StringComparer.Ordinal);
        var groups = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        for (var i = commits.Count - 1; i >= 0; i--)
        {
            var c = commits[i];
            if (!hide.Contains(c.Sha)) continue;
            var below = sitsOn.GetValueOrDefault(c.ParentShas[0], c.ParentShas[0]);
            if (!loaded.Contains(below) || mainLine.Contains(below)) continue;
            sitsOn[c.Sha] = below;
            if (!groups.TryGetValue(below, out var group)) groups[below] = group = [];
            group.Insert(0, c.Sha);
        }

        var hidden = sitsOn.Where(kv => !open.Contains(kv.Value)).ToDictionary(StringComparer.Ordinal);
        var shown = hidden.Count == 0
            ? commits
            : commits.Where(c => !hidden.ContainsKey(c.Sha)).Select(c => c.ParentShas.Any(hidden.ContainsKey)
                ? c with { ParentShas = c.ParentShas.Select(p => hidden.GetValueOrDefault(p, p)).Distinct(StringComparer.Ordinal).ToArray() }
                : c).ToList();
        return new HiddenUpdates(shown, hidden, groups.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value, StringComparer.Ordinal));
    }

    /// <summary>Folds each run of rows that merge the same main-line commit into different branches into one row.</summary>
    /// <param name="rows">The graph's rows, in order.</param>
    /// <param name="updates">The update merges that may fold.</param>
    /// <param name="open">Sweeps the user opened, by the SHA of their last commit.</param>
    public static FoldedUpdates Fold(IReadOnlyList<CommitInfo> rows, IReadOnlySet<string> updates, IReadOnlySet<string> open)
    {
        var result = new List<CommitInfo>(rows.Count);
        var shownAs = new Dictionary<string, string>(StringComparer.Ordinal);
        var sweeps = new List<IReadOnlyList<CommitInfo>>();
        for (var i = 0; i < rows.Count;)
        {
            var sweep = new List<CommitInfo>();
            while (i + sweep.Count < rows.Count && Joins(sweep, rows[i + sweep.Count])) sweep.Add(rows[i + sweep.Count]);
            if (sweep.Count < MinSweep)
            {
                result.Add(rows[i++]);
                continue;
            }
            i += sweep.Count;
            sweeps.Add(sweep);
            if (open.Contains(sweep[^1].Sha))
            {
                result.AddRange(sweep);
                continue;
            }
            var row = CommitInfo.UpdateSweepSha(sweep[^1].Sha);
            foreach (var c in sweep) shownAs[c.Sha] = row;
            result.Add(sweep[0] with { Sha = row, ParentShas = [], AuthorDate = sweep.Max(c => c.AuthorDate), Sweep = sweep });
        }
        return new FoldedUpdates(result, shownAs, sweeps);

        bool Joins(List<CommitInfo> sweep, CommitInfo c) =>
            updates.Contains(c.Sha) && c.ParentShas.Count == 2
            && (sweep.Count == 0 || (c.ParentShas[1] == sweep[0].ParentShas[1] && !sweep.Any(s => s.ParentShas.Contains(c.Sha))));
    }

    /// <summary>
    /// The main lines' commits: each tip's first-parent line, and the first-parent line of whatever one of them merged
    /// in from a main line. A release merges features into main and features is then moved up to that merge, so from
    /// there on features' first-parent line is main's, and its own earlier commits are on the merge's other side.
    /// </summary>
    /// <param name="commits">The loaded history.</param>
    /// <param name="tips">The main-line branches' commits.</param>
    /// <param name="isMainLine">Whether a branch name (from a merge's message) is a main line.</param>
    public static HashSet<string> MainLine(IReadOnlyList<CommitInfo> commits, IEnumerable<string> tips, Func<string, bool> isMainLine)
    {
        var bySha = new Dictionary<string, CommitInfo>(commits.Count, StringComparer.Ordinal);
        foreach (var c in commits) bySha.TryAdd(c.Sha, c);
        var line = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>(tips);
        while (pending.TryDequeue(out var tip))
        {
            // Stop where a line was already walked: the rest is shared.
            for (var at = tip; bySha.TryGetValue(at, out var commit) && line.Add(at);)
            {
                if (commit.ParentShas.Count == 0) break;
                if (commit.ParentShas.Count == 2 && SourceBranch(commit.MessageShort) is { } from && isMainLine(from))
                    pending.Enqueue(commit.ParentShas[1]);
                at = commit.ParentShas[0];
            }
        }
        return line;
    }

    /// <summary>
    /// The branch a merge's message says it merged ("features", without the remote's or the pull request's owner),
    /// if it says.
    /// </summary>
    public static string? SourceBranch(string message)
    {
        if (PullRequestMessage().Match(message) is { Success: true } pr) return pr.Groups["from"].Value;
        if (MergeMessage().Match(message) is not { Success: true } m) return null;
        var name = m.Groups["from"].Value;
        return name.StartsWith("origin/", StringComparison.Ordinal) ? name["origin/".Length..] : name;
    }

    /// <summary>The branch a merge's message says it merged into, if it says.</summary>
    public static string? TargetBranch(string message) =>
        MergeMessage().Match(message) is { Success: true } m && m.Groups["into"].Success ? m.Groups["into"].Value.Trim() : null;

    [GeneratedRegex(@"^Merge (?:remote-tracking )?branch '(?<from>[^']+)'(?: of \S+)?(?: into (?<into>\S+))?")]
    private static partial Regex MergeMessage();

    /// <summary>GitHub's message for a merged pull request: "Merge pull request #12 from owner/branch".</summary>
    [GeneratedRegex(@"^Merge pull request #\d+ from [^/\s]+/(?<from>\S+)")]
    private static partial Regex PullRequestMessage();
}
