using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using TotalGit.App.Services;
using TotalGit.App.ViewModels;

namespace TotalGit.App.Views;

public partial class MainWindow : Window, IDialogService
{
    private ShellViewModel? _shell;

    public MainWindow()
    {
        InitializeComponent();
        // Our own title row (with a larger icon) only on Windows: macOS puts its window buttons top-left and
        // Linux window managers vary, so there the system title bar stays.
        if (OperatingSystem.IsWindows())
        {
            ExtendClientAreaToDecorationsHint = true;
            Opened += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(HideDrawnTitle, Avalonia.Threading.DispatcherPriority.Loaded);
        }
        else
        {
            TitleRow.IsVisible = false;
        }

        // Right-click on a tab: its colour and icon, copy or reveal its folder, close it or the others.
        TabStrip.ContextRequested += (_, e) =>
        {
            if (_shell is null || (e.Source as Control)?.DataContext is not RepositoryViewModel tab) return;
            RepositoryView.ShowMenu(TabStrip, _shell.ActionsForTab(tab));
            e.Handled = true;
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.F && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Alt))
            {
                ActiveView()?.FocusFilter();
                e.Handled = true;
            }
            // Escape closes the diff. Not a key binding: those run before the focused control, and the diff view
            // uses Escape first to clear a text selection.
            else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && _shell?.SelectedTab is { } tab)
            {
                tab.CloseDiffCommand.Execute(null);
                e.Handled = true;
            }
        };

        // The mouse's back button leaves the diff (or merge tool), like Escape and a browser's Back. Tunnel, so the
        // diff view and lists under the pointer don't take the press first.
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.XButton1Pressed
                && _shell?.SelectedTab is { } tab && (tab.HasDiff || tab.MergeTool is not null))
            {
                tab.CloseDiffCommand.Execute(null);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);

        // Zoom: Ctrl + wheel and Ctrl +/-/0. Tunnel handlers run before the graph, diff and text boxes see the input.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return;
            switch (e.Key)
            {
                case Key.OemPlus or Key.Add:
                    Zoom.ZoomIn();
                    break;
                case Key.OemMinus or Key.Subtract:
                    Zoom.ZoomOut();
                    break;
                case Key.D0 or Key.NumPad0:
                    Zoom.Reset();
                    break;
                default:
                    return;
            }
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.Delta.Y == 0) return;
            if (e.Delta.Y > 0) Zoom.ZoomIn();
            else Zoom.ZoomOut();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        Zoom.Changed += () => ApplyZoom(showIndicator: true);
        _zoomIndicatorTimer.Tick += (_, _) =>
        {
            _zoomIndicatorTimer.Stop();
            ZoomIndicator.IsVisible = false;
        };

        // Other worktrees aren't watched: check them when coming back to the app (e.g. after editing in VS Code).
        // Pull requests change on the host: refresh the list too, at most once a minute.
        Activated += (_, _) =>
        {
            RepositoryViewModel.AppIsActive = true;
            _shell?.Notifier?.OnWindowActivated();
            if (_shell?.SelectedTab is not { } tab) return;
            _ = tab.RefreshOtherWorktreesAsync();
            _ = tab.RefreshPullRequestsAsync(TimeSpan.FromMinutes(1));
            _ = tab.RefreshWorkflowsAsync();
            _ = tab.RefreshExtensionUpdatesAsync();
        };
        // In the background, running workflows are checked once a minute instead of every 15 seconds.
        Deactivated += (_, _) => RepositoryViewModel.AppIsActive = false;

        // Middle-click closes a tab, as in browsers.
        TabStrip.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Middle
                && (e.Source as Control)?.DataContext is RepositoryViewModel tab)
            {
                _shell?.CloseTabCommand.Execute(tab);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>
    /// The window extends into the title bar so it can show a larger app icon (see the title row in
    /// MainWindow.axaml). Avalonia still draws its own title text there, and a full-screen button;
    /// they live outside the styled tree, so hide them here.
    /// </summary>
    private void HideDrawnTitle()
    {
        Visual root = this;
        while (root.GetVisualParent() is { } parent) root = parent;
        foreach (var control in root.GetVisualDescendants().OfType<Control>())
        {
            if (control.Name is "PART_TitleTextPanel" or "PART_FullScreenButton" or "PART_PopoverFullScreenButton")
                control.IsVisible = false;
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_shell is not null) _shell.PropertyChanging -= OnShellPropertyChanging;
        if (_shell is not null) _shell.PropertyChanged -= OnShellPropertyChanged;
        if (_shell?.Notifier is { } old) old.Notified -= FlashTaskbar;
        _shell = DataContext as ShellViewModel;
        if (_shell is null) return;
        if (_shell.Notifier is { } notifier) notifier.Notified += FlashTaskbar;

        _shell.Dialogs = this;
        PeoplePicturesButton.Click += async (_, _) =>
            await Zoomed(new PeoplePicturesDialog { DataContext = new PeoplePicturesViewModel(_shell.Avatars) }).ShowDialog(this);
        if (!IsVisible) RestorePlacement(_shell.Settings);
        Zoom.Initialize(_shell.Settings);
        ApplyZoom(showIndicator: false);
        _shell.PropertyChanging += OnShellPropertyChanging;
        _shell.PropertyChanged += OnShellPropertyChanged;
    }

    // Pane and column widths are shared: carry them from the tab being left to the tab being shown.
    private void OnShellPropertyChanging(object? sender, System.ComponentModel.PropertyChangingEventArgs e)
    {
        if (e.PropertyName == nameof(ShellViewModel.SelectedTab) && _shell is not null)
            ActiveView()?.SaveLayout(_shell.Settings);
    }

    private void OnShellPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellViewModel.SelectedTab) && _shell is not null)
            ActiveView()?.ApplyLayout(_shell.Settings);
    }

    private readonly Avalonia.Threading.DispatcherTimer _zoomIndicatorTimer = new() { Interval = TimeSpan.FromSeconds(1.2) };

    /// <summary>Scales the window content and tooltips to <see cref="Zoom.Level"/>.</summary>
    private void ApplyZoom(bool showIndicator)
    {
        var z = Zoom.Level;
        ZoomHost.LayoutTransform = Math.Abs(z - 1) < 0.001 ? null : new ScaleTransform(z, z);
        // Tooltips are popups outside the scaled content; only they use this theme resource.
        if (Application.Current is { } app) app.Resources["ToolTipContentThemeFontSize"] = 12 * z;

        if (!showIndicator) return;
        ZoomText.Text = $"{Math.Round(z * 100)}%";
        ZoomIndicator.IsVisible = true;
        _zoomIndicatorTimer.Stop();
        _zoomIndicatorTimer.Start();
    }

    /// <summary>Dialogs are separate windows: scale their content (and fixed sizes) to the current zoom.</summary>
    internal static T Zoomed<T>(T dialog) where T : Window
    {
        var z = Zoom.Level;
        if (Math.Abs(z - 1) < 0.001 || dialog.Content is not Control content) return dialog;
        // Detach first: a control can only have one parent.
        dialog.Content = null;
        dialog.Content = new LayoutTransformControl { LayoutTransform = new ScaleTransform(z, z), Child = content };
        if (!double.IsNaN(dialog.Width)) dialog.Width *= z;
        if (!double.IsNaN(dialog.Height)) dialog.Height *= z;
        dialog.MinWidth *= z;
        dialog.MinHeight *= z;
        return dialog;
    }

    private RepositoryView? ActiveView() => _shell?.SelectedTab is { } tab
        ? TabViews.GetVisualDescendants().OfType<RepositoryView>().FirstOrDefault(v => v.DataContext == tab)
        : null;

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_shell is not null)
        {
            ActiveView()?.SaveLayout(_shell.Settings);
            StorePlacement(_shell.Settings);
            _shell.Settings.Save();
        }
        base.OnClosing(e);
    }

    // ------------------------------------------------------------------ remembered size and place

    // The size and place it goes back to from maximised (Bounds while maximised are the screen's).
    private PixelPoint _normalPosition;
    private Size _normalSize;
    private bool _maximized;
    private bool _placementKnown;
    private readonly Avalonia.Threading.DispatcherTimer _placementSaveTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    /// <summary>Opens where it was last time, unless that's no longer on a screen (a monitor unplugged).</summary>
    private void RestorePlacement(AppSettings s)
    {
        Opened += (_, _) =>
        {
            NotePlacement();
            PositionChanged += (_, _) => NotePlacement();
        };
        // Saved soon after a move or resize too, not only on closing: an update's restart doesn't close the window.
        _placementSaveTimer.Tick += (_, _) =>
        {
            _placementSaveTimer.Stop();
            if (_shell is null) return;
            StorePlacement(_shell.Settings);
            _shell.Settings.Save();
        };

        if (s.MainWindowPlacement is not { } p
            || Screens.All.FirstOrDefault(sc => sc.WorkingArea.Contains(new PixelPoint(p.X + 60, p.Y + 15))) is not { } screen)
            return;
        var area = screen.WorkingArea;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = Math.Min(p.Width, area.Width / screen.Scaling);
        Height = Math.Min(p.Height, area.Height / screen.Scaling);
        Position = new PixelPoint(p.X, p.Y);
        // Opening maximised, the size and place to go back to are only these.
        (_normalPosition, _normalSize, _placementKnown) = (Position, new Size(Width, Height), true);
        if (p.Maximized) WindowState = WindowState.Maximized;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ClientSizeProperty || change.Property == WindowStateProperty) NotePlacement();
    }

    /// <summary>
    /// Notes the window's size and place once things settle: maximising moves and resizes it before the state says
    /// maximised, and that size isn't the one to keep.
    /// </summary>
    private void NotePlacement()
    {
        if (!IsVisible) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (WindowState == WindowState.Minimized) return;
            _maximized = WindowState is WindowState.Maximized or WindowState.FullScreen;
            if (WindowState == WindowState.Normal)
            {
                _normalPosition = Position;
                _normalSize = ClientSize;
                _placementKnown = true;
            }
            _placementSaveTimer.Stop();
            _placementSaveTimer.Start();
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private void StorePlacement(AppSettings s)
    {
        if (!_placementKnown) return;
        s.MainWindowPlacement = new WindowPlacement(_normalPosition.X, _normalPosition.Y, _normalSize.Width, _normalSize.Height, _maximized);
    }

    /// <summary>Restores the window if minimised and brings it to the front (when Total Git is started again).</summary>
    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = _maximized ? WindowState.Maximized : WindowState.Normal;
        Activate();
        // Activate alone may only flash the taskbar; the second start allowed this process to take the foreground.
        if (OperatingSystem.IsWindows() && TryGetPlatformHandle()?.Handle is { } handle) SetForegroundWindow(handle);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    /// <summary>Flashes the taskbar button until the window is brought to the front (when it isn't already).</summary>
    public void FlashTaskbar()
    {
        if (IsActive || !OperatingSystem.IsWindows() || TryGetPlatformHandle()?.Handle is not { } handle) return;
        var info = new FlashInfo
        {
            Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<FlashInfo>(),
            Window = handle,
            Flags = FlashTray | FlashUntilForeground,
        };
        FlashWindowEx(ref info);
    }

    private const uint FlashTray = 0x2;
    private const uint FlashUntilForeground = 0xC;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    // ------------------------------------------------------------------ IDialogService

    public async Task<string?> PickFolderAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Open git repository",
            AllowMultiple = false,
        });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    public Task<bool> ConfirmAsync(string title, string message, IReadOnlyList<string>? details = null, string confirmText = "OK") =>
        Zoomed(new ConfirmDialog(title, message, details, confirmText)).ShowDialog<bool>(this);

    public Task<int?> ChooseAsync(string title, string message, IReadOnlyList<string>? details, IReadOnlyList<DialogChoice> choices) =>
        Zoomed(new ChoiceDialog(title, message, details, choices)).ShowDialog<int?>(this);

    public Task<bool> ShowCreateWorktreeAsync(CreateWorktreeViewModel viewModel) =>
        Zoomed(new CreateWorktreeDialog { DataContext = viewModel }).ShowDialog<bool>(this);

    public Task<bool> ShowFormAsync(FormSpec spec) => Zoomed(new FormDialog(spec)).ShowDialog<bool>(this);

    public Task<bool> ShowInteractiveRebaseAsync(InteractiveRebaseViewModel viewModel) =>
        Zoomed(new InteractiveRebaseDialog { DataContext = viewModel }).ShowDialog<bool>(this);

    public Task<bool> ShowAddIgnoreAsync(AddIgnoreViewModel viewModel) =>
        Zoomed(new AddIgnoreDialog { DataContext = viewModel }).ShowDialog<bool>(this);

    public Task<bool> ShowBranchCleanupAsync(BranchCleanupViewModel viewModel) =>
        Zoomed(new BranchCleanupDialog { DataContext = viewModel }).ShowDialog<bool>(this);

    public Task<bool> ShowTagCleanupAsync(TagCleanupViewModel viewModel) =>
        Zoomed(new TagCleanupDialog { DataContext = viewModel }).ShowDialog<bool>(this);

    public Task<bool> ShowRebaseCommitsAsync(RebaseCommitsViewModel viewModel) =>
        Zoomed(new RebaseCommitsDialog { DataContext = viewModel }).ShowDialog<bool>(this);

    public Task<bool> ShowTabStyleAsync(TabStyleViewModel viewModel) =>
        Zoomed(new TabStyleDialog { DataContext = viewModel }).ShowDialog<bool>(this);

    public Task<bool> ShowPersonPictureAsync(PersonPictureViewModel viewModel) =>
        Zoomed(new PersonPictureDialog { DataContext = viewModel }).ShowDialog<bool>(this);

    public Task<bool> ShowBranchRulesAsync(BranchRulesViewModel viewModel) =>
        Zoomed(new BranchRulesDialog { DataContext = viewModel }).ShowDialog<bool>(this);

    public async Task CopyToClipboardAsync(string text)
    {
        if (Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
    }

    public async Task RevealFolderAsync(string path)
    {
        if (Directory.Exists(path)) await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(path));
    }
}
