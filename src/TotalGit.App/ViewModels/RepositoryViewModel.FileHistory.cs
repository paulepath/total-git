using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TotalGit.Core.Git;

namespace TotalGit.App.ViewModels;

// A file's history: the right-hand pane lists the commits that changed the file, and the diff shows the one picked
// (or the difference between two ticked versions).
public sealed partial class RepositoryViewModel
{
    private int _fileHistoryRequest;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFileHistory), nameof(ShowDetails), nameof(ShowStaging), nameof(ShowWorktreeChanges),
        nameof(ShowRange), nameof(ShowNewBranch))]
    public partial FileHistoryViewModel? FileHistory { get; set; }

    public bool ShowFileHistory => FileHistory is not null && Blame is null;

    /// <summary>Opens the history of a file: from a commit (<paramref name="sha"/>), your changes, or another worktree's.</summary>
    public void OpenFileHistory(string path, string? sha, string? worktree = null)
    {
        if (_state is null) return;
        var back = sha is not null ? $"Back to commit {sha[..7]}" : worktree is not null ? "Back to the worktree's changes" : "Back to your changes";
        var history = new FileHistoryViewModel(path, sha, back, Settings.FileHistoryFollowRenames, Settings.FileHistoryAllBranches, LoadFileHistoryAsync)
        {
            Worktree = worktree,
        };
        history.DiffChanged += () =>
        {
            if (FileHistory == history) _ = ReloadDiffAsync();
        };
        FileHistory = history;
        _ = history.ReloadAsync();
    }

    [RelayCommand]
    private void ShowFileHistoryForFile(FileHistoryTarget target) => OpenFileHistory(target.Path, target.Sha, target.Worktree);

    /// <summary>The diff's History button: the open file's history, or back to where it was opened from.</summary>
    [RelayCommand]
    private void ToggleFileHistory()
    {
        if (FileHistory is not null)
        {
            CloseFileHistory();
            return;
        }
        if (Staging is { SelectedFile: { } staged } && SelectedSha == CommitInfo.WorkingTreeSha) OpenFileHistory(staged.Path, null);
        else if (WorktreeChanges is { SelectedFile: { } other } changes) OpenFileHistory(other.Path, null, changes.Session.WorkingDirectory);
        else if (Details is { SelectedFile: { } file } details) OpenFileHistory(file.Path, details.Sha);
    }

    /// <summary>Back to the commit (or changes) the history was opened from, with its file open again.</summary>
    [RelayCommand]
    private void CloseFileHistory()
    {
        if (FileHistory is null) return;
        FileHistory = null;
        _ = ReloadDiffAsync();
    }

    /// <summary>Leaves the history and selects the commit in the graph.</summary>
    [RelayCommand]
    private void GoToHistoryCommit(FileHistoryItem? item)
    {
        if (item is null) return;
        FileHistory = null;
        CloseDiff();
        SelectShaCommand.Execute(item.Sha);
    }

    public IReadOnlyList<MenuAction> ActionsForHistoryItem(FileHistoryItem item) =>
    [
        new MenuAction("Go to commit", GoToHistoryCommitCommand, item, Icon: MenuIcons.Open),
        new MenuAction("Copy SHA", CopyCommand, item.Sha, Icon: MenuIcons.Copy),
        new MenuAction("Copy path", CopyCommand, item.Entry.Path, Icon: MenuIcons.Copy),
    ];

    private MenuAction FileHistoryAction(string path, string? sha, string? worktree = null) =>
        new("Show file history", ShowFileHistoryForFileCommand, new FileHistoryTarget(path, sha, worktree), Icon: MenuIcons.History);

    private async Task LoadFileHistoryAsync(FileHistoryViewModel history)
    {
        var folder = history.Worktree ?? _state?.WorkingDirectory;
        if (folder is null) return;
        var request = ++_fileHistoryRequest;
        if (Settings.FileHistoryFollowRenames != history.FollowRenames || Settings.FileHistoryAllBranches != history.AllBranches)
        {
            Settings.FileHistoryFollowRenames = history.FollowRenames;
            Settings.FileHistoryAllBranches = history.AllBranches;
            Settings.Save();
        }

        history.IsLoading = true;
        try
        {
            // Opened from a commit that isn't on the current branch: start from that commit instead.
            if (history.StartSha is { } start && !history.StartChecked)
            {
                history.StartChecked = true;
                var onHead = await GitCli.RunAsync(folder, ["merge-base", "--is-ancestor", start, "HEAD"], throwOnError: false);
                if (onHead.ExitCode != 0) history.Revision = start;
                // A file renamed since that commit: its history follows renames only backwards, so start from its name now.
                else if (await Core.Git.FileHistory.RenamedSinceAsync(folder, history.Path, start) is { } renamed) history.Path = renamed;
            }
            var entries = await Core.Git.FileHistory.LoadAsync(folder, history.Path, history.Revision, history.AllBranches, history.FollowRenames);
            if (request != _fileHistoryRequest || FileHistory != history) return;

            var items = entries.Select(e => new FileHistoryItem(e)).ToList();
            history.SetItems(items, history.StartSha, HistorySummary(history, entries));
            await LoadHistoryAvatarsAsync(items);
        }
        catch (Exception ex) when (ex is GitCommandException or IOException or InvalidOperationException)
        {
            if (request != _fileHistoryRequest || FileHistory != history) return;
            var reason = ex is GitCommandException g ? g.Result.StdErr.Trim().Split('\n')[0] : ex.Message;
            history.SetError($"Couldn't read this file's history. {reason}".Trim());
        }
    }

    private static string HistorySummary(FileHistoryViewModel history, IReadOnlyList<FileHistoryEntry> entries)
    {
        if (entries.Count == 0) return "";
        var text = entries.Count == 1 ? "1 change" : $"{entries.Count:N0} changes";
        text += entries.Count >= Core.Git.FileHistory.Limit
            ? $" (the newest {Core.Git.FileHistory.Limit:N0})"
            : $" since {entries[^1].AuthorDate.LocalDateTime:d MMM yyyy}";
        if (history.Revision != "HEAD") text += $", up to {history.Revision[..7]}";
        return text;
    }

    private async Task LoadHistoryAvatarsAsync(IReadOnlyList<FileHistoryItem> items)
    {
        foreach (var person in items.GroupBy(i => i.Entry.AuthorEmail, StringComparer.OrdinalIgnoreCase))
        {
            var avatar = await Avatars.GetAsync(person.Key, Graph?.GitHubRepo, person.First().Sha);
            if (avatar is null) continue;
            foreach (var item in person) item.Avatar = avatar;
        }
    }
}

/// <summary>A file whose history to show: from a commit, your changes (no SHA), or another worktree's.</summary>
public sealed record FileHistoryTarget(string Path, string? Sha, string? Worktree = null);
