using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TotalGit.Core.Git;

namespace TotalGit.App.ViewModels;

// Blame: the open file with who last changed each run of lines, in place of its diff. The right-hand pane shows the
// picked run's commit.
public sealed partial class RepositoryViewModel
{
    private int _blameRequest;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowBlame), nameof(ShowDiffView), nameof(ShowFileHistory), nameof(ShowDetails), nameof(ShowStaging),
        nameof(ShowWorktreeChanges), nameof(ShowRange), nameof(ShowNewBranch))]
    public partial BlameViewModel? Blame { get; set; }

    public bool ShowBlame => Blame is not null;

    /// <summary>The diff itself, and its buttons that only a diff has (whole file, inline or side by side).</summary>
    public bool ShowDiffView => Blame is null;

    /// <summary>The diff's Blame button: the open file's blame, or back to its diff.</summary>
    [RelayCommand]
    private void ToggleBlame()
    {
        if (Blame is not null)
        {
            CloseBlame();
            return;
        }
        if (CurrentBlameTarget() is { } target) OpenBlame(target.Path, target.Revision, target.Worktree);
    }

    /// <summary>The file and version the diff shows; a deleted file is blamed as it was just before.</summary>
    private (string Path, string? Revision, string? Worktree)? CurrentBlameTarget()
    {
        if (FileHistory is { } history)
        {
            var item = history.Comparison?.Newer ?? history.SelectedItem;
            return item is null ? null : (item.Entry.Path, item.Sha, history.Worktree);
        }
        if (Staging is { SelectedFile: { } staged } && SelectedSha == CommitInfo.WorkingTreeSha) return (staged.Path, null, null);
        if (WorktreeChanges is { SelectedFile: { } other } changes) return (other.Path, null, changes.Session.WorkingDirectory);
        if (Details is { SelectedFile: { } file } details)
            return file.Change.Kind == ChangeKind.Deleted ? (file.Change.OldPath ?? file.Path, details.Sha + "^", null) : (file.Path, details.Sha, null);
        return null;
    }

    public void OpenBlame(string path, string? revision, string? worktree = null, int? line = null)
    {
        if (_state is null) return;
        var blame = new BlameViewModel(path, revision, worktree, LoadBlameAsync) { RevealLine = line };
        Blame = blame;
        _ = blame.ReloadAsync();
    }

    /// <summary>From the diff's right-click menu: the blame, with the line clicked picked.</summary>
    [RelayCommand]
    private void BlameAtLine(int? line)
    {
        if (Blame is null && CurrentBlameTarget() is { } target) OpenBlame(target.Path, target.Revision, target.Worktree, line);
    }

    [RelayCommand]
    private void BlameFile(BlameTarget target) => OpenBlame(target.Path, target.Revision, target.Worktree);

    private MenuAction BlameAction(string path, string? revision, string? worktree = null) =>
        new("Blame", BlameFileCommand, new BlameTarget(path, revision, worktree), Icon: MenuIcons.Blame);

    [RelayCommand]
    private void CloseBlame() => Blame = null;

    [RelayCommand]
    private void BlameStepBack() => Blame?.StepBack();

    [RelayCommand]
    private void BlameGoBack() => Blame?.GoBack();

    /// <summary>Leaves the blame and selects the run's commit in the graph.</summary>
    [RelayCommand]
    private void GoToBlameCommit(BlameRun? run)
    {
        if (run is null || run.Commit.IsUncommitted) return;
        CloseDiff();
        SelectShaCommand.Execute(run.Commit.Sha);
    }

    /// <summary>The file's history, with the run's commit picked.</summary>
    [RelayCommand]
    private void ShowBlameRunHistory(BlameRun? run)
    {
        if (run is null || Blame is not { Result: { } result } blame || run.Commit.IsUncommitted) return;
        var path = result.Lines[run.Start].OriginalPath;
        Blame = null;
        OpenFileHistory(path.Length > 0 ? path : blame.Path, run.Commit.Sha, blame.Worktree);
    }

    public IReadOnlyList<MenuAction> ActionsForBlameRun(BlameRun run)
    {
        var lines = Blame?.Result is { } result ? string.Join(Environment.NewLine, result.Lines.Skip(run.Start).Take(run.Count).Select(l => l.Text)) : "";
        var actions = new List<MenuAction>();
        if (!run.Commit.IsUncommitted)
        {
            actions.Add(new MenuAction("Go to commit", GoToBlameCommitCommand, run, Icon: MenuIcons.Open));
            if (run.Commit.HasPrevious) actions.Add(new MenuAction("Blame before this change", BlameStepBackCommand, null, Icon: MenuIcons.History));
            actions.Add(new MenuAction("Show file history", ShowBlameRunHistoryCommand, run, Icon: MenuIcons.History));
            actions.Add(MenuAction.Separator);
            actions.Add(new MenuAction("Copy SHA", CopyCommand, run.Commit.Sha, Icon: MenuIcons.Copy));
        }
        actions.Add(new MenuAction(run.Count == 1 ? "Copy line" : $"Copy these {run.Count} lines", CopyCommand, lines, Icon: MenuIcons.Copy));
        return actions;
    }

    private async Task LoadBlameAsync(BlameViewModel blame)
    {
        var folder = blame.Worktree ?? _state?.WorkingDirectory;
        if (folder is null) return;
        var request = ++_blameRequest;
        blame.IsLoading = true;
        try
        {
            var result = await FileBlame.LoadAsync(folder, blame.Path, blame.Revision, IgnoreWhitespace);
            if (request != _blameRequest || Blame != blame) return;
            blame.SetResult(result);
            await LoadBlameAvatarsAsync(blame, result);
        }
        catch (Exception ex) when (ex is GitCommandException or IOException or InvalidOperationException)
        {
            if (request != _blameRequest || Blame != blame) return;
            var reason = ex is GitCommandException g ? g.Result.StdErr.Trim().Split('\n')[0] : ex.Message;
            blame.SetError(reason.Contains("no such path", StringComparison.OrdinalIgnoreCase)
                ? blame.Revision is null
                    ? "This file isn't committed yet, so there's nothing to blame."
                    : "This version doesn't have the file (it was deleted or not added yet)."
                : $"Couldn't blame this file. {reason}".Trim());
        }
        finally
        {
            if (request == _blameRequest) blame.IsLoading = false;
        }
    }

    private async Task LoadBlameAvatarsAsync(BlameViewModel blame, BlameResult result)
    {
        var avatars = new Dictionary<string, Avalonia.Media.Imaging.Bitmap>(blame.Avatars);
        foreach (var (commit, _) in result.Commits.Where(c => !c.Commit.IsUncommitted).DistinctBy(c => c.Commit.AuthorEmail.ToLowerInvariant()))
        {
            var key = commit.AuthorEmail.ToLowerInvariant();
            if (avatars.ContainsKey(key)) continue;
            if (await Avatars.GetAsync(commit.AuthorEmail, Graph?.GitHubRepo, commit.Sha) is not { } avatar) continue;
            if (Blame != blame) return;
            avatars[key] = avatar;
            blame.Avatars = new Dictionary<string, Avalonia.Media.Imaging.Bitmap>(avatars);
        }
    }
}

/// <summary>A file to blame: at a commit, or (no revision) in this or another worktree's working copy.</summary>
public sealed record BlameTarget(string Path, string? Revision, string? Worktree = null);
