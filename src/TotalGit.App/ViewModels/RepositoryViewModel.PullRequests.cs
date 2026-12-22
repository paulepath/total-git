using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TotalGit.App.Services;
using TotalGit.Core.Git;
using TotalGit.Core.Hosting;
using TotalGit.Core.Worktrees;

namespace TotalGit.App.ViewModels;

// Pull requests from the repository's hosting service: the sidebar list, opening one in its review window, and
// checking it out into a worktree.
public partial class RepositoryViewModel
{
    private IPullRequestProvider? _prProvider;
    private RemoteHostInfo? _prHost;
    private IReadOnlyList<PullRequestSummary> _pullRequests = [];
    private int _prListRequest;
    private DateTimeOffset _prListLoadedAt;

    /// <summary>Creates pull request providers for supported hosts; set by the shell. Null hides pull requests.</summary>
    public IPullRequestProviderFactory? PullRequestProviders { get; init; }

    /// <summary>Moves the user's sign-in to another of their accounts when the signed-in one can't see the repository; set by the shell.</summary>
    public IHostAccountSwitcher? AccountSwitcher { get; init; }

    /// <summary>Review windows open for this repository (pull requests and local reviews), by review.</summary>
    private readonly Dictionary<string, PullRequestReviewViewModel> _reviews = [];

    /// <summary>Marks of files reviewed, kept on this machine (shared by every repository).</summary>
    private static readonly Lazy<ReviewMarks> Marks = new(() => new ReviewMarks(Path.Combine(AppSettings.DataDirectory, "review-marks.json")));

    /// <summary>Raised to show a pull request's review window (new, or already open: then it's brought to the front).</summary>
    public event Action<PullRequestReviewViewModel>? ReviewWindowRequested;

    /// <summary>After a repository loads: picks the provider for its remote and lists its pull requests.</summary>
    private void UpdatePullRequestHost()
    {
        var host = PullRequestProviders is null ? null : RemoteHostParser.Parse(_state?.OriginUrl);
        if (host == _prHost) return;
        _prHost = host;
        _prProvider = host is null ? null : PullRequestProviders!.TryCreate(host);
        _pullRequests = [];
        _prHighlight = null;
        _mergedBranches.Clear();
        _mergedAsked.Clear();
        _finishedReviews.Clear();
        CloseReviewWindows();
        if (_prProvider is null)
        {
            Sidebar.SetPullRequests(false, [], null);
            return;
        }
        _ = RefreshPullRequestsAsync();
    }

    /// <summary>Lists the open pull requests again (unless <paramref name="ifOlderThan"/> says the list is recent).</summary>
    /// <param name="switchAccount">When the host can't find the repository, try the user's other accounts.</param>
    public async Task RefreshPullRequestsAsync(TimeSpan? ifOlderThan = null, bool switchAccount = true)
    {
        if (_prProvider is not { } provider) return;
        if (ifOlderThan is { } age && DateTimeOffset.Now - _prListLoadedAt < age) return;
        var request = ++_prListRequest;
        _prListLoadedAt = DateTimeOffset.Now;
        if (_pullRequests.Count == 0) Sidebar.SetPullRequests(true, [], "Loading…");
        try
        {
            // Off the UI thread: the first call may run `gh auth token` for the token.
            var list = await Task.Run(() => provider.ListOpenAsync());
            if (request != _prListRequest || provider != _prProvider) return;
            _pullRequests = list;
            LearnJiraProjects(list);
            Sidebar.SetPullRequests(true, list, list.Count == 0 ? "No open pull requests" : null);
            UpdatePullRequestHighlight();
            // The branch labels' pull request chips.
            if (_state is not null) RebuildGraph();
            await FindFinishedReviewsAsync();
            await FindMergedBranchesAsync();
        }
        catch (HostException ex)
        {
            if (request != _prListRequest || provider != _prProvider) return;
            if (switchAccount && ex.Kind == HostErrorKind.NotFound && await SwitchAccountForAsync(provider.Host) is { } switched)
            {
                // A switch asks everything again; an account that was already right (switched meanwhile) just this.
                if (switched.From is null) await RefreshPullRequestsAsync(switchAccount: false);
                return;
            }
            if (request != _prListRequest || provider != _prProvider) return;
            _prListLoadedAt = default; // try again next time
            Sidebar.SetPullRequests(true, _pullRequests, ex.Message);
        }
    }

    /// <summary>
    /// Local branches with no upstream whose pull request was merged, with the tip it merged: a branch pushed without
    /// -u never learns that its remote branch was deleted, so this is how it counts as gone. Kept while the tip stays.
    /// </summary>
    private Dictionary<string, (int Number, string Tip)> _mergedBranches = new(StringComparer.Ordinal);

    /// <summary>Branch tips already asked about, so each is asked once (unless <c>again</c>).</summary>
    private readonly HashSet<string> _mergedAsked = new(StringComparer.Ordinal);

    /// <summary>The state with <see cref="RefInfo.MergedPullRequest"/> set on the branches found merged.</summary>
    private RepositoryState WithMergedBranches(RepositoryState state) => _mergedBranches.Count == 0 ? state : state with
    {
        Refs = [.. state.Refs.Select(r => r is { Kind: RefKind.LocalBranch, Upstream: null } && _mergedBranches.TryGetValue(r.Name, out var m) && m.Tip == r.TargetSha
            ? r with { MergedPullRequest = m.Number }
            : r)],
    };

    /// <summary>
    /// Asks the host which local-only branches (no upstream, no remote branch of the same name) were the head of a
    /// merged pull request, and counts those that haven't moved since as gone. Refreshes when that changes.
    /// </summary>
    /// <param name="again">Ask about every such branch, not only tips not asked about yet.</param>
    private async Task FindMergedBranchesAsync(bool again = false)
    {
        if (_prProvider is not { } provider || _state is not { } state) return;
        var onRemote = state.Refs.Where(r => r.Kind == RefKind.RemoteBranch).Select(r => r.ShortName).ToHashSet(StringComparer.Ordinal);
        var candidates = state.Refs.Where(r => r is { Kind: RefKind.LocalBranch, Upstream: null, IsNew: false } && !onRemote.Contains(r.Name)).ToList();
        var ask = candidates.Where(r => again || !_mergedAsked.Contains($"{r.Name}@{r.TargetSha}")).ToList();

        var found = new Dictionary<string, (int Number, string Tip)>(StringComparer.Ordinal);
        foreach (var r in candidates)
            if (_mergedBranches.TryGetValue(r.Name, out var known) && known.Tip == r.TargetSha && !ask.Contains(r)) found[r.Name] = known;
        if (ask.Count > 0)
        {
            try
            {
                var merged = await Task.Run(() => provider.FindMergedAsync([.. ask.Select(r => r.Name)]));
                if (provider != _prProvider || _state is null) return;
                foreach (var pr in merged)
                {
                    var branch = ask.First(r => r.Name == pr.HeadRef);
                    // Commits added after the merge are new work: then the branch isn't gone.
                    if (branch.TargetSha == pr.HeadSha || await GitActions.IsAncestorAsync(state.WorkingDirectory, branch.TargetSha, pr.HeadSha))
                        found[branch.Name] = (pr.Number, branch.TargetSha);
                }
                foreach (var r in ask) _mergedAsked.Add($"{r.Name}@{r.TargetSha}");
            }
            catch (HostException)
            {
                return; // the pull request list shows what went wrong
            }
        }

        var changed = found.Count != _mergedBranches.Count || found.Any(kv => !_mergedBranches.TryGetValue(kv.Key, out var m) || m != kv.Value);
        _mergedBranches = found;
        if (changed) await RefreshRefsAsync();
    }

    /// <summary>Pull requests that worktrees named "pr-305-…" were made to review and that have been merged or closed.</summary>
    private readonly Dictionary<int, PullRequestState> _finishedReviews = [];

    /// <summary>
    /// Asks the host about the pull requests of review worktrees ("pr-305-…") that aren't in the open list, so their
    /// rows can say merged or closed. Each is asked once: a merged or closed pull request rarely changes again.
    /// </summary>
    private async Task FindFinishedReviewsAsync()
    {
        if (_prProvider is not { } provider) return;
        var open = _pullRequests.Select(p => p.Number).ToHashSet();
        // One that was reopened is in the open list again.
        var changed = false;
        foreach (var reopened in _finishedReviews.Keys.Where(open.Contains).ToList()) changed |= _finishedReviews.Remove(reopened);
        var ask = _worktrees.Where(w => !w.IsMain).Select(w => PullRequestTriage.ReviewWorktree(w.Name)?.Number).OfType<int>()
            .Where(n => !open.Contains(n) && !_finishedReviews.ContainsKey(n)).Distinct().ToList();
        foreach (var number in ask)
        {
            try
            {
                var state = await Task.Run(() => provider.GetStateAsync(number));
                if (provider != _prProvider) return;
                if (state is PullRequestState.Merged or PullRequestState.Closed)
                {
                    _finishedReviews[number] = state.Value;
                    changed = true;
                }
            }
            catch (HostException)
            {
                break; // the pull request list shows what went wrong; the rows stay as they are
            }
        }
        if (changed) Sidebar.SetReviewStates(_finishedReviews);
    }

    /// <summary>
    /// The host can't find <paramref name="host"/>'s repository: when another of the user's accounts can see it,
    /// switches to that one, says so and asks the host for everything again. Null when no account can see it.
    /// </summary>
    private async Task<AccountSwitch?> SwitchAccountForAsync(RemoteHostInfo host)
    {
        if (AccountSwitcher is null || await AccountSwitcher.UseAccountThatCanSeeAsync(host) is not { } switched) return null;
        if (switched.From is not null)
        {
            ShowInfo(SwitchedMessage(switched));
            AfterAccountSwitched();
        }
        return switched;
    }

    private string SwitchedMessage(AccountSwitch switched)
    {
        var repo = _prHost is { } h ? $"{h.Owner}/{h.Repo}" : "this repository";
        return $"Switched your GitHub account from {switched.From} to {switched.Login}, as only {switched.Login} can see {repo}.";
    }

    /// <summary>Another account is signed in now: what was asked as the old one is asked again.</summary>
    private void AfterAccountSwitched()
    {
        _viewerLogin = null;
        _ = RefreshPullRequestsAsync(switchAccount: false);
        _ = RefreshWorkflowsAsync(switchAccount: false);
    }

    [RelayCommand]
    private Task RefreshPullRequestList() => RefreshPullRequestsAsync();

    /// <summary>Opens a pull request in its own review window (or brings its window to the front).</summary>
    [RelayCommand]
    private void OpenPullRequest(PullRequestSummary summary)
    {
        if (_prProvider is not { } provider || _state is null || _session is not { } session) return;
        var ticket = PullRequestTriage.Ticket(summary.Title).Key ?? PullRequestTriage.TicketFromBranch(summary.HeadRef,
            _pullRequests.Select(p => PullRequestTriage.Ticket(p.Title).Key).OfType<string>().Select(PullRequestTriage.Project)
                .ToHashSet(StringComparer.OrdinalIgnoreCase));
        OpenReview(new PullRequestSource(provider, summary), ticket);
    }

    /// <summary>The repository as <c>owner/name</c> on its host, when that has pull requests (to match notifications to tabs).</summary>
    public string? PullRequestRepository => _prHost is { } h && _prProvider is not null ? $"{h.Owner}/{h.Repo}" : null;

    /// <summary>Opens pull request <paramref name="number"/> in its review window (from a notification); false when it can't.</summary>
    public async Task<bool> OpenPullRequestByNumberAsync(int number)
    {
        if (_prProvider is not { } provider) return false;
        var summary = _pullRequests.FirstOrDefault(p => p.Number == number);
        if (summary is null)
        {
            try
            {
                summary = (await Task.Run(() => provider.GetPullRequestAsync(number))).Summary;
            }
            catch (HostException ex)
            {
                ShowError(ex.Message);
                return false;
            }
        }
        OpenPullRequest(summary);
        return true;
    }

    /// <summary>Merges a pull request on the host, after asking how; then fetches, so its merge and deleted branch show here.</summary>
    [RelayCommand]
    private async Task MergePullRequestAsync(PullRequestSummary pr)
    {
        if (_prProvider is not { } provider || Dialogs is null || _state is not { } state) return;
        MergeOptions options;
        try
        {
            options = await Task.Run(() => provider.GetMergeOptionsAsync());
        }
        catch (HostException ex)
        {
            ShowError(ex.Message);
            return;
        }
        if (await PullRequestMerging.AskAsync(pr, options, Dialogs.ShowFormAsync) is not { } choice) return;

        string message;
        IsBusy = true;
        BusyText = $"Merging #{pr.Number}…";
        try
        {
            message = await PullRequestMerging.MergeAsync(provider, pr, choice, state.WorkingDirectory);
        }
        catch (HostException ex)
        {
            ShowError($"Couldn't merge #{pr.Number}: {ex.Message}");
            return;
        }
        finally
        {
            IsBusy = false;
            BusyText = null;
        }
        await AfterPullRequestMergedAsync(message);
    }

    /// <summary>
    /// After a merge (here or in a review window): fetches, so the merge and any deleted branch show, lists the
    /// pull requests again, and offers to clean up local branches whose remote branch went.
    /// </summary>
    private async Task AfterPullRequestMergedAsync(string message)
    {
        ShowInfo(message);
        if (_state is not { } state) return;
        try
        {
            await GitActions.FetchAsync(state.WorkingDirectory);
        }
        catch (GitCommandException)
        {
            // Offline for a moment: the next fetch shows it.
        }
        await RefreshRefsAsync();
        await RefreshPullRequestsAsync();
        OfferCleanUp(message);
    }

    /// <summary>
    /// Selects a pull request's newest commit in the graph. When that commit isn't on a branch here yet (not fetched,
    /// or from a fork), shows its branch's tip instead if there is one, else says why it can't.
    /// </summary>
    private async Task RevealPullRequestAsync(PullRequestSummary pr)
    {
        if (_state is not { } state) return;
        var worktree = state.WorkingDirectory;
        bool onGraph;
        try { onGraph = pr.HeadSha.Length > 0 && await GitActions.IsOnGraphRefAsync(worktree, pr.HeadSha); }
        catch (GitCommandException) { onGraph = false; }
        if (_state != state) return;
        if (onGraph)
        {
            await HighlightPullRequestAsync(pr, pr.HeadSha);
            await SelectShaAsync(pr.HeadSha);
            return;
        }

        var review = new MenuAction("Review it", OpenPullRequestCommand, pr, Icon: MenuIcons.Open);
        var fetch = new MenuAction("Fetch", FetchCommand);
        var remote = _prHost?.RemoteName ?? "origin";
        if (!pr.IsCrossRepository && state.Refs.FirstOrDefault(r => r.Kind == RefKind.RemoteBranch && r.Name == $"{remote}/{pr.HeadRef}") is { } branch)
        {
            await HighlightPullRequestAsync(pr, branch.TargetSha);
            await SelectShaAsync(branch.TargetSha);
            Banner = new Banner($"#{pr.Number}'s newest commit hasn't been fetched yet: showing {branch.Name} as it was at the last fetch.", false, [fetch, review]);
            return;
        }
        ClearPullRequestHighlight();
        Banner = new Banner(pr.IsCrossRepository
            ? $"#{pr.Number} comes from a fork, so its commits aren't on any branch here. Double-click it to review it."
            : $"#{pr.Number}'s branch {pr.HeadRef} isn't here yet. Fetch to see it in the graph, or double-click it to review it.",
            false, pr.IsCrossRepository ? [review] : [fetch, review]);
    }

    private PullRequestHighlight? _prHighlight;

    /// <summary>
    /// Makes a pull request stand out in the graph: its commits (those on <paramref name="headSha"/> and not on its
    /// base branch) and a row showing where it would merge.
    /// </summary>
    private async Task HighlightPullRequestAsync(PullRequestSummary pr, string headSha)
    {
        if (_state is not { } state) return;
        var remote = _prHost?.RemoteName ?? "origin";
        var baseRef = state.Refs.FirstOrDefault(r => r.Kind == RefKind.RemoteBranch && r.Name == $"{remote}/{pr.BaseRef}")
            ?? state.Refs.FirstOrDefault(r => r.Kind == RefKind.LocalBranch && r.Name == pr.BaseRef);
        IReadOnlyList<string> own = [headSha];
        if (baseRef is not null)
        {
            try { own = await GitActions.RevListAsync(state.WorkingDirectory, $"{baseRef.TargetSha}..{headSha}", 500); }
            catch (GitCommandException) { }
        }
        if (_state != state) return;
        _prHighlight = new PullRequestHighlight(pr.Number, headSha, baseRef?.TargetSha, pr.BaseRef, own.ToHashSet(),
            pr.Author.DisplayName, Sidebar.CardForPullRequest(pr.Number));
        RebuildGraph();
    }

    /// <summary>Puts the graph back to normal after a pull request was highlighted.</summary>
    public void ClearPullRequestHighlight()
    {
        if (_prHighlight is null) return;
        _prHighlight = null;
        // Deselect its sidebar row too, so clicking the row again highlights it again.
        if (Sidebar.SelectedNode?.PullRequest is not null) Sidebar.SelectedNode = null;
        if (_state is not null) RebuildGraph();
    }

    /// <summary>Whether a graph row is one of the highlighted pull request's commits (or a folded row holding one).</summary>
    private bool IsInPullRequestHighlight(string sha) =>
        _prHighlight is { } h && (h.Own.Contains(sha) || h.Own.Any(s => _shownAs.TryGetValue(s, out var row) && row == sha));

    /// <summary>
    /// After the pull requests are listed again (the graph is rebuilt next): drop the highlight of one that closed,
    /// refresh its card.
    /// </summary>
    private void UpdatePullRequestHighlight()
    {
        if (_prHighlight is not { } h) return;
        _prHighlight = _pullRequests.Any(p => p.Number == h.Number) ? h with { Card = Sidebar.CardForPullRequest(h.Number) } : null;
    }

    /// <summary>Shows a review in its own window, or brings its window to the front when it's already open.</summary>
    private void OpenReview(ReviewSource source, string? ticket = null)
    {
        if (_state is null || _session is not { } session) return;
        if (_reviews.TryGetValue(source.MarksKey, out var open))
        {
            ReviewWindowRequested?.Invoke(open);
            _ = open.LoadAsync();
            return;
        }
        // The tab's session as it is when asked: a refresh replaces it while the window is open.
        var ctx = new ReviewContext(() => _session ?? session, _state.WorkingDirectory, Marks.Value, _settings, CheckoutPullRequestAsync, OpenTicketAsync, Avatars,
            AfterPullRequestMergedAsync);
        var vm = new PullRequestReviewViewModel(source, ctx) { Ticket = ticket };
        _reviews[source.MarksKey] = vm;
        vm.CloseRequested += () => _reviews.Remove(source.MarksKey);
        ReviewWindowRequested?.Invoke(vm);
        _ = vm.LoadAsync();
    }

    /// <summary>Reviews a branch against the branch it came off, before there's a pull request.</summary>
    private void ReviewBranch((string Head, string Base) pair)
    {
        if (_state is null) return;
        OpenReview(new BranchReviewSource(_state.MainWorkingDirectory, pair.Head, pair.Base), TicketInBranch(pair.Head));
    }

    /// <summary>Reviews a branch against a branch picked from a list.</summary>
    [RelayCommand]
    private async Task ReviewBranchAgainstAsync(BranchTarget target)
    {
        if (_state is null || Dialogs is null) return;
        var head = target.Name;
        var choices = _state.Refs
            .Where(r => r.Kind is RefKind.LocalBranch or RefKind.RemoteBranch && r.Name != head && r.ShortName != "HEAD")
            .OrderByDescending(r => BranchCategory.IsMainLine(r.ShortName))
            .ThenBy(r => r.Kind)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .Select(r => r.Name)
            .ToList();
        var nearest = await NearestBaseAsync(target);
        var field = FormField.Select("Compare with", choices, Math.Max(0, nearest is null ? 0 : choices.IndexOf(nearest)));
        var spec = new FormSpec($"Review {target.ShortName}",
            "Shows the changes on the branch since it split from the branch you pick, the way a pull request would.", "Review", [field]);
        if (!await Dialogs.ShowFormAsync(spec) || field.SelectedIndex < 0 || field.SelectedIndex >= choices.Count) return;
        OpenReview(new BranchReviewSource(_state.MainWorkingDirectory, head, choices[field.SelectedIndex]), TicketInBranch(target.ShortName));
    }

    /// <summary>
    /// The branch <paramref name="target"/> most likely came off: the closest main line (remote ones preferred, as
    /// that's what a pull request would target), else the default branch.
    /// </summary>
    private async Task<string?> NearestBaseAsync(BranchTarget target)
    {
        if (_state is not { } state) return null;
        var remote = target.RemoteName ?? "origin";
        var mainLines = state.Refs
            .Where(r => r.Kind is RefKind.LocalBranch or RefKind.RemoteBranch && BranchCategory.IsMainLine(r.ShortName) && r.ShortName != target.ShortName)
            .ToList();
        // One per line: the remote branch when there is one.
        var candidates = mainLines.GroupBy(r => r.ShortName)
            .Select(g => g.FirstOrDefault(r => r.Kind == RefKind.RemoteBranch && r.RemoteName == remote) ?? g.First())
            .Select(r => r.Name)
            .ToList();
        var preferred = state.DefaultBranch is { } d
            ? state.Refs.FirstOrDefault(r => r.Kind == RefKind.RemoteBranch && r.Name == $"{remote}/{d}")?.Name ?? d
            : null;
        if (preferred is not null && !candidates.Contains(preferred)) candidates.Add(preferred);
        try
        {
            return await BaseBranch.NearestAsync(state.WorkingDirectory, target.Name, candidates, preferred) ?? preferred;
        }
        catch (GitCommandException)
        {
            return preferred;
        }
    }

    /// <summary>Opens the branch's review against its nearest base straight away.</summary>
    [RelayCommand]
    private async Task ReviewBranchNearestAsync(BranchTarget target)
    {
        if (_state is null) return;
        if (await NearestBaseAsync(target) is not { } @base)
        {
            ShowError($"Couldn't find a branch {target.ShortName} came off. Use Review against… to pick one.");
            return;
        }
        ReviewBranch((target.Name, @base));
    }

    /// <summary>Reviews the commits picked in the graph (all their changes together).</summary>
    [RelayCommand]
    private void ReviewRange()
    {
        if (_state is null || Range is not { } picked) return;
        OpenReview(new CommitsReviewSource(_state.MainWorkingDirectory, picked.Range.Oldest.Sha, picked.Range.Newest.Sha, picked.Range.Commits.Count));
    }

    /// <summary>A review window was closed by the user.</summary>
    public void OnReviewWindowClosed(PullRequestReviewViewModel vm)
    {
        if (_reviews.TryGetValue(vm.ReviewKey, out var open) && open == vm) _reviews.Remove(vm.ReviewKey);
    }

    /// <summary>The repository went away (tab closed, another repository opened): close its review windows.</summary>
    private void CloseReviewWindows()
    {
        foreach (var vm in _reviews.Values.ToList()) vm.Close();
        _reviews.Clear();
    }

    /// <summary>Where a pull request's head is fetched to (outside refs/heads and refs/remotes, so it isn't listed as a branch).</summary>
    private static string PullRequestRef(int number) => PullRequestReviewViewModel.PullRequestRef(number);

    /// <summary>
    /// Checks the pull request out into a new worktree: its own branch when it's on this remote (so pushes update
    /// the pull request), otherwise a new local branch at its head.
    /// </summary>
    [RelayCommand]
    private async Task CheckoutPullRequestAsync(PullRequestSummary pr)
    {
        if (_prProvider is not { } provider || _state is null) return;
        var remote = provider.Host.RemoteName;
        var ok = await RunGitAsync($"Fetching #{pr.Number}…", () =>
        {
            var refspecs = new List<string> { $"+{provider.HeadRefSpec(pr.Number)}:{PullRequestRef(pr.Number)}" };
            if (!pr.IsCrossRepository) refspecs.Add($"+refs/heads/{pr.HeadRef}:refs/remotes/{remote}/{pr.HeadRef}");
            return GitActions.FetchRefsAsync(_state.WorkingDirectory, remote, [.. refspecs]);
        });
        if (!ok || _state is null) return;

        var existing = _worktrees.FirstOrDefault(w => w.Branch == pr.HeadRef);
        if (!pr.IsCrossRepository && existing is not null)
        {
            Banner = new Banner($"'{pr.HeadRef}' already has a worktree at {existing.Path}.", false, WorktreeOpenActions(existing));
            return;
        }
        if (!pr.IsCrossRepository && _state.Refs.Any(r => r.Kind == RefKind.LocalBranch && r.Name == pr.HeadRef))
            await CreateWorktreeFromAsync(WorktreeSource.LocalBranch, pr.HeadRef, null, pr.HeadRef);
        else if (!pr.IsCrossRepository)
            await CreateWorktreeFromAsync(WorktreeSource.RemoteBranch, pr.HeadRef, $"{remote}/{pr.HeadRef}", $"{remote}/{pr.HeadRef}");
        else
            await CreateWorktreeFromAsync(WorktreeSource.NewBranch, $"pr/{pr.Number}-{Slug(pr.HeadRef)}", PullRequestRef(pr.Number), $"pull request #{pr.Number}");
    }

    private static string Slug(string branch)
    {
        var name = branch.Contains('/') ? branch[(branch.LastIndexOf('/') + 1)..] : branch;
        var slug = new string(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-').ToArray()).Trim('-', '.');
        return slug.Length == 0 ? "branch" : slug;
    }

    [RelayCommand]
    private static void OpenUrl(string url) => UrlLauncher.Open(url);

    // ------------------------------------------------------------------ tickets

    /// <summary>Opens a ticket ("E4-2361") in Jira, asking for the Jira address the first time.</summary>
    [RelayCommand]
    private async Task OpenTicketAsync(string key)
    {
        if (_state is null) return;
        var site = _settings.ForRepository(_state.MainWorkingDirectory).JiraUrl ?? await AskJiraUrlAsync();
        if (site is not null) UrlLauncher.Open($"{site.TrimEnd('/')}/browse/{Uri.EscapeDataString(key)}");
    }

    [RelayCommand]
    private async Task SetJiraUrlAsync() => await AskJiraUrlAsync();

    /// <summary>Asks for the Jira site this repository's tickets live on and saves it; null when cancelled.</summary>
    private async Task<string?> AskJiraUrlAsync()
    {
        if (_state is null || Dialogs is null) return null;
        var repo = _settings.ForRepository(_state.MainWorkingDirectory);
        var field = new FormField(FormFieldKind.Text, "Jira address") { Text = repo.JiraUrl ?? "", Placeholder = "https://yourcompany.atlassian.net" };
        var spec = new FormSpec("Jira for this repository",
            "Ticket keys in pull request titles (like E4-2361) open in this Jira site.", "Save", [field],
            () => Uri.TryCreate(Normalise(field.Text), UriKind.Absolute, out var u) && u.Scheme is "https" or "http"
                ? null
                : "Enter the address of your Jira site, e.g. https://yourcompany.atlassian.net");
        if (!await Dialogs.ShowFormAsync(spec)) return null;
        repo.JiraUrl = Normalise(field.Text);
        _settings.Save();
        return repo.JiraUrl;

        // "yourcompany.atlassian.net" or a pasted ticket link both become the site's root address.
        static string Normalise(string text)
        {
            var t = text.Trim();
            if (t.Length > 0 && !t.Contains("://", StringComparison.Ordinal)) t = "https://" + t;
            var browse = t.IndexOf("/browse/", StringComparison.OrdinalIgnoreCase);
            return (browse >= 0 ? t[..browse] : t).TrimEnd('/');
        }
    }

    /// <summary>A pull request's menu (its sidebar row, the number on its branch's label in the graph).</summary>
    public IReadOnlyList<MenuAction> ActionsForPullRequest(PullRequestSummary pr) =>
    [
        new MenuAction("Open pull request", OpenPullRequestCommand, pr, Icon: MenuIcons.Open),
        new MenuAction(pr.IsDraft ? "Merge… (a draft can't be merged)" : PullRequestTriage.IsReadyToMerge(pr) ? "Merge… (ready)" : "Merge…",
            MergePullRequestCommand, pr, IsEnabled: !pr.IsDraft && _prProvider?.Capabilities.HasFlag(PrCapabilities.Merge) == true, Icon: MenuIcons.Merge),
        new MenuAction("Check out in new worktree…", CheckoutPullRequestCommand, pr, Icon: MenuIcons.Worktree),
        new MenuAction("Open on " + (_prHost?.Kind == HostKind.GitHub ? "GitHub" : "the web"), OpenUrlCommand, pr.Url, Icon: MenuIcons.Browser),
        MenuAction.Separator,
        new MenuAction("Copy link", CopyCommand, pr.Url, Icon: MenuIcons.Copy),
        new MenuAction("Copy branch name", CopyCommand, pr.HeadRef, Icon: MenuIcons.Copy),
        MenuAction.Separator,
        .. PictureActions(new PersonRef(pr.Author.DisplayName, Login: pr.Author.Login, AvatarUrl: pr.Author.AvatarUrl)),
        MenuAction.Separator,
        new MenuAction("Set Jira address…", SetJiraUrlCommand),
    ];
}
