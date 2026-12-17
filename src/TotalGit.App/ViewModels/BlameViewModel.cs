using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using TotalGit.Core.Git;

namespace TotalGit.App.ViewModels;

/// <summary>
/// A file's blame: who last changed each run of lines, at a commit or in the working copy. "Blame before this change"
/// steps back to the file as it was just before a run's commit; Back returns.
/// </summary>
public sealed partial class BlameViewModel : ObservableObject
{
    private readonly Func<BlameViewModel, Task> _load;
    private readonly Stack<BlameStep> _back = new();

    public BlameViewModel(string path, string? revision, string? worktree, Func<BlameViewModel, Task> load)
    {
        Path = path;
        Revision = revision;
        Worktree = worktree;
        _load = load;
    }

    /// <summary>The file as named in <see cref="Revision"/> (stepping back past a rename changes it).</summary>
    public string Path { get; private set; }

    public string FileName => System.IO.Path.GetFileName(Path);
    public string Folder => Path.Contains('/') ? Path[..(Path.LastIndexOf('/') + 1)] : "";

    /// <summary>The commit blamed, or null for the working copy.</summary>
    public string? Revision { get; private set; }

    /// <summary>Another worktree's working copy, or null for this one.</summary>
    public string? Worktree { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary), nameof(IsEmpty))]
    public partial BlameResult? Result { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Selected), nameof(HasSelection))]
    public partial BlameRun? SelectedRun { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(IsEmpty))]
    public partial string? Error { get; set; }

    /// <summary>Avatars by lower-case email; replaced (not changed) as pictures arrive, so the view redraws.</summary>
    [ObservableProperty]
    public partial IReadOnlyDictionary<string, Bitmap> Avatars { get; set; } = new Dictionary<string, Bitmap>();

    /// <summary>A line (1-based) for the view to bring into sight once the blame is shown.</summary>
    public int? RevealLine { get; set; }

    public bool HasError => Error is not null;
    public bool IsEmpty => !IsLoading && Error is null && Result is { Lines.Count: 0 };
    public bool HasSelection => SelectedRun is not null;
    public bool CanGoBack => _back.Count > 0;

    /// <summary>What's shown, above the file: the commit, or the working copy.</summary>
    public string Where => Revision is null ? "Your working copy, uncommitted changes included"
        : Revision.EndsWith('^') ? $"Just before {Revision[..Math.Min(7, Revision.Length - 1)]}, which deleted it"
        : $"The file at {Revision[..Math.Min(7, Revision.Length)]}";

    /// <summary>Above the file once stepped back: which change this is the file just before.</summary>
    [ObservableProperty]
    public partial string? BackText { get; private set; }

    public string Summary
    {
        get
        {
            if (Result is not { } r || r.Lines.Count == 0) return "";
            var people = r.Commits.Select(c => c.Commit.AuthorEmail).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            return $"{r.Lines.Count:N0} lines · {Plural(r.Commits.Count, "commit")} · {Plural(people, "person", "people")}";
        }
    }

    /// <summary>The picked run's commit, for the pane on the right.</summary>
    public BlameCommitInfo? Selected => SelectedRun is { } run && Result is { } r ? new BlameCommitInfo(run, r, Avatars) : null;

    public Task ReloadAsync() => _load(this);

    public void SetResult(BlameResult result)
    {
        Error = null;
        var keep = SelectedRun?.Commit.Sha;
        Result = result;
        // The view scrolls the picked run into sight: after a step back, the run with the line that was picked.
        SelectedRun = (RevealLine is { } line ? result.Runs.FirstOrDefault(r => r.Start < line && r.End >= line) : null)
            ?? result.Runs.FirstOrDefault(r => r.Commit.Sha == keep)
            ?? result.Runs.FirstOrDefault();
        RevealLine = null;
    }

    public void SetError(string message)
    {
        Result = null;
        SelectedRun = null;
        Error = message;
    }

    partial void OnAvatarsChanged(IReadOnlyDictionary<string, Bitmap> value) => OnPropertyChanged(nameof(Selected));

    /// <summary>The file just before the picked run's commit, with that run's first line in sight.</summary>
    public bool StepBack()
    {
        if (SelectedRun is not { Commit: { HasPrevious: true } commit } run || Result is not { } result) return false;
        _back.Push(new BlameStep(Path, Revision, BackText, run.Commit.Sha, result.Lines[run.Start].Number));
        Path = commit.PreviousPath!;
        Revision = commit.PreviousSha;
        BackText = $"The file just before “{commit.Summary}” ({commit.AuthorDate.LocalDateTime:d MMM yyyy}, {commit.ShortSha})";
        RevealLine = result.Lines[run.Start].OriginalNumber;
        SelectedRun = null;
        Changed();
        return true;
    }

    /// <summary>Back to the blame before the last step back.</summary>
    public bool GoBack()
    {
        if (!_back.TryPop(out var step)) return false;
        Path = step.Path;
        Revision = step.Revision;
        BackText = step.BackText;
        RevealLine = step.Line;
        SelectedRun = null;
        Changed();
        return true;
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(Where));
        OnPropertyChanged(nameof(Path));
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(Folder));
        _ = ReloadAsync();
    }

    private static string Plural(int n, string one, string? many = null) => n == 1 ? $"1 {one}" : $"{n:N0} {many ?? one + "s"}";

    private sealed record BlameStep(string Path, string? Revision, string? BackText, string Sha, int Line);
}

/// <summary>The commit of a picked run of lines, as the right-hand pane shows it.</summary>
public sealed class BlameCommitInfo(BlameRun run, BlameResult result, IReadOnlyDictionary<string, Bitmap> avatars)
{
    public BlameRun Run { get; } = run;
    public BlameCommit Commit => Run.Commit;
    public bool IsUncommitted => Commit.IsUncommitted;
    public bool IsCommit => !Commit.IsUncommitted;
    public string Author => IsUncommitted ? "You" : Commit.AuthorName;
    public string Email => IsUncommitted ? "" : Commit.AuthorEmail;
    public string Initials => Core.Avatars.AvatarIdentity.Initials(Author);
    public IBrush InitialsBrush { get; } = new SolidColorBrush(HslColor.FromHsl(Core.Avatars.AvatarIdentity.Hue(run.Commit.AuthorEmail), 0.45, 0.42).ToRgb());
    public Bitmap? Avatar => avatars.GetValueOrDefault(Commit.AuthorEmail.ToLowerInvariant());
    public bool HasAvatar => Avatar is not null;
    public string Subject => IsUncommitted ? "Not committed yet" : Commit.Summary;
    public string ShortSha => Commit.ShortSha;

    public string Date => IsUncommitted ? "Changed in your working copy" : $"{Commit.AuthorDate.LocalDateTime:d MMMM yyyy HH:mm} · {Ago(Commit.AuthorDate)}";

    public string LinesText
    {
        get
        {
            var total = result.Lines.Count(l => l.Commit == Commit);
            var runs = result.Runs.Count(r => r.Commit == Commit);
            var picked = Run.Count == 1 ? $"line {result.Lines[Run.Start].Number}" : $"lines {result.Lines[Run.Start].Number}–{result.Lines[Run.End - 1].Number}";
            return runs == 1 ? $"{Cap(picked)}" : $"{Cap(picked)} · {total:N0} lines in {runs} places in this file";
        }
    }

    public bool CanStepBack => Commit.HasPrevious;

    public string StepBackTip => IsUncommitted ? "These lines aren't committed yet"
        : Commit.HasPrevious ? "Show who changed these lines before this commit"
        : "This commit added the file";

    private static string Cap(string s) => char.ToUpperInvariant(s[0]) + s[1..];

    public static string Ago(DateTimeOffset date)
    {
        var span = DateTimeOffset.Now - date;
        if (span.TotalDays < 1) return "today";
        if (span.TotalDays < 2) return "yesterday";
        if (span.TotalDays < 14) return $"{(int)span.TotalDays} days ago";
        if (span.TotalDays < 60) return $"{(int)(span.TotalDays / 7)} weeks ago";
        if (span.TotalDays < 365) return $"{(int)(span.TotalDays / 30.4)} months ago";
        var years = (int)(span.TotalDays / 365.25);
        return years == 1 ? "a year ago" : $"{years} years ago";
    }
}
