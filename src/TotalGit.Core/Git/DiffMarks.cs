using TotalGit.Core.Hosting;

namespace TotalGit.Core.Git;

public enum DiffMarkKind
{
    Removed,
    Added,
    /// <summary>Where a line was removed since the file was marked that the diff itself can't show.</summary>
    RemovedSince,
    /// <summary>Removed lines that were already removed when the file was marked.</summary>
    OlderRemoved,
    /// <summary>Added lines that were already there when the file was marked.</summary>
    OlderAdded,
}

/// <summary>A run of rows of a diff view that the scroll bar marks.</summary>
public sealed record DiffMark(int FirstRow, int RowCount, DiffMarkKind Kind);

/// <summary>Where the changes are in a diff view, by row, for the marks down its scroll bar.</summary>
public static class DiffMarks
{
    /// <summary>
    /// Runs of removed and of added rows (the ones already there when the file was marked apart from the newer ones),
    /// and of rows where lines went since. <paramref name="split"/> is the side-by-side view's rows (from
    /// <see cref="SplitRowIndex.Build"/>); null for the unified view, where a row is a diff line. In the side-by-side
    /// view a replaced line is one row that's both removed and added.
    /// </summary>
    public static IReadOnlyList<DiffMark> Build(IReadOnlyList<DiffLine> lines, IReadOnlyList<SplitRowLines>? split, ReviewDelta? sinceReview)
    {
        var rowCount = split?.Count ?? lines.Count;
        var marks = new List<DiffMark>();
        var open = new Dictionary<DiffMarkKind, int>();

        var shown = sinceReview is null ? null : ReviewDelta.ShownNewLines(lines);
        bool Is(int line, DiffLineKind kind) => line >= 0 && lines[line].Kind == kind;
        bool Older(int line) => sinceReview is not null && line >= 0 && sinceReview.IsOlder(lines[line]);

        bool RemovedSince(int line)
        {
            if (sinceReview is null || line < 0 || lines[line] is not { NewLine: { } n } l || l.Kind == DiffLineKind.Removed) return false;
            var (above, below) = sinceReview.RemovedSinceAround(n, shown!);
            return above || below;
        }

        void Track(DiffMarkKind kind, bool on, int row)
        {
            if (on && !open.ContainsKey(kind)) open[kind] = row;
            else if (!on && open.Remove(kind, out var first)) marks.Add(new DiffMark(first, row - first, kind));
        }

        for (var row = 0; row <= rowCount; row++)
        {
            var (left, right) = row == rowCount ? (-1, -1) : split is null ? (row, row) : (split[row].Left, split[row].Right);
            var removed = Is(left, DiffLineKind.Removed);
            var added = Is(right, DiffLineKind.Added);
            Track(DiffMarkKind.Removed, removed && !Older(left), row);
            Track(DiffMarkKind.Added, added && !Older(right), row);
            Track(DiffMarkKind.RemovedSince, RemovedSince(right), row);
            Track(DiffMarkKind.OlderRemoved, removed && Older(left), row);
            Track(DiffMarkKind.OlderAdded, added && Older(right), row);
        }
        return marks.OrderBy(m => m.FirstRow).ThenBy(m => m.Kind).ToList();
    }
}
