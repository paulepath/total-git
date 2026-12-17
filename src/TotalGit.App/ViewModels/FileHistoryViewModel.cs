using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using TotalGit.Core.Git;

namespace TotalGit.App.ViewModels;

/// <summary>A file's history in the right-hand pane: the commits that changed it, one at a time or two compared.</summary>
public sealed partial class FileHistoryViewModel : ObservableObject
{
    private readonly Func<FileHistoryViewModel, Task> _load;
    private readonly List<FileHistoryItem> _ticked = [];
    private bool _ticking;
    private readonly bool _ready;

    /// <param name="path">The file's path where the history starts.</param>
    /// <param name="startSha">The commit the history was opened from, selected once loaded (null: the newest).</param>
    /// <param name="backText">The back button's words, e.g. "Back to commit abc1234".</param>
    public FileHistoryViewModel(string path, string? startSha, string backText, bool followRenames, bool allBranches, Func<FileHistoryViewModel, Task> load)
    {
        Path = path;
        StartSha = startSha;
        BackText = backText;
        _load = load;
        FollowRenames = followRenames;
        AllBranches = allBranches;
        _ready = true;
    }

    /// <summary>The file's path where the history starts (its name now, if it was renamed after the start commit).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FileName), nameof(Folder))]
    public partial string Path { get; set; }

    public string FileName => System.IO.Path.GetFileName(Path);
    public string? Folder => System.IO.Path.GetDirectoryName(Path)?.Replace('\\', '/') is { Length: > 0 } d ? d + "/" : null;
    public string? StartSha { get; }
    public string BackText { get; }

    /// <summary>The worktree the history is read in: another worktree's when opened from its changes.</summary>
    public string? Worktree { get; init; }

    /// <summary>Where the history starts: HEAD, or the commit it was opened from when that isn't on HEAD.</summary>
    public string Revision { get; set; } = "HEAD";

    /// <summary>Whether the start commit was checked against HEAD (once, on the first load).</summary>
    public bool StartChecked { get; set; }

    public ObservableCollection<FileHistoryItem> Items { get; } = [];

    [ObservableProperty]
    public partial FileHistoryItem? SelectedItem { get; set; }

    [ObservableProperty]
    public partial bool FollowRenames { get; set; }

    [ObservableProperty]
    public partial bool AllBranches { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool IsLoading { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(HasError))]
    public partial string? Error { get; set; }

    [ObservableProperty]
    public partial string? Summary { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsComparing), nameof(Hint))]
    public partial (FileHistoryItem Older, FileHistoryItem Newer)? Comparison { get; private set; }

    public bool IsComparing => Comparison is not null;
    public bool HasError => Error is not null;
    public bool IsEmpty => !IsLoading && Error is null && Items.Count == 0;

    public string Hint => Comparison is { } c
        ? $"Comparing {c.Older.Date} ({c.Older.ShortSha}) with {c.Newer.Date} ({c.Newer.ShortSha}). Untick one to see single changes again."
        : "Tick two to compare those versions. Double-click to go to the commit.";

    /// <summary>Raised when what the diff should show changes: another commit, or two compared.</summary>
    public event Action? DiffChanged;

    partial void OnSelectedItemChanged(FileHistoryItem? value)
    {
        if (value is not null && _ticked.Count > 0) ClearTicks();
        DiffChanged?.Invoke();
    }

    partial void OnFollowRenamesChanged(bool value)
    {
        if (_ready) _ = ReloadAsync();
    }

    partial void OnAllBranchesChanged(bool value)
    {
        if (_ready) _ = ReloadAsync();
    }

    public Task ReloadAsync() => _load(this);

    /// <summary>Puts in a freshly loaded history, keeping the selection (or picking <paramref name="select"/>) where it can.</summary>
    public void SetItems(IReadOnlyList<FileHistoryItem> items, string? select, string? summary)
    {
        var keep = SelectedItem?.Sha ?? select;
        ClearTicks(notify: false);
        Items.Clear();
        foreach (var item in items)
        {
            item.TickChanged = OnTickChanged;
            Items.Add(item);
        }
        Summary = summary;
        Error = null;
        IsLoading = false;
        OnPropertyChanged(nameof(IsEmpty));
        SelectedItem = Items.FirstOrDefault(i => i.Sha == keep) ?? Items.FirstOrDefault();
    }

    public void SetError(string message)
    {
        Items.Clear();
        Error = message;
        IsLoading = false;
        SelectedItem = null;
    }

    // Ticking a third version lets go of the first one ticked, so there are never more than two.
    private void OnTickChanged(FileHistoryItem item)
    {
        if (_ticking) return;
        _ticking = true;
        try
        {
            _ticked.Remove(item);
            if (item.IsTicked)
            {
                _ticked.Add(item);
                if (_ticked.Count > 2)
                {
                    _ticked[0].IsTicked = false;
                    _ticked.RemoveAt(0);
                }
            }
        }
        finally { _ticking = false; }

        if (_ticked.Count == 2)
        {
            var (a, b) = (Items.IndexOf(_ticked[0]), Items.IndexOf(_ticked[1]));
            // The list is newest first, so the higher index is the older version.
            Comparison = a > b ? (_ticked[0], _ticked[1]) : (_ticked[1], _ticked[0]);
            if (SelectedItem is not null)
            {
                _ticking = true;
                try { SelectedItem = null; }
                finally { _ticking = false; }
            }
        }
        else
        {
            Comparison = null;
        }
        DiffChanged?.Invoke();
    }

    private void ClearTicks(bool notify = true)
    {
        if (_ticked.Count == 0 && Comparison is null) return;
        _ticking = true;
        try
        {
            foreach (var t in _ticked) t.IsTicked = false;
            _ticked.Clear();
        }
        finally { _ticking = false; }
        Comparison = null;
        if (notify) DiffChanged?.Invoke();
    }
}

/// <summary>One commit in a file's history.</summary>
public sealed partial class FileHistoryItem(FileHistoryEntry entry) : ObservableObject
{
    public FileHistoryEntry Entry { get; } = entry;
    public string Sha => Entry.Sha;
    public string ShortSha => Entry.ShortSha;
    public string Subject => Entry.Subject;
    public string Author => Entry.AuthorName;
    public string Initials => Core.Avatars.AvatarIdentity.Initials(Entry.AuthorName);

    /// <summary>The person's colour behind their initials, as in the graph.</summary>
    public IBrush InitialsBrush { get; } = new SolidColorBrush(HslColor.FromHsl(Core.Avatars.AvatarIdentity.Hue(entry.AuthorEmail), 0.45, 0.42).ToRgb());
    public string Date => Entry.AuthorDate.LocalDateTime.ToString("d MMM yyyy");
    public string Meta => $"{Entry.AuthorName} · {Date}";
    public string ToolTip => $"{Entry.Subject}\n{Entry.AuthorName} <{Entry.AuthorEmail}>\n{Entry.AuthorDate.LocalDateTime:f}\n{Entry.Sha}";

    public string? Stats => Entry.IsBinary ? "binary" : Entry is { Additions: 0, Deletions: 0 } ? null : $"+{Entry.Additions} -{Entry.Deletions}";
    public string? AddedText => Entry.IsBinary || Entry.Additions == 0 && Entry.Deletions == 0 ? null : $"+{Entry.Additions}";
    public string? DeletedText => Entry.IsBinary || Entry.Additions == 0 && Entry.Deletions == 0 ? null : $"-{Entry.Deletions}";
    public bool IsBinary => Entry.IsBinary;
    public bool HasStats => AddedText is not null;

    public bool IsRename => Entry.IsRename;
    public string? RenameText => Entry.IsRename ? $"Renamed from {Entry.OldPath}" : null;

    /// <summary>The branch it's on when that isn't the one the history starts from.</summary>
    public bool IsOffBranch => Entry.OffBranch is not null;
    public string OffBranchText => Entry.OffBranch is { Length: > 0 } b ? b : "another branch";
    public string OffBranchTip => Entry.OffBranch is { Length: > 0 } b ? $"Only on {b}, not on the current branch" : "Not on the current branch";

    public bool IsMerge => Entry.IsMerge;

    [ObservableProperty]
    public partial Bitmap? Avatar { get; set; }

    [ObservableProperty]
    public partial bool IsTicked { get; set; }

    internal Action<FileHistoryItem>? TickChanged { get; set; }

    partial void OnIsTickedChanged(bool value) => TickChanged?.Invoke(this);
}
