using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using TotalGit.App.Services;
using TotalGit.Core.Git;
using TotalGit.Core.Hosting;
using TotalGit.Core.Worktrees;

namespace TotalGit.App.ViewModels;

public enum SidebarNodeKind
{
    Section,
    Folder,
    LocalBranch,
    RemoteBranch,
    Tag,
    Worktree,
    Stash,
    PullRequest,
    WorkflowRun,
    /// <summary>A note in place of rows, e.g. "Loading…" or why pull requests can't be shown.</summary>
    Message,
}

public partial class SidebarNode : ObservableObject
{
    public SidebarNode(SidebarNodeKind kind, string label)
    {
        Kind = kind;
        Label = label;
    }

    public SidebarNodeKind Kind { get; }
    public string Label { get; }
    public ObservableCollection<SidebarNode> Children { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCurrentDot))]
    public partial bool IsExpanded { get; set; }

    /// <summary>A folder or section with the current branch somewhere below it.</summary>
    public bool ContainsCurrent { get; set; }

    /// <summary>Shows where the current branch is while its folder is collapsed.</summary>
    public bool ShowCurrentDot => ContainsCurrent && !IsExpanded;

    public BranchTarget? Target { get; init; }
    public WorktreeInfo? Worktree { get; init; }
    public StashInfo? Stash { get; init; }

    /// <summary>Set for a folder under .worktrees that git no longer tracks.</summary>
    public string? LeftoverPath { get; init; }

    /// <summary>For a folder under LOCAL: the name prefix of branches inside it ("feature/", "feature/team/").</summary>
    public string? BranchPrefix { get; init; }

    /// <summary>Remembers whether a folder (or a branch other branches are grouped under) was collapsed.</summary>
    public string? FolderKey { get; set; }
    public bool IsCurrent { get; init; }
    public int Count { get; init; }
    public string? Ahead { get; init; }
    public string? Behind { get; init; }
    public string? ToolTip { get; init; }
    public string? Subtitle { get; init; }
    public bool HasSubtitle => Subtitle is not null;
    public bool HasWorktree { get; init; }
    public bool IsDimmed { get; init; }

    /// <summary>A worktree's count of uncommitted changes ("3"); null when it has none.</summary>
    public string? ChangesText { get; init; }
    public bool HasChanges => ChangesText is not null;
    public string ChangesTip => $"{ChangesText} uncommitted {(ChangesText == "1" ? "change" : "changes")}. Click to see {(ChangesText == "1" ? "it" : "them")}.";

    /// <summary>feature/bug/hot-fix icon, shown instead of the plain branch/folder/worktree glyph.</summary>
    public Bitmap? KindIcon { get; init; }
    public bool HasKindIcon => KindIcon is not null;
    public bool ShowBranchGlyph => IsBranch && KindIcon is null;
    public bool ShowFolderGlyph => IsFolder && KindIcon is null && !IsPrGroup;
    public bool ShowWorktreeGlyph => IsWorktree && KindIcon is null;

    public bool IsSection => Kind == SidebarNodeKind.Section;
    public bool IsFolder => Kind == SidebarNodeKind.Folder;
    public bool IsBranch => Kind is SidebarNodeKind.LocalBranch or SidebarNodeKind.RemoteBranch;
    public bool IsTag => Kind == SidebarNodeKind.Tag;
    public bool IsWorktree => Kind == SidebarNodeKind.Worktree;
    public bool IsStash => Kind == SidebarNodeKind.Stash;
    public bool IsWorktreesSection { get; init; }
    public bool IsPullRequestsSection { get; init; }
    public bool IsPullRequest => Kind == SidebarNodeKind.PullRequest;
    public PullRequestSummary? PullRequest { get; init; }

    /// <summary>A pull request's author, shown first on its row.</summary>
    public PrPerson? Author { get; init; }

    /// <summary>A pull request's hover card.</summary>
    public PrCardViewModel? Card { get; init; }

    /// <summary>What the row shows on hover: a pull request's or run's card, otherwise the plain tooltip text.</summary>
    public object? Tip => (object?)Card ?? (object?)RunCard ?? (Owner is null ? ToolTip : $"{ToolTip}\n{Owner.ToolTip}");

    /// <summary>Who a remote branch belongs to, shown as an avatar at the start of its row.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOwner), nameof(Tip))]
    public partial BranchOwnerBadge? Owner { get; set; }

    public bool HasOwner => Owner is not null;

    /// <summary>
    /// What the row reads as when that isn't the whole <see cref="Label"/>: a branch or worktree's name without its
    /// ticket (shown as a chip) and without a "pr-305-" prefix (shown as a number).
    /// </summary>
    public string? ShortLabel { get; init; }
    public string Text => ShortLabel ?? Label;

    public bool IsWorkflowsSection { get; init; }
    public bool IsRun => Kind == SidebarNodeKind.WorkflowRun;
    public WorkflowRun? Run { get; init; }
    public RunCardViewModel? RunCard { get; init; }

    /// <summary>A run's age: "3m 12s" while running, "5 min ago" once finished (ticks while runs are going).</summary>
    [ObservableProperty]
    public partial string? ElapsedText { get; set; }
    public bool HasElapsed => ElapsedText is not null;

    partial void OnElapsedTextChanged(string? value) => OnPropertyChanged(nameof(HasElapsed));

    /// <summary>A branch (or pull request) with CI running on it; <see cref="ActiveRunsTip"/> names the workflows.</summary>
    public bool HasActiveRun => ActiveRunsTip is not null;
    public string? ActiveRunsTip { get; set; }

    /// <summary>The colour at the left of a pull request's row: where it stands (see <see cref="PrRail"/>).</summary>
    public IBrush? RailBrush { get; init; }
    public bool HasRail => RailBrush is not null;

    /// <summary>The icon of the branch a pull request goes into ("bugs"), from the branch rules; null when it has none.</summary>
    public Bitmap? TargetIcon { get; init; }

    /// <summary>"Into bugs": the branch a pull request goes into.</summary>
    public string? TargetTip { get; init; }

    /// <summary>Keeps the icon's place on every pull request row once any of them has one, so the rows line up.</summary>
    public bool ShowTargetSlot { get; init; }

    /// <summary>"#45" on a pull request row.</summary>
    public string? NumberText { get; init; }

    /// <summary>The issue-tracker ticket a pull request, branch or worktree is for ("E4-2361"), shown as a link.</summary>
    public string? Ticket { get; init; }
    public bool HasTicket => Ticket is not null;

    /// <summary>On a pull request's row the ticket follows its author; on a branch's or worktree's, the row's icon.</summary>
    public bool ShowLeadTicket => HasTicket && !HasRail;

    /// <summary>The pull request a worktree was made to review ("305"), in a pill coloured by where it stands.</summary>
    public string? ReviewNumber { get; init; }
    public bool HasReview => ReviewNumber is not null;

    /// <summary>Green while the pull request is open, purple once merged, red when closed, grey when not known.</summary>
    public IBrush? ReviewBrush { get; init; }
    public string? ReviewTip { get; init; }

    /// <summary>A heading inside PULL REQUESTS ("Needs your review").</summary>
    public bool IsPrGroup { get; init; }

    /// <summary>A pull request's checks: green passed, red failed, amber running.</summary>
    public IBrush? ChecksBrush => PullRequest?.Checks switch
    {
        ChecksState.Success => PrColors.Success,
        ChecksState.Failure => PrColors.Failure,
        ChecksState.Pending => PrColors.Pending,
        _ => null,
    };
    public bool HasChecks => ChecksBrush is not null;

    /// <summary>Approved, checks passed and nothing in the way: a green tick on the row.</summary>
    public bool IsReadyToMerge { get; init; }

    /// <summary>Approved, but something still holds the merge up: an outlined tick, with what's in the way.</summary>
    public string? ApprovedTip { get; init; }
    public bool IsApprovedNotReady => ApprovedTip is not null;
    public bool IsChangesRequested => PullRequest?.ReviewDecision == ReviewDecision.ChangesRequested;

    /// <summary>This pull request is waiting for your review.</summary>
    public bool IsReviewRequested => PullRequest?.WaitsForViewer == true;
    public bool ShowCount => IsSection || IsPrGroup;
    public bool HasAhead => Ahead is not null;
    public bool HasBehind => Behind is not null;

    /// <summary>The branch's remote branch was deleted (shown as a ✕ instead of ahead/behind).</summary>
    public bool IsUpstreamGone { get; init; }
}

/// <summary>Someone on a pull request row: their avatar (or initials until it loads) and, for a reviewer, their review.</summary>
public sealed partial class PrPerson : ObservableObject
{
    public PrPerson(string name, string? login, string? avatarUrl, string toolTip, ReviewState state = ReviewState.None)
    {
        Name = name;
        Login = login;
        AvatarUrl = avatarUrl;
        ToolTip = toolTip;
        State = state;
        Initials = Core.Avatars.AvatarIdentity.Initials(name);
        InitialsBrush = new SolidColorBrush(HslColor.FromHsl(Core.Avatars.AvatarIdentity.Hue(name), 0.45, 0.42).ToRgb());
    }

    public string Name { get; }

    /// <summary>Their login on the hosting service.</summary>
    public string? Login { get; }
    public string? AvatarUrl { get; }
    public string ToolTip { get; }
    public ReviewState State { get; }
    public string Initials { get; }
    public IBrush InitialsBrush { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvatar), nameof(Background))]
    public partial Bitmap? Avatar { get; set; }

    public bool HasAvatar => Avatar is not null;

    /// <summary>The circle behind the initials; none behind a picture, so a transparent one isn't ringed in colour.</summary>
    public IBrush? Background => HasAvatar ? null : InitialsBrush;

    /// <summary>The dot on a reviewer's avatar: green approved, red changes requested, grey still to review.</summary>
    public IBrush? StateBrush => State switch
    {
        ReviewState.Approved => PrColors.Success,
        ReviewState.ChangesRequested => PrColors.Failure,
        ReviewState.Commented => PendingBrush,
        ReviewState.None or ReviewState.Pending => PendingBrush,
        _ => null,
    };

    public bool HasState => StateBrush is not null;

    private static readonly IBrush PendingBrush = Palette.TextMuted;

    public static string Describe(Reviewer r) => r.State switch
    {
        ReviewState.Approved => $"{r.DisplayName} approved",
        ReviewState.ChangesRequested => $"{r.DisplayName} requested changes",
        ReviewState.Commented => r.IsRequested ? $"{r.DisplayName} commented (review still requested)" : $"{r.DisplayName} commented",
        ReviewState.Dismissed => $"{r.DisplayName}'s review was dismissed",
        _ => $"{r.DisplayName}: review requested",
    };
}

/// <summary>
/// Who a remote branch belongs to: the main author of its own commits, or its pull request's author. Shows their
/// avatar (initials, in the colour the graph gives them, until it loads); faded when it's only a guess.
/// </summary>
public sealed partial class BranchOwnerBadge : ObservableObject
{
    public BranchOwnerBadge(string name, string? email, string? avatarUrl, string? sampleSha, bool isGuess, string toolTip, string? login = null)
    {
        Name = name;
        Email = email;
        Login = login;
        AvatarUrl = avatarUrl;
        SampleSha = sampleSha;
        IsGuess = isGuess;
        ToolTip = toolTip;
        Initials = Core.Avatars.AvatarIdentity.Initials(name);
        InitialsBrush = new SolidColorBrush(HslColor.FromHsl(Core.Avatars.AvatarIdentity.Hue(email ?? name), 0.45, 0.42).ToRgb());
    }

    public string Name { get; }
    public string? Email { get; }

    /// <summary>Their login on the hosting service, when the owner is a pull request's author.</summary>
    public string? Login { get; }
    public string? AvatarUrl { get; }
    public string? SampleSha { get; }
    public bool IsGuess { get; }
    public string ToolTip { get; }
    public string Initials { get; }
    public IBrush InitialsBrush { get; }
    public double Opacity => IsGuess ? 0.45 : 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvatar), nameof(Background))]
    public partial Bitmap? Avatar { get; set; }

    public bool HasAvatar => Avatar is not null;
    public IBrush? Background => HasAvatar ? null : InitialsBrush;

    /// <summary>The badge for an owner worked out from the branch's commits.</summary>
    public static BranchOwnerBadge From(BranchOwner owner)
    {
        var o = owner.Owner;
        string tip;
        if (owner.IsGuess)
            tip = $"Owner: {o.Name}? No commits of its own (merged, or nothing added yet), so this is who wrote its newest commit.";
        else
        {
            tip = $"Owner: {o.Name}, {o.Commits} of {owner.OwnCommits} commit{(owner.OwnCommits == 1 ? "" : "s")} not on a main line";
            if (owner.Others.Count > 0) tip += "\nAlso: " + string.Join(", ", owner.Others.Select(a => $"{a.Name} ({a.Commits})"));
        }
        return new BranchOwnerBadge(o.Name, o.Email, null, owner.SampleSha, owner.IsGuess, tip);
    }
}

/// <summary>GitKraken-style left panel: LOCAL, REMOTE, TAGS and WORKTREES with a filter.</summary>
public partial class SidebarViewModel : ObservableObject
{
    private IReadOnlyList<RefInfo> _refs = [];
    private IReadOnlyList<WorktreeInfo> _worktrees = [];
    private IReadOnlyList<string> _leftovers = [];
    private IReadOnlyList<StashInfo> _stashes = [];
    private string? _currentWorktree;
    private Dictionary<string, int> _worktreeChanges = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _collapsed = ["REMOTE", "TAGS", "STASHES", "PULL REQUESTS/" + nameof(PrGroup.Drafts)];

    // Pull requests come from the hosting service, separately from the git refresh.
    private bool _showPullRequests;
    private IReadOnlyList<PullRequestSummary> _pullRequests = [];
    private string? _pullRequestsMessage;

    public ObservableCollection<SidebarNode> Nodes { get; } = [];

    // CI runs come from the hosting service too.
    private bool _showWorkflows;
    private IReadOnlyList<WorkflowRun> _runs = [];
    private string? _runsMessage;
    private Func<long, Task<IReadOnlyList<WorkflowJob>>>? _loadJobs;
    private Avalonia.Threading.DispatcherTimer? _clock;

    /// <summary>
    /// Shows the WORKFLOWS section (hidden when <paramref name="visible"/> is false). <paramref name="message"/> sits
    /// above the rows: "Loading…" or why runs can't be shown.
    /// </summary>
    public void SetWorkflows(bool visible, IReadOnlyList<WorkflowRun> runs, string? message, Func<long, Task<IReadOnlyList<WorkflowJob>>>? loadJobs)
    {
        _showWorkflows = visible;
        _runs = runs;
        _runsMessage = message;
        _loadJobs = loadJobs;
        Rebuild();
        // Running times tick every second while anything is going.
        _clock ??= new Avalonia.Threading.DispatcherTimer(TimeSpan.FromSeconds(1), Avalonia.Threading.DispatcherPriority.Background, (_, _) => Tick());
        if (runs.Any(r => r.IsActive)) _clock.Start();
        else _clock.Stop();
    }

    private void Tick()
    {
        foreach (var node in Flatten(Nodes.Where(n => n.IsWorkflowsSection)).Where(n => n.Run is not null))
        {
            node.ElapsedText = Elapsed(node.Run!);
            if (node.RunCard is { } card) card.DurationText = Duration(node.Run!);
        }
    }

    private static string Elapsed(WorkflowRun run) => run.Status switch
    {
        RunStatus.InProgress => Span(DateTimeOffset.Now - (run.StartedAt ?? run.CreatedAt)),
        RunStatus.Completed => DateText.Relative(run.UpdatedAt),
        _ => "queued " + Span(DateTimeOffset.Now - (run.StartedAt ?? run.CreatedAt)), // a re-run: from this attempt
    };

    private static string Duration(WorkflowRun run) => run.IsActive
        ? Span(DateTimeOffset.Now - (run.StartedAt ?? run.CreatedAt)) + " so far"
        : "took " + Span(run.UpdatedAt - (run.StartedAt ?? run.CreatedAt));

    /// <summary>"42s", "3m 12s", "1h 05m".</summary>
    private static string Span(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m"
            : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m {t.Seconds:00}s"
            : $"{t.Seconds}s";
    }

    /// <summary>"Build, Tests" for the branches with runs going, to mark their rows.</summary>
    private Dictionary<string, string> ActiveRunsByBranch() => _runs.Where(r => r.IsActive && r.Branch.Length > 0)
        .GroupBy(r => r.Branch, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => "CI running: " + string.Join(", ", g.Select(r => r.WorkflowName).Distinct()), StringComparer.Ordinal);

    /// <summary>Avatars for pull request authors and reviewers; set by the repository view model.</summary>
    public AvatarCache? Avatars
    {
        get => _avatars;
        set
        {
            if (_avatars is not null)
            {
                _avatars.Updated -= RefreshNewAvatars;
                _avatars.Changed -= RefreshAllAvatars;
            }
            _avatars = value;
            if (_avatars is not null)
            {
                _avatars.Updated += RefreshNewAvatars;
                _avatars.Changed += RefreshAllAvatars;
            }
        }
    }

    private AvatarCache? _avatars;

    // Who remote branches belong to (by full name, "origin/x"), worked out from history by the repository view model.
    private IReadOnlyDictionary<string, BranchOwner> _owners = new Dictionary<string, BranchOwner>();
    private (string Owner, string Repo)? _gitHubRepo;

    /// <summary>Sets remote branches' owners and fills them into the rows (without rebuilding the tree).</summary>
    public void SetOwners(IReadOnlyDictionary<string, BranchOwner> owners, (string Owner, string Repo)? gitHubRepo)
    {
        _owners = owners;
        _gitHubRepo = gitHubRepo;
        var prs = PullRequestsByBranch();
        foreach (var node in Flatten(Nodes.Where(n => n.IsSection && n.Label == "REMOTE")).Where(n => n.Kind == SidebarNodeKind.RemoteBranch))
            node.Owner = OwnerBadge(node.Target!, prs);
    }

    /// <summary>Jira projects ("E4") whose lower-case keys count in branch names; set by the repository view model.</summary>
    public IReadOnlySet<string> JiraProjects { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Open pull requests from this repository by their branch, whose author owns the branch.</summary>
    private Dictionary<string, PullRequestSummary> PullRequestsByBranch() => _pullRequests
        .Where(p => !p.IsCrossRepository)
        .GroupBy(p => p.HeadRef, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

    /// <summary>
    /// The hover card of open pull request <paramref name="number"/>: its row's, so avatars that load later show up
    /// (made afresh when the filter hides the row); null when it isn't open.
    /// </summary>
    public PrCardViewModel? CardForPullRequest(int number)
    {
        if (_pullRequests.FirstOrDefault(p => p.Number == number) is not { } pr) return null;
        if (Flatten(Nodes.Where(n => n.IsPullRequestsSection)).FirstOrDefault(n => n.PullRequest?.Number == number)?.Card is { } card)
            return card;
        var author = Person(pr.Author.DisplayName, pr.Author.Login, pr.Author.AvatarUrl, $"Opened by {pr.Author.NameAndLogin}");
        var reviewers = pr.Reviewers.Select(r => Person(r.DisplayName, r.Name, r.AvatarUrl, PrPerson.Describe(r), r.State)).ToList();
        return new PrCardViewModel(pr, author, reviewers, PullRequestTriage.Ticket(pr.Title).Key);
    }

    /// <summary>The hover card of the open pull request from branch <paramref name="r"/> (local or remote), if any.</summary>
    public PrCardViewModel? CardForBranch(RefInfo r) =>
        r.Kind is RefKind.LocalBranch or RefKind.RemoteBranch && PullRequestsByBranch().TryGetValue(r.ShortName, out var pr)
            ? CardForPullRequest(pr.Number)
            : null;

    /// <summary>A remote branch's owner: its pull request's author, else from its commits.</summary>
    private BranchOwnerBadge? OwnerBadge(BranchTarget target, Dictionary<string, PullRequestSummary> prs)
    {
        BranchOwnerBadge? badge = null;
        if (prs.TryGetValue(target.ShortName, out var pr))
            badge = new BranchOwnerBadge(pr.Author.DisplayName, null, pr.Author.AvatarUrl, null, false,
                $"Owner: {pr.Author.NameAndLogin}, who opened pull request #{pr.Number}", pr.Author.Login);
        else if (_owners.TryGetValue(target.Name, out var owner))
            badge = BranchOwnerBadge.From(owner);
        if (badge is not null) badge.Avatar = AvatarOf(badge);
        return badge;
    }

    private Bitmap? AvatarOf(BranchOwnerBadge badge) =>
        badge.Login is not null || badge.AvatarUrl is not null ? _avatars?.TryGetUser(badge.Login, badge.AvatarUrl)
        : badge.Email is { } email ? _avatars?.TryGet(email, _gitHubRepo, badge.SampleSha)
        : null;

    /// <summary>
    /// Fills in avatars that have loaded since the rows were built (without rebuilding the tree); with
    /// <paramref name="all"/>, asks again for every one (someone's chosen picture changed).
    /// </summary>
    private void RefreshAvatars(bool all)
    {
        foreach (var node in Flatten(Nodes.Where(n => n.IsSection && n.Label == "REMOTE")))
            if (node.Owner is { } badge && (all || badge.Avatar is null)) badge.Avatar = AvatarOf(badge);
        foreach (var node in Flatten(Nodes.Where(n => n.IsPullRequestsSection || n.IsWorkflowsSection)).Where(n => n.IsPullRequest || n.IsRun))
            foreach (var person in (node.Card?.Reviewers.Select(r => r.Person) ?? []).Prepend(node.Author))
                if (person is not null && (all || person.Avatar is null)) person.Avatar = AvatarOf(person);
    }

    private void RefreshNewAvatars() => RefreshAvatars(all: false);

    private void RefreshAllAvatars() => RefreshAvatars(all: true);

    private Bitmap? AvatarOf(PrPerson person) =>
        person.Login is null && person.AvatarUrl is null ? null : _avatars?.TryGetUser(person.Login, person.AvatarUrl);

    /// <summary>What an approved pull request is still waiting on, or null when it isn't approved or is ready to merge.</summary>
    private static string? ApprovedTip(PullRequestSummary pr)
    {
        if (!PullRequestTriage.IsApproved(pr) || PullRequestTriage.IsReadyToMerge(pr)) return null;
        var problems = PullRequestTriage.MergeProblems(pr);
        return problems.Count > 0 ? "Approved, but not ready to merge: " + string.Join(", ", problems)
            : "Approved, but GitHub isn't ready to merge it yet";
    }

    private PrPerson Person(string name, string? login, string? url, string toolTip, ReviewState state = ReviewState.None)
    {
        var person = new PrPerson(name, login, url, toolTip, state);
        person.Avatar = AvatarOf(person);
        return person;
    }

    [ObservableProperty]
    public partial string Filter { get; set; } = "";

    [ObservableProperty]
    public partial SidebarNode? SelectedNode { get; set; }

    partial void OnFilterChanged(string value) => Rebuild();

    /// <summary>Rebuilds the rows after the branch rules (grouping, icons) changed.</summary>
    public void RefreshRules() => Rebuild();

    public void Update(IReadOnlyList<RefInfo> refs, IReadOnlyList<StashInfo> stashes, IReadOnlyList<WorktreeInfo> worktrees,
        IReadOnlyList<string> leftovers, string currentWorktree)
    {
        _refs = refs;
        _stashes = stashes;
        _worktrees = worktrees;
        _leftovers = leftovers;
        _currentWorktree = currentWorktree;
        Rebuild();
    }

    /// <summary>Uncommitted changes per worktree path, shown on the WORKTREES rows; rebuilds only when they change.</summary>
    public void SetWorktreeChanges(IReadOnlyDictionary<string, int> changes)
    {
        if (changes.Count == _worktreeChanges.Count
            && changes.All(kv => _worktreeChanges.TryGetValue(kv.Key, out var n) && n == kv.Value))
            return;
        _worktreeChanges = new Dictionary<string, int>(changes, StringComparer.OrdinalIgnoreCase);
        Rebuild();
    }

    // Pull requests that worktrees were made to review and that aren't open any more.
    private Dictionary<int, PullRequestState> _reviewStates = [];

    /// <summary>
    /// Which of the pull requests that worktrees were made to review ("pr-305-…") have been merged or closed, shown
    /// on their rows; rebuilds only when that changes.
    /// </summary>
    public void SetReviewStates(IReadOnlyDictionary<int, PullRequestState> states)
    {
        if (states.Count == _reviewStates.Count && states.All(kv => _reviewStates.TryGetValue(kv.Key, out var s) && s == kv.Value)) return;
        _reviewStates = new Dictionary<int, PullRequestState>(states);
        Rebuild();
    }

    private int ChangesIn(string worktreePath) =>
        _worktreeChanges.FirstOrDefault(kv => WorktreeService.SamePath(kv.Key, worktreePath)).Value;

    /// <summary>
    /// Shows the PULL REQUESTS section (hidden when <paramref name="visible"/> is false, e.g. the remote isn't on
    /// a supported host). <paramref name="message"/> replaces the rows: "Loading…" or why they can't be shown.
    /// </summary>
    public void SetPullRequests(bool visible, IReadOnlyList<PullRequestSummary> pullRequests, string? message)
    {
        _showPullRequests = visible;
        _pullRequests = pullRequests;
        _pullRequestsMessage = message;
        Rebuild();
    }

    public void Clear()
    {
        _showWorkflows = false;
        _runs = [];
        _runsMessage = null;
        _clock?.Stop();
        _showPullRequests = false;
        _pullRequests = [];
        _pullRequestsMessage = null;
        _refs = [];
        _stashes = [];
        _worktrees = [];
        _leftovers = [];
        _worktreeChanges.Clear();
        _reviewStates.Clear();
        Nodes.Clear();
    }

    private void Rebuild()
    {
        // Remember which folders/sections the user collapsed or expanded.
        foreach (var n in Flatten(Nodes).Where(n => n.IsSection || n.IsFolder || n.Children.Count > 0))
        {
            if (n.IsExpanded) _collapsed.Remove(KeyOf(n));
            else _collapsed.Add(KeyOf(n));
        }
        Nodes.Clear();

        var filter = Filter.Trim();
        bool Match(string s) => filter.Length == 0 || s.Contains(filter, StringComparison.OrdinalIgnoreCase);
        var worktreeByBranch = _worktrees.Where(w => w.Branch is not null).GroupBy(w => w.Branch!).ToDictionary(g => g.Key, g => g.First());

        var running = ActiveRunsByBranch();
        // Ticket keys: capitals always, lower case for projects seen in pull request titles.
        var projects = new HashSet<string>(JiraProjects, StringComparer.OrdinalIgnoreCase);
        foreach (var p in _pullRequests)
            if (PullRequestTriage.Ticket(p.Title).Key is { } k) projects.Add(PullRequestTriage.Project(k));
        var prsByBranch = PullRequestsByBranch();
        var locals = _refs.Where(r => r.Kind == RefKind.LocalBranch && Match(r.Name)).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var local = Section("LOCAL", locals.Count);
        var localTree = new BranchTree(this, local, remote: null);
        foreach (var r in locals)
        {
            worktreeByBranch.TryGetValue(r.Name, out var wt);
            var otherWorktree = wt is not null && !WorktreeService.SamePath(wt.Path, _currentWorktree ?? "") ? wt : null;
            localTree.Add(r.Name, leaf => new SidebarNode(SidebarNodeKind.LocalBranch, leaf)
            {
                KindIcon = BranchIcons.ForBranch(r.Name),
                Ticket = TicketIn(leaf, projects).Ticket,
                ShortLabel = TicketIn(leaf, projects).Name,
                Target = BranchTarget.From(r, wt),
                IsCurrent = r.IsCurrent,
                Ahead = r.Ahead > 0 ? $"{r.Ahead}↑" : null,
                Behind = r.Behind > 0 ? $"{r.Behind}↓" : null,
                IsUpstreamGone = r.IsGone,
                HasWorktree = otherWorktree is not null,
                ActiveRunsTip = running.GetValueOrDefault(r.Name),
                ToolTip = r.Name
                    + (otherWorktree is not null ? $"\nChecked out in worktree {otherWorktree.Path}" : "")
                    + (r.UpstreamGone ? $"\n{r.Upstream} was deleted on the remote" : "")
                    + (r.MergedPullRequest is { } merged ? $"\nPull request #{merged} was merged, and the branch is no longer on the remote" : ""),
            });
        }
        localTree.Build();
        Nodes.Add(local);

        var remotes = _refs.Where(r => r.Kind == RefKind.RemoteBranch && Match(r.Name)).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var remote = Section("REMOTE", remotes.Count);
        foreach (var group in remotes.GroupBy(r => r.Name[..Math.Max(0, r.Name.Length - r.ShortName.Length - 1)]))
        {
            // Remote names start with the remote ("origin/feature/x"): the rules apply to the rest, under the remote's folder.
            var remoteTree = new BranchTree(this, remote, group.Key);
            foreach (var r in group)
            {
                var target = BranchTarget.From(r, null);
                remoteTree.Add(r.ShortName, leaf => new SidebarNode(SidebarNodeKind.RemoteBranch, leaf)
                {
                    KindIcon = BranchIcons.ForBranch(r.ShortName),
                    Ticket = TicketIn(leaf, projects).Ticket,
                    ShortLabel = TicketIn(leaf, projects).Name,
                    Target = target,
                    ToolTip = r.Name,
                    ActiveRunsTip = running.GetValueOrDefault(r.ShortName),
                    Owner = OwnerBadge(target, prsByBranch),
                });
            }
            remoteTree.Build();
        }
        Nodes.Add(remote);

        var tags = _refs.Where(r => r.Kind == RefKind.Tag && Match(r.Name)).OrderByDescending(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var tagSection = Section("TAGS", tags.Count);
        foreach (var r in tags)
            tagSection.Children.Add(new SidebarNode(SidebarNodeKind.Tag, r.Name) { Target = BranchTarget.From(r, null), ToolTip = r.Name });
        Nodes.Add(tagSection);

        var stashes = _stashes.Where(s => Match(s.Message) || Match(s.Branch ?? "")).ToList();
        var stashSection = Section("STASHES", stashes.Count);
        foreach (var s in stashes)
        {
            stashSection.Children.Add(new SidebarNode(SidebarNodeKind.Stash, s.Message)
            {
                Stash = s,
                Subtitle = s.Branch,
                ToolTip = $"{s.RefName}: {s.Message}\n{(s.Branch is null ? "" : $"On {s.Branch}, ")}{s.When.LocalDateTime:g}",
            });
        }
        Nodes.Add(stashSection);

        var worktrees = _worktrees.Where(w => Match(w.Name) || Match(w.Branch ?? "")).ToList();
        var leftovers = _leftovers.Where(p => Match(Path.GetFileName(p))).ToList();
        var wtSection = new SidebarNode(SidebarNodeKind.Section, "WORKTREES")
        {
            Count = worktrees.Count,
            IsWorktreesSection = true,
            IsExpanded = !_collapsed.Contains("WORKTREES") || filter.Length > 0,
        };
        // A worktree made to review a pull request ("pr-305-…") shows the number in a pill; those keep their places
        // in the list, in number order.
        var open = _pullRequests.Select(p => p.Number).ToHashSet();
        var rows = new List<(int? Review, SidebarNode Node)>();
        foreach (var w in worktrees)
        {
            var isCurrent = WorktreeService.SamePath(w.Path, _currentWorktree ?? "");
            var branchRef = w.Branch is null ? null : _refs.FirstOrDefault(r => r.Kind == RefKind.LocalBranch && r.Name == w.Branch);
            var state = w.IsPrunable ? " (missing)" : w.IsLocked ? " (locked)" : "";
            var changes = ChangesIn(w.Path);
            var review = w.IsMain ? null : PullRequestTriage.ReviewWorktree(w.Name);
            PullRequestState? reviewState = review is not { } pr ? null
                : open.Contains(pr.Number) ? PullRequestState.Open
                : _reviewStates.TryGetValue(pr.Number, out var finished) ? finished
                : null;
            var name = review?.Name ?? w.Name;
            var (ticket, rest) = TicketIn(name, projects);
            // The branch is only worth its space when it says more than the folder's name (and the row's icon) do.
            var repeatsName = w.Branch is { } b && (b.Equals(name, StringComparison.OrdinalIgnoreCase) || b.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase));
            rows.Add((review?.Number, new SidebarNode(SidebarNodeKind.Worktree, w.IsMain ? $"{w.Name} (main)" : w.Name)
            {
                ShortLabel = w.IsMain ? $"{rest ?? name} (main)" : rest ?? name,
                ReviewNumber = review?.Number.ToString(),
                ReviewBrush = reviewState switch
                {
                    PullRequestState.Open => Palette.Success,
                    PullRequestState.Merged => Palette.Purple,
                    PullRequestState.Closed => Palette.Failure,
                    _ => Palette.TextMuted,
                },
                ReviewTip = review is null ? null : $"Pull request #{review.Value.Number}" + reviewState switch
                {
                    PullRequestState.Open => " is open",
                    PullRequestState.Merged => " was merged",
                    PullRequestState.Closed => " was closed without merging",
                    _ => "",
                },
                Ticket = ticket,
                ChangesText = changes > 0 ? changes.ToString() : null,
                Worktree = w,
                KindIcon = BranchIcons.ForBranch(w.Branch),
                Target = branchRef is not null ? BranchTarget.From(branchRef, w) : w.HeadSha is not null ? new BranchTarget(RefKind.DetachedHead, "HEAD", w.HeadSha, Worktree: w) : null,
                IsCurrent = isCurrent,
                IsDimmed = w.IsPrunable || w.IsLocked,
                Subtitle = reviewState == PullRequestState.Merged ? "merged"
                    : reviewState == PullRequestState.Closed ? "closed"
                    : repeatsName ? null
                    : w.Branch ?? (w.IsDetached ? "detached" : null),
                ToolTip = $"{w.Path}\n{(w.Branch is null ? "detached HEAD" : w.Branch)}{state}",
            }));
        }
        var byNumber = new Queue<SidebarNode>(rows.Where(r => r.Review is not null)
            .OrderBy(r => r.Review).ThenBy(r => r.Node.Label, StringComparer.OrdinalIgnoreCase).Select(r => r.Node));
        foreach (var (review, node) in rows) wtSection.Children.Add(review is null ? node : byNumber.Dequeue());
        wtSection.ContainsCurrent = wtSection.Children.Any(c => c.IsCurrent);
        foreach (var path in leftovers)
        {
            var folder = Path.GetFileName(path);
            wtSection.Children.Add(new SidebarNode(SidebarNodeKind.Worktree, folder)
            {
                Ticket = TicketIn(folder, projects).Ticket,
                ShortLabel = TicketIn(folder, projects).Name,
                LeftoverPath = path,
                IsDimmed = true,
                Subtitle = "leftover",
                ToolTip = $"{path}\nNot a registered worktree any more (removal was interrupted). Right-click to delete it.",
            });
        }
        Nodes.Add(wtSection);

        if (!_showPullRequests)
        {
            AddWorkflowsSection(Match, filter);
            return;
        }
        var prs = _pullRequests.Where(p => Match($"#{p.Number} {p.Title}") || Match(p.Author.Login) || Match(p.Author.Name ?? "") || Match(p.HeadRef)).ToList();
        var prSection = new SidebarNode(SidebarNodeKind.Section, "PULL REQUESTS")
        {
            Count = prs.Count,
            IsPullRequestsSection = true,
            IsExpanded = !_collapsed.Contains("PULL REQUESTS") || filter.Length > 0,
        };
        if (_pullRequestsMessage is { } message)
            prSection.Children.Add(new SidebarNode(SidebarNodeKind.Message, message) { IsDimmed = true, ToolTip = message });
        // Tickets: from the title, else from the branch name when it uses a project seen in the titles ("E4").
        var titled = prs.ToDictionary(p => p.Number, p => PullRequestTriage.Ticket(p.Title));
        var targetIcons = prs.Select(p => p.BaseRef).Distinct(StringComparer.Ordinal)
            .ToDictionary(b => b, b => BranchIcons.ForBranch(b) ?? BranchIcons.ForFolder(b), StringComparer.Ordinal);
        var anyTargetIcon = targetIcons.Values.Any(i => i is not null);
        foreach (var group in prs.GroupBy(PullRequestTriage.Group).OrderBy(g => g.Key))
        {
            var key = "PULL REQUESTS/" + group.Key;
            var heading = new SidebarNode(SidebarNodeKind.Folder, group.Key switch
            {
                PrGroup.NeedsYourReview => "Needs your review",
                PrGroup.Yours => "Yours",
                PrGroup.Others => "Others",
                _ => "Drafts",
            })
            {
                IsPrGroup = true,
                Count = group.Count(),
                FolderKey = key,
                IsExpanded = !_collapsed.Contains(key) || filter.Length > 0,
            };
            // Ready to merge first, then by number.
            foreach (var p in group.OrderByDescending(PullRequestTriage.IsReadyToMerge).ThenBy(p => p.Number))
            {
                var (ticket, title) = titled[p.Number];
                ticket ??= PullRequestTriage.TicketFromBranch(p.HeadRef, projects);
                var author = Person(p.Author.DisplayName, p.Author.Login, p.Author.AvatarUrl, $"Opened by {p.Author.NameAndLogin}");
                var reviewers = p.Reviewers.Select(r => Person(r.DisplayName, r.Name, r.AvatarUrl, PrPerson.Describe(r), r.State)).ToList();
                heading.Children.Add(new SidebarNode(SidebarNodeKind.PullRequest, title)
                {
                    PullRequest = p,
                    Author = author,
                    IsDimmed = p.IsDraft,
                    NumberText = $"#{p.Number}",
                    Ticket = ticket,
                    RailBrush = PrRailColors.For(PullRequestTriage.Rail(p)),
                    TargetIcon = targetIcons[p.BaseRef],
                    TargetTip = $"Into {p.BaseRef}",
                    ShowTargetSlot = anyTargetIcon,
                    IsReadyToMerge = PullRequestTriage.IsReadyToMerge(p),
                    ApprovedTip = ApprovedTip(p),
                    Card = new PrCardViewModel(p, author, reviewers, ticket),
                    ActiveRunsTip = p.IsCrossRepository ? null : running.GetValueOrDefault(p.HeadRef),
                    ToolTip = $"#{p.Number} {p.Title}\nInto {p.BaseRef}" + (PullRequestTriage.IsReadyToMerge(p) ? "\nReady to merge" : ""),
                });
            }
            prSection.Children.Add(heading);
        }
        Nodes.Add(prSection);
        AddWorkflowsSection(Match, filter);
    }

    /// <summary>Running and queued runs, then the latest finished ones under "Recent".</summary>
    private void AddWorkflowsSection(Func<string, bool> match, string filter)
    {
        if (!_showWorkflows) return;
        var runs = _runs.Where(r => match(r.WorkflowName) || match(r.Branch) || match(r.Title) || match(r.Actor.Login)).ToList();
        var section = new SidebarNode(SidebarNodeKind.Section, "WORKFLOWS")
        {
            Count = runs.Count(r => r.IsActive),
            IsWorkflowsSection = true,
            IsExpanded = !_collapsed.Contains("WORKFLOWS") || filter.Length > 0,
        };
        if (_runsMessage is { } message)
            section.Children.Add(new SidebarNode(SidebarNodeKind.Message, message) { IsDimmed = true, ToolTip = message });

        SidebarNode RunNode(WorkflowRun run)
        {
            var actor = Person(run.Actor.Login, run.Actor.Login, run.Actor.AvatarUrl, $"Started by {run.Actor.Login}");
            var card = new RunCardViewModel(run, actor, _loadJobs) { DurationText = Duration(run) };
            return new SidebarNode(SidebarNodeKind.WorkflowRun, run.WorkflowName)
            {
                Run = run,
                RunCard = card,
                Author = actor,
                RailBrush = RunRailColors.For(WorkflowTriage.Rail(run)),
                Subtitle = run.Branch,
                KindIcon = null,
                IsDimmed = !run.IsActive,
                ElapsedText = Elapsed(run),
                ToolTip = $"{run.WorkflowName} #{run.Number}",
            };
        }

        foreach (var run in runs.Where(r => r.IsActive)) section.Children.Add(RunNode(run));
        var finished = runs.Where(r => !r.IsActive).ToList();
        if (finished.Count > 0)
        {
            const string key = "WORKFLOWS/Recent";
            var recent = new SidebarNode(SidebarNodeKind.Folder, "Recent")
            {
                IsPrGroup = true,
                Count = finished.Count,
                FolderKey = key,
                IsExpanded = !_collapsed.Contains(key) || filter.Length > 0,
            };
            foreach (var run in finished) recent.Children.Add(RunNode(run));
            section.Children.Add(recent);
        }
        Nodes.Add(section);
    }

    /// <summary>
    /// The ticket in a branch's or worktree's name ("E4-2361") and the name without it, for a row that shows the
    /// ticket as a chip; nulls when it has none.
    /// </summary>
    private static (string? Ticket, string? Name) TicketIn(string name, IReadOnlySet<string> projects) =>
        PullRequestTriage.KeyInBranch(name, projects) is { } key
            ? (key.Key, PullRequestTriage.WithoutKey(name, key.Start, key.Length))
            : (null, null);

    private SidebarNode Section(string name, int count) => new(SidebarNodeKind.Section, name)
    {
        Count = count,
        IsExpanded = !_collapsed.Contains(name) || Filter.Trim().Length > 0,
    };

    /// <summary>
    /// Builds the branch rows of a section, nested as the branch rules say: by the slashes in their names, or under
    /// a rule's group ("bug/x" under "bugs"). A branch named like a group folder becomes that folder, so the bugs
    /// branch holds the bug/* branches.
    /// </summary>
    private sealed class BranchTree(SidebarViewModel owner, SidebarNode section, string? remote)
    {
        private readonly List<(string Name, IReadOnlyList<string> Folders, string Label, SidebarNode Node)> _items = [];

        public void Add(string name, Func<string, SidebarNode> factory)
        {
            var (folders, label) = BranchRuleSet.Current.Place(name);
            if (remote is { Length: > 0 }) folders = [remote, .. folders];
            _items.Add((name, folders, label, factory(label)));
        }

        public void Build()
        {
            var byPath = new Dictionary<string, SidebarNode>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in _items) byPath.TryAdd(string.Join('/', [.. item.Folders, item.Label]), item.Node);
            var containers = new Dictionary<string, SidebarNode>(StringComparer.OrdinalIgnoreCase);
            var placed = new HashSet<SidebarNode>();
            var filtering = owner.Filter.Trim().Length > 0;
            // Rules apply below the remote's folder, so that's the level whose folders get icons.
            var ruleDepth = remote is { Length: > 0 } ? 1 : 0;

            SidebarNode Container(IReadOnlyList<string> folders, int depth, string name)
            {
                var path = string.Join('/', folders.Take(depth + 1));
                if (containers.TryGetValue(path, out var existing)) return existing;
                var parent = depth == 0 ? section : Container(folders, depth - 1, name);
                var key = section.Label + "/" + path;
                if (byPath.TryGetValue(path, out var branch))
                {
                    // A branch with the group's name: its row is the folder.
                    branch.FolderKey = key;
                    branch.IsExpanded = !owner._collapsed.Contains(key) || filtering;
                    InsertFolder(parent, branch);
                    placed.Add(branch);
                    containers[path] = branch;
                    return branch;
                }
                var rulePath = string.Join('/', folders.Skip(ruleDepth).Take(depth + 1 - ruleDepth));
                var folder = new SidebarNode(SidebarNodeKind.Folder, folders[depth])
                {
                    KindIcon = depth == ruleDepth ? BranchIcons.ForFolder(rulePath) : null,
                    IsExpanded = !owner._collapsed.Contains(key) || filtering,
                    ToolTip = key,
                    FolderKey = key,
                    BranchPrefix = ruleDepth == 0 ? RealPrefix(name, folders.Count, depth) : null,
                };
                InsertFolder(parent, folder);
                containers[path] = folder;
                return folder;
            }

            foreach (var (name, folders, _, node) in _items)
            {
                var parent = folders.Count == 0 ? section : Container(folders, folders.Count - 1, name);
                if (placed.Add(node)) parent.Children.Add(node);
            }

            // Show where the current branch is while its folders are collapsed.
            foreach (var (_, folders, _, _) in _items.Where(i => i.Node.IsCurrent))
            {
                section.ContainsCurrent = true;
                for (var depth = 0; depth < folders.Count; depth++)
                    if (containers.TryGetValue(string.Join('/', folders.Take(depth + 1)), out var c)) c.ContainsCurrent = true;
            }
        }

        /// <summary>Folders (and branches holding others) sort before plain branches, like a file tree.</summary>
        private static void InsertFolder(SidebarNode parent, SidebarNode folder)
        {
            var at = parent.Children.TakeWhile(c => c.IsFolder || c.FolderKey is not null).Count();
            parent.Children.Insert(at, folder);
        }

        /// <summary>
        /// The real name prefix of the branches in a folder ("bug/" for the bugs group of bug/x), for creating a
        /// branch in it; null when the folder doesn't stand for one.
        /// </summary>
        private static string? RealPrefix(string name, int folderCount, int depth)
        {
            var parts = name.Split('/');
            var below = folderCount - depth;
            return parts.Length > below ? string.Join('/', parts[..^below]) + "/" : null;
        }
    }

    private static string KeyOf(SidebarNode n) => n.IsSection ? n.Label : n.FolderKey ?? n.ToolTip ?? n.Label;

    private static IEnumerable<SidebarNode> Flatten(IEnumerable<SidebarNode> nodes) =>
        nodes.SelectMany(n => Flatten(n.Children).Prepend(n));
}
