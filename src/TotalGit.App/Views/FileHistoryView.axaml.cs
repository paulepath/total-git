using Avalonia.Controls;
using Avalonia.VisualTree;
using TotalGit.App.ViewModels;

namespace TotalGit.App.Views;

public partial class FileHistoryView : UserControl
{
    public FileHistoryView()
    {
        InitializeComponent();
        List.DoubleTapped += (_, e) =>
        {
            // Not when the double click was on a row's tick box.
            if (e.Source is Control c && c.FindAncestorOfType<CheckBox>(includeSelf: true) is not null) return;
            if (ItemAt(e.Source) is { } item) GoToCommitRequested?.Invoke(item);
        };
        List.ContextRequested += (_, e) =>
        {
            if (ItemAt(e.Source) is not { } item || e.Source is not Control row) return;
            ItemContextRequested?.Invoke(item, row);
            e.Handled = true;
        };
    }

    private static FileHistoryItem? ItemAt(object? source) =>
        (source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as FileHistoryItem;

    /// <summary>A row was double-clicked: show that commit in the graph.</summary>
    public event Action<FileHistoryItem>? GoToCommitRequested;

    public event Action<FileHistoryItem, Control>? ItemContextRequested;
}
