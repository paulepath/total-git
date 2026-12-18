using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TotalGit.Core.Diagnostics;
using TotalGit.Core.Git;
using TotalGit.Core.Graph;

namespace TotalGit.App.ViewModels;

/// <summary>What the graph does with merges that only bring a branch up to date with a main line.</summary>
public enum UpdateMergeView
{
    Show,
    Fold,
    Hide,
}

/// <summary>One entry of the graph's "update merges" choice.</summary>
public sealed record UpdateMergeOption(UpdateMergeView View, string Label);

/// <summary>The update merges that sit on a commit while they're hidden.</summary>
/// <param name="Open">The user opened them: they show until hidden again.</param>
public sealed record UpdateGroupInfo(int Count, bool Open);

// Update merges (features merged into a branch to bring it up to date, and nothing else): hidden, with a count on the
// commit they sat on, or folded so that one sweep over many branches is one row.
public partial class RepositoryViewModel
{
    public IReadOnlyList<UpdateMergeOption> UpdateMergeOptions { get; } =
    [
        new(UpdateMergeView.Show, "Show update merges"),
        new(UpdateMergeView.Fold, "Fold update merges"),
        new(UpdateMergeView.Hide, "Hide update merges"),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChangesUpdateMerges))]
    public partial UpdateMergeOption? UpdateMergeChoice { get; set; }

    /// <summary>They aren't simply shown, so the choice stands out in the filter bar.</summary>
    public bool ChangesUpdateMerges => UpdateMergeMode != UpdateMergeView.Show;

    /// <summary>How many are hidden, for the filter bar; null when none are.</summary>
    [ObservableProperty]
    public partial string? HiddenUpdatesText { get; private set; }

    private UpdateMergeView UpdateMergeMode => UpdateMergeChoice?.View ?? UpdateMergeView.Show;

    /// <summary>Commits whose hidden updates the user opened, and sweeps (by last merge) they opened, for the session.</summary>
    private readonly HashSet<string> _openUpdates = new(StringComparer.Ordinal);
    private readonly HashSet<string> _openSweeps = new(StringComparer.Ordinal);

    /// <summary>Hidden update merges, mapped to the commit they sit on, from the last projection.</summary>
    private IReadOnlyDictionary<string, string> _hiddenUpdates = new Dictionary<string, string>();
    private IReadOnlyDictionary<string, UpdateGroupInfo> _updateGroups = new Dictionary<string, UpdateGroupInfo>();
    private IReadOnlyList<IReadOnlyList<CommitInfo>> _sweeps = [];

    /// <summary>Whether a merge changed something itself, by its SHA: never changes, so it's asked of git once.</summary>
    private readonly Dictionary<string, bool> _mergeHasOwnChanges = new(StringComparer.Ordinal);
    private bool _checkingMerges;
    private bool _mergeCheckFailed;

    partial void OnUpdateMergeChoiceChanged(UpdateMergeOption? value)
    {
        if (_loadingFilterSettings || value is null) return;
        _openUpdates.Clear();
        _openSweeps.Clear();
        SaveFilterSettings();
        OnFiltersChanged();
        if (SelectedSha is { } sha && Graph is { } graph && graph.Layout.Rows.All(r => r.Commit.Sha != sha))
            SelectedSha = CommitInfo.UpdateSweepOf(sha) ?? _shownAs.GetValueOrDefault(sha, sha);
    }

    /// <summary>
    /// The update merges that may be hidden or folded: those that change nothing themselves, and don't have to stay
    /// where they are (checked out, with uncommitted changes sitting on them, or tagged).
    /// </summary>
    private HashSet<string> MovableUpdates(RepositoryState state, IReadOnlySet<string> mainLine)
    {
        var stay = state.Refs.Where(r => r.Kind == RefKind.Tag).Select(r => r.TargetSha).ToHashSet(StringComparer.Ordinal);
        if (state.HeadSha is { } head) stay.Add(head);
        foreach (var w in OtherWorktrees())
            if (w.HeadSha is { } worktreeHead && _otherWip.ContainsKey(w.Path)) stay.Add(worktreeHead);

        var updates = UpdateMerges.Find(_commits, mainLine).Select(c => c.Sha).ToList();
        var unknown = updates.Where(sha => !_mergeHasOwnChanges.ContainsKey(sha)).ToList();
        if (unknown.Count > 0) _ = CheckMergesAsync(state.WorkingDirectory, unknown);
        // Only those git has confirmed: one that fixed a conflict must never be out of sight, even for a moment.
        return updates.Where(sha => !stay.Contains(sha) && _mergeHasOwnChanges.TryGetValue(sha, out var own) && !own)
            .ToHashSet(StringComparer.Ordinal);
    }

    private HashSet<string> MainLineCommits(RepositoryState state)
    {
        bool IsMainLine(string name) => BranchCategory.IsMainLine(name) || name == state.DefaultBranch;
        return UpdateMerges.MainLine(_commits, state.Refs
            .Where(r => r.Kind is RefKind.LocalBranch or RefKind.RemoteBranch && IsMainLine(r.ShortName))
            .Select(r => r.TargetSha), IsMainLine);
    }

    /// <summary>Asks git which of these merges changed something themselves, then draws the graph again.</summary>
    private async Task CheckMergesAsync(string worktree, IReadOnlyList<string> merges)
    {
        if (_checkingMerges) return;
        _checkingMerges = true;
        IReadOnlySet<string> own;
        try
        {
            own = await Task.Run(() => MergeChanges.WithOwnChangesAsync(worktree, merges));
        }
        catch (Exception ex) when (ex is GitCommandException or IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Not known to be plain updates, so they stay in the graph.
            DiagnosticLog.Write($"Couldn't check {merges.Count} merges for changes of their own: {ex.Message}");
            own = merges.ToHashSet(StringComparer.Ordinal);
            if (!_mergeCheckFailed)
                ShowInfo("Git couldn't check some merges, so they're still shown. It needs Git 2.35 or newer.");
            _mergeCheckFailed = true;
        }
        finally
        {
            _checkingMerges = false;
        }
        foreach (var sha in merges) _mergeHasOwnChanges[sha] = own.Contains(sha);
        // Rebuilding also asks about merges in any history that arrived meanwhile.
        if (_state is not null && Graph is not null && ChangesUpdateMerges) RebuildGraph();
    }

    /// <summary>The loaded history without the update merges, when they're hidden.</summary>
    private IReadOnlyList<CommitInfo> WithoutHiddenUpdates(RepositoryState state)
    {
        _hiddenUpdates = new Dictionary<string, string>();
        _updateGroups = new Dictionary<string, UpdateGroupInfo>();
        HiddenUpdatesText = null;
        if (UpdateMergeMode != UpdateMergeView.Hide) return _commits;

        var mainLine = MainLineCommits(state);
        var hidden = UpdateMerges.Hide(_commits, MovableUpdates(state, mainLine), mainLine, _openUpdates);
        _hiddenUpdates = hidden.ShownAs;
        _updateGroups = hidden.Groups.ToDictionary(g => g.Key, g => new UpdateGroupInfo(g.Value.Count, _openUpdates.Contains(g.Key)), StringComparer.Ordinal);
        if (hidden.ShownAs.Count > 0) HiddenUpdatesText = hidden.ShownAs.Count == 1 ? "1 hidden" : $"{hidden.ShownAs.Count:N0} hidden";
        return hidden.Commits;
    }

    /// <summary>The graph's rows with each sweep of update merges as one row, when they're folded.</summary>
    private ProjectedHistory WithFoldedUpdates(ProjectedHistory projected, RepositoryState state)
    {
        _sweeps = [];
        if (UpdateMergeMode != UpdateMergeView.Fold) return projected;

        var updates = MovableUpdates(state, MainLineCommits(state));
        // A branch with no commits yet, made from one of these merges, has a row that hangs off it.
        updates.ExceptWith(state.Refs.Where(r => r is { Kind: RefKind.LocalBranch, IsNew: true }).Select(r => r.TargetSha));
        var folded = UpdateMerges.Fold(projected.Commits, updates, _openSweeps);
        _sweeps = folded.Sweeps;
        if (folded.ShownAs.Count == 0) return projected;
        _shownAs = Through(_shownAs, folded.ShownAs);
        return projected with { Commits = folded.Rows, ShownAs = Through(projected.ShownAs, folded.ShownAs) };
    }

    /// <summary><paramref name="first"/>, carried on to where <paramref name="then"/> puts what it maps to.</summary>
    private static Dictionary<string, string> Through(IReadOnlyDictionary<string, string> first, IReadOnlyDictionary<string, string> then)
    {
        var result = new Dictionary<string, string>(then, StringComparer.Ordinal);
        foreach (var (sha, row) in first) result[sha] = then.GetValueOrDefault(row, row);
        return result;
    }

    /// <summary>Shows the update merges that sit on a commit, or hides them again.</summary>
    [RelayCommand]
    private void ToggleUpdates(string sha)
    {
        if (!_openUpdates.Remove(sha)) _openUpdates.Add(sha);
        RebuildGraph();
        if (SelectedSha is { } selected && _hiddenUpdates.TryGetValue(selected, out var row)) SelectedSha = _shownAs.GetValueOrDefault(row, row);
    }

    /// <summary>Shows a sweep's merges, or folds them into one row again; <paramref name="last"/> is its last merge.</summary>
    [RelayCommand]
    private void ToggleSweep(string last)
    {
        if (!_openSweeps.Remove(last)) _openSweeps.Add(last);
        RebuildGraph();
        var row = CommitInfo.UpdateSweepSha(last);
        if (SelectedSha == row) SelectedSha = last;
        else if (SelectedSha is { } sha && _shownAs.GetValueOrDefault(sha) == row) SelectedSha = row;
    }

    /// <summary>Whether <paramref name="row"/> is a sweep's row with this merge folded into it.</summary>
    private bool InSweep(string sha, string row) =>
        CommitInfo.UpdateSweepOf(row) is { } last && _sweeps.Any(s => s[^1].Sha == last && s.Any(c => c.Sha == sha));

    /// <summary>Shows a commit that's a hidden update merge, so it can be selected itself rather than the commit below.</summary>
    private void OpenHiddenUpdate(string sha)
    {
        if (_hiddenUpdates.TryGetValue(sha, out var below)) ToggleUpdates(below);
    }

    /// <summary>Context menu for a sweep's row: open it, and the branches whose labels are on it.</summary>
    private IReadOnlyList<MenuAction> SweepRowActions(CommitInfo row, IReadOnlyList<CommitInfo> sweep)
    {
        var open = new MenuAction($"Show these {sweep.Count} update merges", ToggleSweepCommand, sweep[^1].Sha, Icon: MenuIcons.Expand);
        return RefActions(row.Sha) is { Count: > 0 } refs ? [open, MenuAction.Separator, .. refs] : [open];
    }

    /// <summary>Menu entries for update merges: show (or hide) those on a commit, or fold an opened sweep again.</summary>
    private IEnumerable<MenuAction> UpdateMergeActions(CommitInfo commit)
    {
        if (_updateGroups.TryGetValue(commit.Sha, out var group))
        {
            var what = group.Count == 1 ? "the update merge" : $"the {group.Count} update merges";
            yield return group.Open
                ? new MenuAction($"Hide {what} above this", ToggleUpdatesCommand, commit.Sha, Icon: MenuIcons.Collapse)
                : new MenuAction($"Show {what} above this", ToggleUpdatesCommand, commit.Sha, Icon: MenuIcons.Expand);
        }
        if (_sweeps.FirstOrDefault(s => s.Any(c => c.Sha == commit.Sha)) is { } sweep && _openSweeps.Contains(sweep[^1].Sha))
            yield return new MenuAction($"Fold these {sweep.Count} update merges", ToggleSweepCommand, sweep[^1].Sha, Icon: MenuIcons.Collapse);
    }
}
