using System.Diagnostics;
using Velopack;
using Velopack.Sources;

namespace TotalGit.App.Services;

/// <summary>
/// Updates the installed app from the GitHub Releases that CI publishes on every push to master.
/// Downloads in the background; the new version is applied on restart or when the app closes.
/// Does nothing for dev builds that weren't installed with Setup.exe.
/// </summary>
public sealed class UpdateService
{
    public const string RepositoryUrl = "https://github.com/paulepath/total-git";

    private readonly UpdateManager _manager = new(new GithubSource(RepositoryUrl, accessToken: null, prerelease: false));
    private VelopackAsset? _pending;
    private int _checking;

    /// <summary>Raised (on a background thread) with the new version once it has been downloaded.</summary>
    public event Action<string>? UpdateReady;

    public bool IsInstalled => _manager.IsInstalled;

    /// <summary>The installed version, or "dev" when running a local build.</summary>
    public string CurrentVersion => _manager.CurrentVersion?.ToString() ?? "dev";

    public bool HasPendingUpdate => _pending is not null;

    private static string AttemptFile => Path.Combine(AppSettings.DataDirectory, "update-attempt.txt");

    /// <summary>
    /// The version a restart was meant to install and didn't (something was using Total Git's folder); null when the
    /// last update went in, or none was tried. Read once, at start-up.
    /// </summary>
    public string? FailedVersion { get; } = ReadFailedAttempt();

    private static string? ReadFailedAttempt()
    {
        try
        {
            if (!File.Exists(AttemptFile)) return null;
            var tried = File.ReadAllText(AttemptFile).Trim();
            File.Delete(AttemptFile);
            var current = new UpdateManager(new GithubSource(RepositoryUrl, accessToken: null, prerelease: false)).CurrentVersion;
            // It was newer than what ran then: still running something else means it didn't go in.
            return current is not null && tried.Length > 0 && current.ToString() != tried ? tried : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void RecordAttempt(VelopackAsset pending)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.DataDirectory);
            File.WriteAllText(AttemptFile, pending.Version.ToString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine($"Couldn't note the update attempt: {ex.Message}");
        }
    }

    public async Task CheckAndDownloadAsync()
    {
        if (!IsInstalled || _pending is not null) return;
        if (Interlocked.Exchange(ref _checking, 1) == 1) return;
        try
        {
            var info = await _manager.CheckForUpdatesAsync();
            if (info is null) return;
            await _manager.DownloadUpdatesAsync(info);
            _pending = info.TargetFullRelease;
            UpdateReady?.Invoke(_pending.Version.ToString());
        }
        catch (Exception ex)
        {
            // Offline, rate-limited or a bad release: try again at the next check.
            Trace.WriteLine($"Update check failed: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _checking, 0);
        }
    }

    public void RestartToUpdate()
    {
        if (_pending is null) return;
        RecordAttempt(_pending);
        _manager.ApplyUpdatesAndRestart(_pending);
    }

    /// <summary>Applies a downloaded update after the app exits (without restarting it).</summary>
    public void ApplyOnExit()
    {
        if (_pending is null) return;
        RecordAttempt(_pending);
        _manager.WaitExitThenApplyUpdates(_pending, silent: true, restart: false);
    }
}
