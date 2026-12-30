using TotalGit.Core.Git;

namespace TotalGit.Core.Hosting;

/// <summary>
/// Which of a file's changes came after it was approved or rejected, so a diff of the whole review can show the new
/// ones in the usual green and red and the ones already there when it was marked in another colour.
/// </summary>
/// <param name="NewLines">Lines (current version's numbers) added or rewritten since the mark.</param>
/// <param name="RemovedBefore">
/// Lines (current version's numbers) just above which a line was deleted since the mark that the whole review's diff
/// can't show: one added before the mark, so it's in neither the base nor the current version.
/// </param>
public sealed record ReviewDelta(IReadOnlySet<int> NewLines, IReadOnlySet<int> RemovedBefore)
{
    public static ReviewDelta None { get; } = new(new HashSet<int>(), new HashSet<int>());

    private static readonly IReadOnlySet<int> NoLines = new HashSet<int>();

    /// <summary>Base-version lines already removed when the file was marked (old-side numbers of the review's diff).</summary>
    public IReadOnlySet<int> OlderRemovals { get; init; } = NoLines;

    /// <summary>Lines added and removed since the mark.</summary>
    public int AddedSince { get; init; }
    public int RemovedSince { get; init; }

    public bool HasChangesSince => AddedSince > 0 || RemovedSince > 0;

    /// <summary>
    /// How many changes since the mark: lines added, and places lines were removed that aren't beside one (the
    /// count before the whole review's diff was known; see <see cref="AddedSince"/> and <see cref="RemovedSince"/>).
    /// </summary>
    public int Count => NewLines.Count + RemovedBefore.Count(l => !NewLines.Contains(l));

    /// <summary>
    /// Whether a line of the whole review's diff was already changed when the file was marked: an added line not
    /// added or rewritten since, or a removed line that was already gone.
    /// </summary>
    public bool IsOlder(DiffLine line) => line.Kind switch
    {
        DiffLineKind.Added => line.NewLine is { } n && !NewLines.Contains(n),
        DiffLineKind.Removed => line.OldLine is { } o && OlderRemovals.Contains(o),
        _ => false,
    };

    /// <summary>The current version's lines a diff shows (context and added lines).</summary>
    public static IReadOnlySet<int> ShownNewLines(IEnumerable<DiffLine> lines) =>
        lines.Where(l => l.Kind != DiffLineKind.Removed && l.NewLine is not null).Select(l => l.NewLine!.Value).ToHashSet();

    /// <summary>
    /// Where a diff line shown as new line <paramref name="n"/> marks lines removed since the mark: above it, and
    /// below it when the line after isn't shown (the end of a block of changes, or of the file).
    /// </summary>
    public (bool Above, bool Below) RemovedSinceAround(int n, IReadOnlySet<int> shown) =>
        (RemovedBefore.Contains(n), RemovedBefore.Contains(n + 1) && !shown.Contains(n + 1));

    /// <summary>Whether some lines removed since the mark have no shown line beside them to be marked on.</summary>
    public bool HasUnplacedRemovals(IReadOnlySet<int> shown) => RemovedBefore.Any(r => !shown.Contains(r) && !shown.Contains(r - 1));

    /// <summary>
    /// From the file's diff between the marked commit and the current head (<paramref name="sinceReview"/>) and,
    /// for the colours of the whole review's diff, between the review's base and the marked commit
    /// (<paramref name="beforeReview"/>). Without the second, every line removed since is placed as a mark.
    /// </summary>
    public static ReviewDelta From(FileDiff sinceReview, FileDiff? beforeReview = null)
    {
        // Lines of the marked version that were added before the mark, and base lines already removed by then.
        var addedBefore = new HashSet<int>();
        var olderRemovals = new HashSet<int>();
        foreach (var line in beforeReview?.Lines ?? [])
        {
            if (line is { Kind: DiffLineKind.Added, NewLine: { } n }) addedBefore.Add(n);
            else if (line is { Kind: DiffLineKind.Removed, OldLine: { } o }) olderRemovals.Add(o);
        }

        var added = new HashSet<int>();
        var removed = new HashSet<int>();
        var removedCount = 0;
        // The next line of the new version, so a removal can be placed above it.
        var nextNew = 1;
        foreach (var line in sinceReview.Lines)
        {
            switch (line.Kind)
            {
                case DiffLineKind.Hunk:
                    nextNew = HunkNewStart(line.Text) ?? nextNew;
                    break;
                case DiffLineKind.Added when line.NewLine is { } n:
                    added.Add(n);
                    nextNew = n + 1;
                    break;
                case DiffLineKind.Context when line.NewLine is { } n:
                    nextNew = n + 1;
                    break;
                case DiffLineKind.Removed:
                    removedCount++;
                    // A base line removed since shows in the review's diff as removed; only one added before the mark needs placing.
                    if (beforeReview is null || line.OldLine is not { } m || addedBefore.Contains(m)) removed.Add(nextNew);
                    break;
            }
        }
        return new ReviewDelta(added, removed) { OlderRemovals = olderRemovals, AddedSince = added.Count, RemovedSince = removedCount };
    }

    /// <summary>The new-side start of a hunk header, <c>@@ -a,b +c,d @@</c>.</summary>
    private static int? HunkNewStart(string header)
    {
        var plus = header.IndexOf('+');
        if (plus < 0) return null;
        var end = plus + 1;
        while (end < header.Length && char.IsAsciiDigit(header[end])) end++;
        return int.TryParse(header.AsSpan(plus + 1, end - plus - 1), out var start) ? Math.Max(1, start) : null;
    }
}
