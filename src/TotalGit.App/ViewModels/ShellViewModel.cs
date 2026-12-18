using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TotalGit.App.Services;
using TotalGit.Core.Avatars;
using TotalGit.Core.Git;
using TotalGit.Core.Hosting;
using TotalGit.Core.Worktrees;

namespace TotalGit.App.ViewModels;

/// <summary>The window: repository tabs (restored on start-up) and app-wide state such as updates.</summary>
public partial class ShellViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly AvatarCache _avatars;

    /// <summary>Avatars shared by every tab, with the pictures chosen for people.</summary>
    public AvatarCache Avatars => _avatars;
    private readonly UpdateService? _updates;
    private readonly IPullRequestProviderFactory? _pullRequests;
    private readonly IWorkflowProviderFactory? _workflows;
    private DispatcherTimer? _updateTimer;
    private bool _restoring;

    public ShellViewModel(AvatarService avatars, AppSettings settings, UpdateService? updates = null,
        IPullRequestProviderFactory? pullRequests = null,
        IWorkflowProviderFactory? workflows = null)
    {
        _settings = settings;
        _avatars = new AvatarCache(avatars);
        _updates = updates;
        _pullRequests = pullRequests;
        _workflows = workflows;
        AppVersion = updates?.CurrentVersion ?? "dev";
        Palette.Changed += OnPaletteChanged;
        StartUpdateChecks();
        if (pullRequests is IPullRequestInboxSource inboxes) Notifier = new PullRequestNotifier(inboxes, settings);
    }

    public ObservableCollection<RepositoryViewModel> Tabs { get; } = [];
    public AppSettings Settings => _settings;
    public string AppVersion { get; }

    /// <summary>Set by the view; passed on to every tab.</summary>
    public IDialogService? Dialogs
    {
        get;
        set
        {
            field = value;
            foreach (var tab in Tabs) tab.Dialogs = value;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    public partial RepositoryViewModel? SelectedTab { get; set; }

    public string WindowTitle => $"Total Git {AppVersion} - {SelectedTab?.TabTitle ?? "No repository"}";

    /// <summary>Version of a downloaded update waiting for a restart.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate))]
    public partial string? UpdateVersion { get; set; }

    public bool HasUpdate => UpdateVersion is not null;

    partial void OnSelectedTabChanged(RepositoryViewModel? oldValue, RepositoryViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsSelected = false;
        if (newValue is not null)
        {
            newValue.IsSelected = true;
            newValue.EnsureLoaded();
            _ = newValue.RefreshExtensionUpdatesAsync();
        }
        SaveTabs();
    }

    // ------------------------------------------------------------------ tabs

    /// <summary>Reopens the tabs from last time, then opens <paramref name="startPath"/> (a command-line argument) if given.</summary>
    public void RestoreTabs(string? startPath)
    {
        _restoring = true;
        var paths = _settings.OpenTabs ?? (_settings.LastRepository is { } last ? [last] : []);
        foreach (var path in paths.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
            AddTab(NewTabViewModel(path));
        if (Tabs.Count == 0) AddTab(NewTabViewModel());

        var index = Math.Clamp(_settings.SelectedTab, 0, Tabs.Count - 1);
        _restoring = false;
        SelectedTab = Tabs[index];

        if (!string.IsNullOrEmpty(startPath) && Directory.Exists(startPath)) _ = OpenPathAsync(startPath);
    }

    /// <summary>Shows <paramref name="path"/>: switches to its tab if open, else uses an empty tab or adds one.</summary>
    public async Task OpenPathAsync(string path)
    {
        var existing = Tabs.FirstOrDefault(t => t.TabPath is { } p && WorktreeService.SamePath(p, path));
        if (existing is not null)
        {
            SelectedTab = existing;
            return;
        }

        var tab = SelectedTab is { IsEmptyTab: true } empty ? empty : AddTab(NewTabViewModel());
        SelectedTab = tab;
        await tab.LoadAsync(path);
    }

    [RelayCommand]
    private async Task OpenRepositoryAsync()
    {
        if (Dialogs is null) return;
        var path = await Dialogs.PickFolderAsync();
        if (path is not null) await OpenPathAsync(path);
    }

    private RepositoryViewModel NewTabViewModel(string? path = null) =>
        new(_avatars, _settings, path)
        {
            PullRequestProviders = _pullRequests,
            WorkflowProviders = _workflows,
            AccountSwitcher = _pullRequests as IHostAccountSwitcher,
        };

    [RelayCommand]
    private void NewTab() => SelectedTab = AddTab(NewTabViewModel());

    [RelayCommand]
    private void CloseTab(RepositoryViewModel? tab)
    {
        tab ??= SelectedTab;
        if (tab is null) return;

        var index = Tabs.IndexOf(tab);
        if (index < 0) return;
        if (Tabs.Count == 1)
        {
            // Keep one tab: closing the last one leaves an empty "New tab".
            AddTab(NewTabViewModel());
        }

        var wasSelected = tab == SelectedTab;
        Tabs.RemoveAt(index);
        tab.PropertyChanged -= OnTabPropertyChanged;
        tab.Loaded -= SaveTabs;
        tab.Dispose();
        if (wasSelected) SelectedTab = Tabs[Math.Min(index, Tabs.Count - 1)];
        SaveTabs();
    }

    [RelayCommand]
    private void CloseOtherTabs(RepositoryViewModel? keep)
    {
        keep ??= SelectedTab;
        if (keep is null) return;
        foreach (var tab in Tabs.Where(t => t != keep).ToList()) CloseTab(tab);
        SelectedTab = keep;
    }

    /// <summary>Right-click on a tab.</summary>
    public IReadOnlyList<MenuAction> ActionsForTab(RepositoryViewModel tab)
    {
        var actions = new List<MenuAction>();
        if (tab.TabPath is { } path)
        {
            actions.Add(new MenuAction("Rename tab…", tab.RenameTabCommand));
            actions.Add(new MenuAction("Colour and icon…", tab.EditTabStyleCommand));
            actions.Add(MenuAction.Separator);
            actions.Add(new MenuAction("Copy path", tab.CopyCommand, path, Icon: MenuIcons.Copy));
            actions.Add(new MenuAction("Reveal in Explorer", tab.RevealCommand, path, Icon: MenuIcons.Folder));
            actions.Add(MenuAction.Separator);
        }
        actions.Add(new MenuAction("Close tab", CloseTabCommand, tab, Icon: MenuIcons.Delete));
        actions.Add(new MenuAction("Close other tabs", CloseOtherTabsCommand, tab, IsEnabled: Tabs.Count > 1));
        return actions;
    }

    [RelayCommand]
    private void NextTab() => MoveSelection(1);

    [RelayCommand]
    private void PreviousTab() => MoveSelection(-1);

    private void MoveSelection(int delta)
    {
        if (Tabs.Count < 2 || SelectedTab is null) return;
        var index = (Tabs.IndexOf(SelectedTab) + delta + Tabs.Count) % Tabs.Count;
        SelectedTab = Tabs[index];
    }

    private RepositoryViewModel AddTab(RepositoryViewModel tab)
    {
        tab.Dialogs = Dialogs;
        tab.OpenRepositoryHandler = OpenRepositoryAsync;
        tab.OpenInTabHandler = OpenPathAsync;
        tab.PropertyChanged += OnTabPropertyChanged;
        tab.Loaded += SaveTabs;
        Tabs.Add(tab);
        return tab;
    }

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender == SelectedTab && e.PropertyName == nameof(RepositoryViewModel.TabTitle))
            OnPropertyChanged(nameof(WindowTitle));

        // The diff mode is a single app-wide preference.
        if (e.PropertyName == nameof(RepositoryViewModel.DiffMode) && sender is RepositoryViewModel source)
        {
            foreach (var tab in Tabs.Where(t => t != source)) tab.DiffMode = source.DiffMode;
        }
        // So is showing whole files.
        if (e.PropertyName == nameof(RepositoryViewModel.WholeFileDiff) && sender is RepositoryViewModel changed)
        {
            foreach (var tab in Tabs.Where(t => t != changed)) tab.WholeFileDiff = changed.WholeFileDiff;
        }
    }

    private void SaveTabs()
    {
        if (_restoring) return;
        _settings.OpenTabs = Tabs.Select(t => t.TabPath).OfType<string>().ToList();
        var selected = SelectedTab?.TabPath;
        _settings.SelectedTab = selected is null ? 0 : Math.Max(0, _settings.OpenTabs.FindIndex(p => p == selected));
        _settings.Save();
    }

    // ------------------------------------------------------------------ updates

    private void StartUpdateChecks()
    {
        if (_updates is not { IsInstalled: true } updates) return;
        updates.UpdateReady += version => Dispatcher.UIThread.Post(() =>
        {
            UpdateVersion = version;
            SelectedTab?.ShowBanner(updates.FailedVersion == version
                ? new Banner($"Total Git {version} couldn't be installed: another program was using Total Git's folder, often "
                             + "Visual Studio's extension installer still waiting for Visual Studio to close. Finish or close it, then try again.",
                    true, [new MenuAction("Try again", RestartToUpdateCommand)])
                : new Banner($"Total Git {version} is ready.", false, [new MenuAction("Restart to update", RestartToUpdateCommand)]));
        });

        // First check shortly after start-up, then every half hour. Checks ask GitHub's API without a token, which
        // allows 60 requests an hour per IP address (shared by everyone in an office).
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _updateTimer.Tick += (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromMinutes(30);
            _ = updates.CheckAndDownloadAsync();
        };
        _updateTimer.Start();
    }

    [RelayCommand]
    private void RestartToUpdate() => _updates?.RestartToUpdate();

    // ------------------------------------------------------------------ pull request notifications

    /// <summary>Watches the user's pull requests for news; null without GitHub.</summary>
    public PullRequestNotifier? Notifier { get; }

    public bool HasNotifier => Notifier is not null;

    /// <summary>
    /// Opens a pull request a notification was about: in its review window when a clone of its repository is open in a
    /// tab or was opened before, else on GitHub in the browser.
    /// </summary>
    public async Task OpenPullRequestAsync(string url)
    {
        if (PullRequestNotifications.ParseUrl(url) is not { } pr)
        {
            UrlLauncher.Open(url);
            return;
        }
        if (await FindCloneAsync(pr.Repository) is { } path)
        {
            await OpenPathAsync(path);
            if (SelectedTab is { } tab && await tab.WhenLoadedAsync(TimeSpan.FromSeconds(30)) && await tab.OpenPullRequestByNumberAsync(pr.Number))
                return;
        }
        UrlLauncher.Open(url);
    }

    /// <summary>A tab, or else a repository opened before, whose origin is <paramref name="repository"/> (<c>owner/name</c>) on GitHub.</summary>
    private async Task<string?> FindCloneAsync(string repository)
    {
        bool Same(string? r) => string.Equals(r, repository, StringComparison.OrdinalIgnoreCase);
        if (Tabs.FirstOrDefault(t => Same(t.PullRequestRepository)) is { TabPath: { } loaded }) return loaded;
        // Tabs not loaded yet, then recent repositories: ask git where their origin is.
        var candidates = Tabs.Select(t => t.TabPath).OfType<string>()
            .Concat(_settings.Recent().Select(r => r.Path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(Directory.Exists);
        foreach (var path in candidates)
        {
            var origin = await GitCli.RunAsync(path, ["config", "--get", "remote.origin.url"], throwOnError: false);
            if (origin.ExitCode == 0 && RemoteHostParser.Parse(origin.StdOut.Trim()) is { } host && Same($"{host.Owner}/{host.Repo}")) return path;
        }
        return null;
    }

    /// <summary>Opens a GitHub issue with Total Git's version and recent log, for a problem with no error on screen.</summary>
    [RelayCommand]
    private Task ReportProblemAsync() => ErrorReporter.OpenIssueAsync(null);

    // ------------------------------------------------------------------ theme

    public bool IsDarkTheme => _settings.Theme is not ("Light" or "System");
    public bool IsLightTheme => _settings.Theme == "Light";
    public bool IsSystemTheme => _settings.Theme == "System";

    /// <summary>Whether the app is showing light now (also when following Windows).</summary>
    public bool ShowsLight => Palette.IsLight;
    public string ThemeToolTip => (ShowsLight ? "Switch to dark" : "Switch to light") +
                                  (IsSystemTheme ? " (now following Windows)" : "") + ". Right-click to follow Windows.";

    /// <summary>Switches between dark and light; when following Windows, to the opposite of what Windows shows.</summary>
    [RelayCommand]
    private void ToggleTheme() => SetTheme(ShowsLight ? "Dark" : "Light");

    /// <summary>"Dark", "Light" or "System" (follow Windows); applies at once and is remembered.</summary>
    [RelayCommand]
    private void SetTheme(string choice)
    {
        _settings.Theme = choice;
        _settings.Save();
        App.SetTheme(choice);
        OnPropertyChanged(nameof(IsDarkTheme));
        OnPropertyChanged(nameof(IsLightTheme));
        OnPropertyChanged(nameof(IsSystemTheme));
        OnPaletteChanged();
    }

    // Also when Windows switches while following it.
    private void OnPaletteChanged()
    {
        OnPropertyChanged(nameof(ShowsLight));
        OnPropertyChanged(nameof(ThemeToolTip));
    }
}
