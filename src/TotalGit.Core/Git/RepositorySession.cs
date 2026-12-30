using LibGit2Sharp;

namespace TotalGit.Core.Git;

/// <summary>
/// A read-only view of one worktree of a repository, kept open so history can be paged and
/// details loaded on demand. All members are thread-safe (LibGit2Sharp itself is not).
/// Write operations go through <see cref="GitActions"/> instead.
/// </summary>
public sealed class RepositorySession : IDisposable
{
    public const int PageSize = 2000;

    private readonly Repository _repo;

    // LibGit2Sharp doesn't load the repository's config file when opened from a linked worktree's git
    // dir (only system/global), so branch tracking config is read from the shared file directly.
    private readonly Configuration? _sharedConfig;
    private readonly Lock _lock = new();
    private bool _disposed;
    private IEnumerator<Commit>? _history;
    private bool _hasMore = true;
    // The last few tree diffs, newest first: a review compares base, marked and head commits in turn.
    private readonly List<(string Key, Patch Patch)> _patches = [];
    private const int PatchCacheSize = 4;

    static RepositorySession()
    {
        // libgit2 refuses repos declaring config extensions it doesn't know. These only change how
        // worktree metadata is stored, which a read-only history viewer never touches.
        GlobalSettings.SetExtensions([.. GlobalSettings.GetExtensions(), "relativeworktrees"]);
    }

    private RepositorySession(Repository repo)
    {
        _repo = repo;
        GitDirectory = Path.TrimEndingDirectorySeparator(repo.Info.Path);
        WorkingDirectory = Path.TrimEndingDirectorySeparator(repo.Info.WorkingDirectory ?? repo.Info.Path);

        var commonDirFile = Path.Combine(GitDirectory, "commondir");
        IsLinkedWorktree = File.Exists(commonDirFile);
        CommonGitDirectory = IsLinkedWorktree
            ? Path.GetFullPath(Path.Combine(GitDirectory, File.ReadAllText(commonDirFile).Trim()))
            : GitDirectory;
        CommonGitDirectory = Path.TrimEndingDirectorySeparator(CommonGitDirectory);

        MainWorkingDirectory = Path.GetFileName(CommonGitDirectory) == ".git"
            ? Path.GetDirectoryName(CommonGitDirectory)!
            : CommonGitDirectory;

        var sharedConfig = Path.Combine(CommonGitDirectory, "config");
        if (IsLinkedWorktree && File.Exists(sharedConfig))
        {
            _sharedConfig = Configuration.BuildFrom(sharedConfig);
            // Status, diffs and remotes need the repository's settings too (core.filemode, autocrlf, remotes…).
            // LibGit2Sharp swaps its own config into the repository the first time Config is read, so make that
            // happen now and add the file to the config that stays.
            _ = repo.Config;
            LinkedWorktreeConfig.Add(repo, sharedConfig);
        }
    }

    public string WorkingDirectory { get; }
    public string MainWorkingDirectory { get; }
    public string GitDirectory { get; }
    public string CommonGitDirectory { get; }
    public bool IsLinkedWorktree { get; }

    public bool HasMoreHistory
    {
        get { using (Use()) return _hasMore; }
    }

    /// <summary>Opens the repository (or worktree) containing <paramref name="path"/>.</summary>
    public static RepositorySession Open(string path)
    {
        var gitDir = Repository.Discover(path)
            ?? throw new RepositoryOpenException($"'{path}' is not inside a git repository.");
        try
        {
            return new RepositorySession(new Repository(gitDir));
        }
        catch (LibGit2SharpException ex)
        {
            throw new RepositoryOpenException($"Unable to open repository: {ex.Message}", ex);
        }
    }

    public RepositoryState LoadState()
    {
        using (Use())
        {
            var info = _repo.Info;
            var current = info.IsHeadDetached || info.IsHeadUnborn ? null : _repo.Head.FriendlyName;
            return new RepositoryState(
                WorkingDirectory,
                MainWorkingDirectory,
                Path.GetFileName(MainWorkingDirectory),
                IsLinkedWorktree,
                current,
                _repo.Head.Tip?.Sha,
                (_sharedConfig ?? _repo.Config).Get<string>("remote.origin.url")?.Value ?? _repo.Network.Remotes["origin"]?.Url,
                ReadRefs(),
                ReadStashes(),
                ReadOperation(info.CurrentOperation),
                ReadRebaseProgress()) {
                DefaultBranch = ReadDefaultBranch(),
                UserEmail = _repo.Config.Get<string>("user.email")?.Value,
                UnbornBranch = info.IsHeadUnborn ? _repo.Head.FriendlyName : null,
            };
        }
    }

    /// <summary>Restarts history paging, e.g. after refs changed.</summary>
    public void ResetHistory()
    {
        using (Use())
        {
            _history?.Dispose();
            _history = null;
            _hasMore = true;
        }
    }

    /// <summary>Returns the next <paramref name="count"/> commits in topological order.</summary>
    public IReadOnlyList<CommitInfo> ReadHistory(int count = PageSize)
    {
        using (Use())
        {
            var result = new List<CommitInfo>();
            if (!_hasMore) return result;

            _history ??= StartHistory();
            while (result.Count < count)
            {
                if (!_history.MoveNext())
                {
                    _hasMore = false;
                    break;
                }
                result.Add(ToInfo(_history.Current));
            }
            return result;
        }
    }

    public WorkingTreeStatus GetStatus()
    {
        using (Use())
        {
            if (_repo.Info.IsBare) return WorkingTreeStatus.Clean;

            var status = _repo.RetrieveStatus(new StatusOptions
            {
                IncludeUntracked = true,
                RecurseUntrackedDirs = true,
                IncludeIgnored = false,
                DetectRenamesInIndex = true,
            });

            var unstaged = new List<FileChange>();
            var staged = new List<FileChange>();
            foreach (var e in status)
            {
                var s = e.State;
                if (s.HasFlag(FileStatus.Conflicted))
                {
                    unstaged.Add(new FileChange(e.FilePath, null, ChangeKind.Conflicted));
                    continue;
                }

                ChangeKind? indexKind =
                    s.HasFlag(FileStatus.NewInIndex) ? ChangeKind.Added :
                    s.HasFlag(FileStatus.RenamedInIndex) ? ChangeKind.Renamed :
                    s.HasFlag(FileStatus.DeletedFromIndex) ? ChangeKind.Deleted :
                    s.HasFlag(FileStatus.TypeChangeInIndex) ? ChangeKind.TypeChanged :
                    s.HasFlag(FileStatus.ModifiedInIndex) ? ChangeKind.Modified : null;
                if (indexKind is { } ik)
                    staged.Add(new FileChange(e.FilePath, e.HeadToIndexRenameDetails?.OldFilePath, ik));

                if (s == FileStatus.NewInWorkdir && IsIgnoredFolderLink(e.FilePath)) continue;

                ChangeKind? workKind =
                    s.HasFlag(FileStatus.NewInWorkdir) ? ChangeKind.Untracked :
                    s.HasFlag(FileStatus.RenamedInWorkdir) ? ChangeKind.Renamed :
                    s.HasFlag(FileStatus.DeletedFromWorkdir) ? ChangeKind.Deleted :
                    s.HasFlag(FileStatus.TypeChangeInWorkdir) ? ChangeKind.TypeChanged :
                    s.HasFlag(FileStatus.ModifiedInWorkdir) ? ChangeKind.Modified : null;
                if (workKind is { } wk)
                    unstaged.Add(new FileChange(e.FilePath, e.IndexToWorkDirRenameDetails?.OldFilePath, wk));
            }

            return new WorkingTreeStatus(
                unstaged.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToArray(),
                staged.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToArray());
        }
    }

    /// <summary>
    /// libgit2 reports a link to a folder (a Windows junction or a symlink, e.g. a worktree's node_modules linked to
    /// the main checkout's) as a single untracked file, so folder-only rules like "node_modules/" don't match it.
    /// git itself treats it as ignored; check the rules as for a folder to agree.
    /// </summary>
    private bool IsIgnoredFolderLink(string path)
    {
        var full = Path.Combine(_repo.Info.WorkingDirectory, path);
        try
        {
            var attributes = File.GetAttributes(full);
            if (!attributes.HasFlag(FileAttributes.Directory) || !attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        return _repo.Ignore.IsPathIgnored(path.TrimEnd('/') + "/");
    }

    public CommitDetails GetCommitDetails(string sha)
    {
        using (Use())
        {
            var c = _repo.Lookup<Commit>(sha) ?? throw new ArgumentException($"Commit {sha} not found.", nameof(sha));
            var files = ToChanges(CommitPatch(c));
            return new CommitDetails(ToInfo(c), c.Committer.Name, c.Committer.Email, c.Committer.When, c.Message, files);
        }
    }

    /// <param name="wholeFile">Include every line of the file, not just the changes and the lines around them.</param>
    public FileDiff GetCommitFileDiff(string sha, string path, bool wholeFile = false, bool ignoreWhitespace = false)
    {
        using (Use())
        {
            var c = _repo.Lookup<Commit>(sha) ?? throw new ArgumentException($"Commit {sha} not found.", nameof(sha));
            var entry = CommitPatch(c)[path];
            if (ignoreWhitespace)
            {
                var parent = c.Parents.FirstOrDefault();
                var command = parent is null
                    ? new[] { "diff-tree", "--root", "--no-commit-id", "-p", c.Sha }
                    : new[] { "diff", parent.Sha, c.Sha };
                return CliFileDiff(command, path, entry?.OldPath, wholeFile, ignoreWhitespace: true);
            }
            return wholeFile && entry is not null
                ? WholeFile(path, WholeFilePatch(c.Parents.FirstOrDefault()?.Tree, c.Tree, entry)[path])
                : ToFileDiff(path, entry);
        }
    }

    /// <summary>The blob (content hash) of a file at a commit, or null when the file isn't there.</summary>
    public string? BlobAt(string commitSha, string path)
    {
        using (Use()) return LookupCommit(commitSha)?[path]?.Target is Blob blob ? blob.Sha : null;
    }

    /// <summary>
    /// A file's text at a commit (<paramref name="text"/> is null when the file isn't there). False when it can't be
    /// read as text: the commit is missing, or the file is binary or larger than <paramref name="maxBytes"/>.
    /// </summary>
    public bool TryTextAt(string commitSha, string path, out string? text, long maxBytes = 2_000_000)
    {
        text = null;
        using (Use())
        {
            if (LookupCommit(commitSha) is not { } commit) return false;
            if (commit[path]?.Target is not { } target) return true;
            if (target is not Blob blob || blob.Size > maxBytes || blob.IsBinary) return false;
            text = blob.GetContentText();
            return true;
        }
    }

    /// <summary>The SHA of the commit a ref or revspec points to (tags peeled), or null when it doesn't resolve.</summary>
    public string? ResolveCommit(string revspec)
    {
        using (Use()) return LookupCommit(revspec)?.Sha;
    }

    /// <summary>
    /// The newest commit reachable from both revisions (SHAs or anything else the repository resolves), or null
    /// when either can't be found or the histories are unrelated.
    /// </summary>
    public string? MergeBase(string a, string b)
    {
        using (Use())
        {
            if (LookupCommit(a) is not { } ca || LookupCommit(b) is not { } cb) return null;
            return _repo.ObjectDatabase.FindMergeBase(ca, cb)?.Sha;
        }
    }

    /// <summary>
    /// Files changed between two commits' trees. With <paramref name="baseSha"/> the <see cref="MergeBase"/> of a
    /// pull request's base and head, this is the "Files changed" list of the pull request.
    /// </summary>
    public IReadOnlyList<FileChange> GetRangeChanges(string baseSha, string headSha)
    {
        using (Use()) return ToChanges(RangePatch(baseSha, headSha));
    }

    /// <summary>One file's diff between two commits' trees. For a renamed file <paramref name="path"/> is the new path.</summary>
    public FileDiff GetRangeFileDiff(string baseSha, string headSha, string path, bool wholeFile = false, bool ignoreWhitespace = false)
    {
        using (Use())
        {
            var entry = RangePatch(baseSha, headSha)[path];
            if (ignoreWhitespace)
                return CliFileDiff(["diff", _repo.Lookup<Commit>(baseSha)!.Sha, _repo.Lookup<Commit>(headSha)!.Sha], path, entry?.OldPath, wholeFile, ignoreWhitespace: true);
            if (!wholeFile || entry is null) return ToFileDiff(path, entry);
            var from = _repo.Lookup<Commit>(baseSha)!.Tree;
            var to = _repo.Lookup<Commit>(headSha)!.Tree;
            return WholeFile(path, WholeFilePatch(from, to, entry)[path]);
        }
    }

    /// <summary>Diff of a working-tree file: index vs HEAD when <paramref name="staged"/>, else working tree vs index.</summary>
    public FileDiff GetWorkingFileDiff(string path, bool staged, bool wholeFile = false, bool ignoreWhitespace = false)
    {
        using (Use())
        {
            // Git writes the index outside this long-lived libgit2 session. Read the live index for both modes.
            var tracked = GitCli.RunAsync(WorkingDirectory, "ls-files", "--cached", "-z", "--", ":(literal)" + path).GetAwaiter().GetResult().StdOut.Length > 0;
            var full = Path.Combine(WorkingDirectory, path);
            if (!staged && !tracked && File.Exists(full)) return UntrackedFileDiff(path, full) with { IsWholeFile = wholeFile };
            string? oldPath = null;
            if (staged)
            {
                var changes = GitCli.RunAsync(WorkingDirectory, "diff", "--cached", "--name-status", "-z", "-M").GetAwaiter().GetResult().StdOut.Split('\0');
                for (var i = 0; i < changes.Length && changes[i].Length > 0;)
                {
                    var kind = changes[i++];
                    var old = changes[i++];
                    if (kind.StartsWith('R') || kind.StartsWith('C'))
                    {
                        var name = changes[i++];
                        if (name == path) { oldPath = old; break; }
                    }
                }
            }
            return CliFileDiff(staged ? ["diff", "--cached"] : ["diff"], path, oldPath, wholeFile, ignoreWhitespace);
        }
    }

    /// <summary>The public libgit2 comparison options do not expose -w; use git for this display preference.</summary>
    private FileDiff CliFileDiff(string[] command, string path, string? oldPath, bool wholeFile, bool ignoreWhitespace)
    {
        var paths = oldPath is not null && oldPath != path ? new[] { oldPath, path } : [path];
        var result = GitCli.RunAsync(WorkingDirectory,
            [.. command, .. ignoreWhitespace ? new[] { "-w" } : [], "-M", "--no-ext-diff", "--no-textconv", $"--unified={(wholeFile ? 10_000_000 : 3)}", "--", .. paths.Select(p => ":(literal)" + p)])
            .GetAwaiter().GetResult();
        var binary = result.StdOut.Contains("Binary files ", StringComparison.Ordinal) || result.StdOut.Contains("GIT binary patch", StringComparison.Ordinal);
        return ToFileDiff(path, binary, result.StdOut) with { IsWholeFile = wholeFile };
    }

    private static FileDiff UntrackedFileDiff(string path, string fullPath)
    {
        var info = new FileInfo(fullPath);
        if (info.Length > 2_000_000) return new FileDiff(path, false, [], true);
        var bytes = File.ReadAllBytes(fullPath);
        if (Array.IndexOf(bytes, (byte)0, 0, Math.Min(bytes.Length, 8000)) >= 0) return new FileDiff(path, true, [], false);

        var text = System.Text.Encoding.UTF8.GetString(bytes).Replace("\r\n", "\n");
        var content = text.Split('\n');
        if (content.Length > 0 && content[^1].Length == 0) content = content[..^1];
        var lines = new List<DiffLine> { new(DiffLineKind.Hunk, null, null, $"@@ -0,0 +1,{content.Length} @@") };
        var truncated = false;
        for (var i = 0; i < content.Length; i++)
        {
            if (lines.Count >= UnifiedDiff.MaxLines) { truncated = true; break; }
            lines.Add(new DiffLine(DiffLineKind.Added, null, i + 1, content[i]));
        }
        return new FileDiff(path, false, lines, truncated);
    }

    /// <summary>Enough context lines to take in any file, so the diff is the whole file with its changes marked.</summary>
    private static readonly CompareOptions WholeFileOptions = new() { ContextLines = 10_000_000, InterhunkLines = 0 };

    /// <summary>
    /// One file's diff between two trees with every line as context. Only this file (and its old name, for a
    /// rename) is compared, so a large commit isn't diffed whole again.
    /// </summary>
    private Patch WholeFilePatch(Tree? from, Tree to, PatchEntryChanges entry)
    {
        var paths = entry.OldPath != entry.Path ? new[] { entry.OldPath, entry.Path } : [entry.Path];
        return _repo.Diff.Compare<Patch>(from, to, paths, new CompareOptions
        {
            ContextLines = WholeFileOptions.ContextLines,
            InterhunkLines = 0,
            Similarity = SimilarityOptions.Renames,
        });
    }

    private static FileDiff WholeFile(string path, PatchEntryChanges? entry) => ToFileDiff(path, entry) with { IsWholeFile = true };

    private Commit? LookupCommit(string revision)
    {
        try
        {
            // Lookup<Commit> returns null for an annotated tag rather than peeling it.
            var target = _repo.Lookup(revision);
            while (target is TagAnnotation tag) target = tag.Target;
            return target as Commit;
        }
        catch (LibGit2SharpException)
        {
            return null;
        }
    }

    private Patch CommitPatch(Commit c) => TreePatch(c.Parents.FirstOrDefault()?.Tree, c.Tree);

    private Patch RangePatch(string baseSha, string headSha)
    {
        var from = _repo.Lookup<Commit>(baseSha) ?? throw new ArgumentException($"Commit {baseSha} not found.", nameof(baseSha));
        var to = _repo.Lookup<Commit>(headSha) ?? throw new ArgumentException($"Commit {headSha} not found.", nameof(headSha));
        return TreePatch(from.Tree, to.Tree);
    }

    /// <summary>The diff between two trees (null: the empty tree), with renames detected. The last few are cached.</summary>
    private Patch TreePatch(Tree? from, Tree to)
    {
        var key = $"{from?.Sha}..{to.Sha}";
        var index = _patches.FindIndex(p => p.Key == key);
        if (index >= 0)
        {
            var hit = _patches[index];
            _patches.RemoveAt(index);
            _patches.Insert(0, hit);
            return hit.Patch;
        }
        var patch = _repo.Diff.Compare<Patch>(from, to, new CompareOptions { Similarity = SimilarityOptions.Renames });
        _patches.Insert(0, (key, patch));
        if (_patches.Count > PatchCacheSize) _patches.RemoveAt(_patches.Count - 1);
        return patch;
    }

    private static FileChange[] ToChanges(Patch patch) => patch
        .Select(p => new FileChange(
            p.Path,
            p.OldPath != p.Path ? p.OldPath : null,
            Map(p.Status),
            p.LinesAdded,
            p.LinesDeleted,
            p.IsBinaryComparison))
        .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private static FileDiff ToFileDiff(string path, PatchEntryChanges? entry) =>
        entry is null ? new FileDiff(path, false, [], false) : ToFileDiff(path, entry.IsBinaryComparison, entry.Patch);

    private static FileDiff ToFileDiff(string path, bool binary, string patch)
    {
        if (binary) return new FileDiff(path, true, [], false);
        var (lines, truncated) = UnifiedDiff.Parse(patch);
        return new FileDiff(path, false, lines, truncated);
    }

    private static ChangeKind Map(LibGit2Sharp.ChangeKind kind) => kind switch
    {
        LibGit2Sharp.ChangeKind.Added or LibGit2Sharp.ChangeKind.Copied => ChangeKind.Added,
        LibGit2Sharp.ChangeKind.Deleted => ChangeKind.Deleted,
        LibGit2Sharp.ChangeKind.Renamed => ChangeKind.Renamed,
        LibGit2Sharp.ChangeKind.TypeChanged => ChangeKind.TypeChanged,
        LibGit2Sharp.ChangeKind.Conflicted => ChangeKind.Conflicted,
        LibGit2Sharp.ChangeKind.Untracked => ChangeKind.Untracked,
        _ => ChangeKind.Modified,
    };

    private IEnumerator<Commit> StartHistory()
    {
        // Only refs the graph labels: branches, remote branches and tags. Others (Total Git's own refs/totalgit/
        // for pull requests and reviews, refs/original, notes, stashes) would keep old commits in the graph, such
        // as a branch's commits from before a rebase, with nothing at their head to say why they're there.
        var tips = _repo.Refs
            .Where(r => IsGraphTip(r.CanonicalName))
            .Select(r => r.ResolveToDirectReference()?.Target)
            .OfType<Commit>()
            .Cast<object>()
            .ToList();
        if (_repo.Head.Tip is { } head) tips.Add(head);
        if (tips.Count == 0) return Enumerable.Empty<Commit>().GetEnumerator();

        return _repo.Commits.QueryBy(new CommitFilter
        {
            IncludeReachableFrom = tips,
            SortBy = CommitSortStrategies.Topological | CommitSortStrategies.Time,
        }).GetEnumerator();
    }

    private static bool IsGraphTip(string refName) =>
        refName.StartsWith("refs/heads/", StringComparison.Ordinal)
        || refName.StartsWith("refs/remotes/", StringComparison.Ordinal)
        || refName.StartsWith("refs/tags/", StringComparison.Ordinal);

    private static CommitInfo ToInfo(Commit c) => new(
        c.Sha,
        c.Parents.Select(p => p.Sha).ToArray(),
        c.Author.Name,
        c.Author.Email,
        c.Author.When,
        c.MessageShort) { CommitDate = c.Committer.When, FullMessage = c.Message };

    private static RepoOperation ReadOperation(CurrentOperation op) => op switch
    {
        CurrentOperation.Merge => RepoOperation.Merge,
        CurrentOperation.Rebase or CurrentOperation.RebaseInteractive or CurrentOperation.RebaseMerge
            or CurrentOperation.ApplyMailboxOrRebase => RepoOperation.Rebase,
        CurrentOperation.CherryPick or CurrentOperation.CherryPickSequence => RepoOperation.CherryPick,
        CurrentOperation.Revert or CurrentOperation.RevertSequence => RepoOperation.Revert,
        _ => RepoOperation.None,
    };

    /// <summary>"3/7" while a rebase is stopped at its third of seven steps.</summary>
    private string? ReadRebaseProgress()
    {
        foreach (var dir in (string[])["rebase-merge", "rebase-apply"])
        {
            var path = Path.Combine(GitDirectory, dir);
            var num = Path.Combine(path, dir == "rebase-merge" ? "msgnum" : "next");
            var end = Path.Combine(path, dir == "rebase-merge" ? "end" : "last");
            try
            {
                if (File.Exists(num) && File.Exists(end)) return $"{File.ReadAllText(num).Trim()}/{File.ReadAllText(end).Trim()}";
            }
            catch (IOException) { }
        }
        return null;
    }

    private List<StashInfo> ReadStashes() => _repo.Stashes
        .Select((s, i) =>
        {
            var (message, branch) = StashInfo.ParseMessage(s.Message);
            return new StashInfo(i, message, s.WorkTree.Sha, s.WorkTree.Committer.When, branch);
        })
        .ToList();

    /// <summary>
    /// The branch's upstream from its <c>branch.&lt;name&gt;.remote/merge</c> config. Read directly because
    /// LibGit2Sharp doesn't see the (shared) branch config when the repository is opened from a linked worktree.
    /// </summary>
    private (string? Upstream, int Ahead, int Behind, bool Gone) ReadTracking(Branch branch)
    {
        var name = branch.FriendlyName;
        var config = _sharedConfig ?? _repo.Config;
        var remote = config.Get<string>($"branch.{name}.remote")?.Value;
        var merge = config.Get<string>($"branch.{name}.merge")?.Value;
        if (remote is null or "." || merge is null || !merge.StartsWith("refs/heads/", StringComparison.Ordinal))
            return (null, 0, 0, false);

        var upstreamName = $"{remote}/{merge["refs/heads/".Length..]}";
        if (_repo.Refs[$"refs/remotes/{upstreamName}"]?.ResolveToDirectReference()?.Target is not Commit upstreamTip)
            return (upstreamName, 0, 0, true);

        var divergence = _repo.ObjectDatabase.CalculateHistoryDivergence(branch.Tip, upstreamTip);
        return (upstreamName, divergence.AheadBy ?? 0, divergence.BehindBy ?? 0, false);
    }

    /// <summary>The branch origin/HEAD points at (as a local name), else the first of main, master, develop that exists.</summary>
    private string? ReadDefaultBranch()
    {
        if (_repo.Refs["refs/remotes/origin/HEAD"] is SymbolicReference { Target.CanonicalName: var target }
            && target.StartsWith("refs/remotes/origin/", StringComparison.Ordinal))
            return target["refs/remotes/origin/".Length..];
        return new[] { "main", "master", "develop" }.FirstOrDefault(n => _repo.Branches[n] is not null || _repo.Branches["origin/" + n] is not null);
    }

    private List<RefInfo> ReadRefs()
    {
        var result = new List<RefInfo>();

        foreach (var branch in _repo.Branches)
        {
            if (branch.Tip is null) continue;
            // Skip symbolic refs like origin/HEAD.
            if (branch.IsRemote && branch.CanonicalName.EndsWith("/HEAD", StringComparison.Ordinal)) continue;

            if (branch.IsRemote)
            {
                result.Add(new RefInfo(branch.FriendlyName, RefKind.RemoteBranch, branch.Tip.Sha, false, RemoteName: branch.RemoteName));
                continue;
            }

            var (upstream, ahead, behind, gone) = ReadTracking(branch);
            var (isNew, createdFrom) = BranchReflog.ReadCreation(CommonGitDirectory, branch.FriendlyName, branch.Tip.Sha);
            result.Add(new RefInfo(
                branch.FriendlyName,
                RefKind.LocalBranch,
                branch.Tip.Sha,
                branch.IsCurrentRepositoryHead,
                Upstream: upstream,
                Ahead: ahead,
                Behind: behind,
                UpstreamGone: gone,
                IsNew: isNew,
                CreatedFrom: createdFrom));
        }

        foreach (var tag in _repo.Tags)
        {
            var target = tag.PeeledTarget as Commit ?? tag.Target as Commit;
            if (target is null) continue;
            result.Add(new RefInfo(tag.FriendlyName, RefKind.Tag, target.Sha, false));
        }

        if (_repo.Info.IsHeadDetached && _repo.Head.Tip is { } head)
            result.Add(new RefInfo("HEAD", RefKind.DetachedHead, head.Sha, true));

        // Branches nothing has been committed to yet can't vouch for each other.
        var settled = result.Where(r => r.Kind is RefKind.LocalBranch or RefKind.RemoteBranch && !r.IsNew).ToList();
        for (var i = 0; i < result.Count; i++)
            if (result[i].IsNew) result[i] = WithBase(result[i], settled);
        return result;
    }

    /// <summary>
    /// A branch the reflog says is untouched since it was created only has no commits of its own when another branch
    /// already holds its commit; one checked out from someone's remote branch holds their commits, so isn't new.
    /// <see cref="RefInfo.CreatedFrom"/> becomes that other branch: the one named when it was created if it holds the
    /// commit, else one at the same commit (local first), else any that contains it.
    /// </summary>
    private RefInfo WithBase(RefInfo branch, IReadOnlyList<RefInfo> branches)
    {
        // Not its own remote copy (same name): that is the branch itself.
        var others = branches.Where(r => r.ShortName != branch.Name).ToList();
        var tip = _repo.Lookup<Commit>(branch.TargetSha);
        bool Holds(RefInfo r) => r.TargetSha == branch.TargetSha
            || (tip is not null && _repo.Lookup<Commit>(r.TargetSha) is { } other && _repo.ObjectDatabase.FindMergeBase(tip, other)?.Sha == tip.Sha);

        var from = branch.CreatedFrom is { } name && others.FirstOrDefault(r => r.Name == name) is { } named && Holds(named)
            ? named
            : others.Where(r => r.TargetSha == branch.TargetSha).OrderBy(r => r.Kind == RefKind.LocalBranch ? 0 : 1).FirstOrDefault()
              ?? (AnyHolds(tip, others) ? others.OrderBy(r => r.Kind == RefKind.LocalBranch ? 0 : 1).FirstOrDefault(Holds) : null);
        return from is null ? branch with { IsNew = false, CreatedFrom = null } : branch with { CreatedFrom = from.Name };
    }

    /// <summary>
    /// Whether any of the branches has the commit, in one walk. Asking each branch in turn costs a merge base apiece,
    /// which for a commit nothing holds (a branch checked out from a remote branch that has since gone) meant every
    /// branch, on every refresh: seconds in a repository with a couple of hundred branches.
    /// </summary>
    private bool AnyHolds(Commit? tip, IReadOnlyList<RefInfo> branches)
    {
        if (tip is null) return false;
        var tips = branches.Select(r => r.TargetSha).Distinct().Select(sha => _repo.Lookup<Commit>(sha)).OfType<Commit>().Cast<object>().ToList();
        if (tips.Count == 0) return false;
        // Nothing of the commit's history is left once the branches' history is taken away: one of them has it.
        return !_repo.Commits.QueryBy(new CommitFilter { IncludeReachableFrom = tip, ExcludeReachableFrom = tips }).Any();
    }

    /// <summary>
    /// Holds the lock for one use of the repository. A disposed session throws <see cref="ObjectDisposedException"/>:
    /// libgit2 would read freed memory and take the whole app down (a review window still using the session a
    /// refresh replaced did).
    /// </summary>
    private Lock.Scope Use()
    {
        var scope = _lock.EnterScope();
        if (!_disposed) return scope;
        scope.Dispose();
        throw new ObjectDisposedException(nameof(RepositorySession), "The repository was closed or reloaded.");
    }

    public void Dispose()
    {
        using (_lock.EnterScope())
        {
            if (_disposed) return;
            _disposed = true;
            _history?.Dispose();
            _sharedConfig?.Dispose();
            _repo.Dispose();
        }
    }
}
