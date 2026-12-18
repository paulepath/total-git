using CommunityToolkit.Mvvm.ComponentModel;
using TotalGit.App.Services;

namespace TotalGit.App.ViewModels;

// The badge on the VS Code and Visual Studio buttons: an older Total Git extension is installed, and this release's
// newer one is waiting in the button's menu. Nothing shows where the extension isn't installed at all.
public sealed partial class RepositoryViewModel
{
    private const string VsCodeTip = "Open this worktree in VS Code";
    private const string VisualStudioTip = "Open this worktree's solution (.sln/.slnx) in Visual Studio";

    [ObservableProperty]
    public partial bool VsCodeExtensionUpdateReady { get; set; }

    [ObservableProperty]
    public partial bool VisualStudioExtensionUpdateReady { get; set; }

    [ObservableProperty]
    public partial string VsCodeButtonTip { get; set; } = VsCodeTip;

    [ObservableProperty]
    public partial string VisualStudioButtonTip { get; set; } = VisualStudioTip;

    private DateTime _extensionsCheckedAt = DateTime.MinValue;

    /// <summary>
    /// Reads which extension versions are installed, off the UI thread (Visual Studio's means reading its extension
    /// manifests), at most every 20 seconds unless <paramref name="force"/>.
    /// </summary>
    public async Task RefreshExtensionUpdatesAsync(bool force = false)
    {
        if (!VsCodeExtension.IsBundled && !VisualStudioExtension.IsBundled) return;
        if (!force && DateTime.UtcNow - _extensionsCheckedAt < TimeSpan.FromSeconds(20)) return;
        _extensionsCheckedAt = DateTime.UtcNow;
        try
        {
            var (code, vs) = await Task.Run(() => (
                VsCodeExtension.IsBundled ? VsCodeExtension.InstalledVersion() : null,
                VisualStudioExtension.IsBundled ? VisualStudioExtension.InstalledVersion() : null));
            if (!_installingExtension) ShowVsCodeExtension(code);
            ShowVisualStudioExtension(vs);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unreadable now: keep what was shown.
        }
    }

    private static bool UpdateReady(Version? installed, Version bundled) => installed is not null && installed < bundled;

    private static string ButtonTip(string tip, Version? installed, Version bundled) => UpdateReady(installed, bundled)
        ? $"{tip}\nA newer Total Git extension is ready ({installed} → {bundled}): it's in the menu on the arrow."
        : tip;

    private void ShowVsCodeExtension(Version? installed)
    {
        var bundled = VsCodeExtension.BundledVersion;
        (VsCodeExtensionText, CanInstallVsCodeExtension) = installed switch
        {
            null => ("Install the Total Git extension for VS Code", true),
            _ when installed < bundled => ($"Update the Total Git extension ({installed} → {bundled})", true),
            _ => ($"Total Git extension {installed} is installed", false),
        };
        VsCodeExtensionUpdateReady = OffersVsCodeExtension && UpdateReady(installed, bundled);
        VsCodeButtonTip = OffersVsCodeExtension ? ButtonTip(VsCodeTip, installed, bundled) : VsCodeTip;
    }

    private void ShowVisualStudioExtension(Version? installed)
    {
        var bundled = VisualStudioExtension.BundledVersion;
        (VisualStudioExtensionText, CanInstallVisualStudioExtension) = installed switch
        {
            null => ("Install the Total Git extension for Visual Studio", true),
            _ when installed < bundled => ($"Update the Total Git extension for Visual Studio ({installed} → {bundled})", true),
            _ => ($"Total Git extension {installed} is installed in Visual Studio", false),
        };
        VisualStudioExtensionUpdateReady = OffersVisualStudioExtension && UpdateReady(installed, bundled);
        VisualStudioButtonTip = OffersVisualStudioExtension ? ButtonTip(VisualStudioTip, installed, bundled) : VisualStudioTip;
    }
}
