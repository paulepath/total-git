using System.Globalization;
using System.Text;

namespace TotalGit.Core.Git;

/// <summary>The commit that last changed some lines of a file, as git blame reports it.</summary>
public sealed record BlameCommit(
    string Sha,
    string AuthorName,
    string AuthorEmail,
    DateTimeOffset AuthorDate,
    string Summary,
    string? PreviousSha,
    string? PreviousPath,
    bool IsBoundary)
{
    public string ShortSha => Sha[..Math.Min(7, Sha.Length)];

    /// <summary>Lines changed in the working copy and not committed yet (git reports them as commit 000…).</summary>
    public bool IsUncommitted => Sha.All(c => c == '0');

    /// <summary>Whether there is a version before this change to blame: not for the commit that added the file.</summary>
    public bool HasPrevious => PreviousSha is not null && PreviousPath is not null;
}

/// <summary>One line of the file, with the commit that last changed it and where the line was in that commit.</summary>
public sealed record BlameLine(int Number, string Text, BlameCommit Commit, int OriginalNumber, string OriginalPath);

/// <summary>Consecutive lines last changed by one commit (<paramref name="Start"/> is an index into the lines).</summary>
public sealed record BlameRun(int Start, int Count, BlameCommit Commit)
{
    public int End => Start + Count;
}

/// <summary>A file's blame: at a commit, or (with no revision) the working copy, uncommitted changes included.</summary>
public sealed class BlameResult(string path, string? revision, IReadOnlyList<BlameLine> lines)
{
    public string Path { get; } = path;
    public string? Revision { get; } = revision;
    public IReadOnlyList<BlameLine> Lines { get; } = lines;
    public IReadOnlyList<BlameRun> Runs { get; } = FileBlame.Runs(lines);

    /// <summary>The commits, newest first, with how many of the file's lines each one last changed.</summary>
    public IReadOnlyList<(BlameCommit Commit, int Lines)> Commits { get; } = lines
        .GroupBy(l => l.Commit)
        .Select(g => (g.Key, g.Count()))
        .OrderByDescending(c => c.Key.AuthorDate)
        .ToList();
}

/// <summary>Reads who last changed each line of a file, with git blame.</summary>
public static class FileBlame
{
    /// <summary>
    /// Blames <paramref name="path"/> at <paramref name="revision"/>, or the file in the working copy when it's null.
    /// Ignoring whitespace passes the line on to the commit before one that only re-indented it.
    /// </summary>
    public static async Task<BlameResult> LoadAsync(string worktree, string path, string? revision = null, bool ignoreWhitespace = false,
        CancellationToken ct = default)
    {
        List<string> args = ["blame", "--porcelain"];
        if (ignoreWhitespace) args.Add("-w");
        if (revision is not null) args.Add(revision);
        args.Add("--");
        args.Add(path);
        var result = await GitCli.RunAsync(worktree, args, ct: ct);
        return new BlameResult(path, revision, Parse(result.StdOut));
    }

    /// <summary>Parses git blame --porcelain output.</summary>
    public static List<BlameLine> Parse(string output)
    {
        var lines = new List<BlameLine>();
        var builders = new Dictionary<string, Builder>();
        Builder? current = null;
        int original = 0, final = 0;
        foreach (var raw in output.Split('\n'))
        {
            if (raw.StartsWith('\t'))
            {
                if (current is null) continue;
                var text = raw[1..];
                if (text.EndsWith('\r')) text = text[..^1];
                lines.Add(new BlameLine(final, text, current.Build(), original, current.Filename ?? ""));
                current = null;
                continue;
            }
            if (raw.Length == 0) continue;

            var space = raw.IndexOf(' ');
            var key = space < 0 ? raw : raw[..space];
            var value = space < 0 ? "" : raw[(space + 1)..];
            if (current is null && IsSha(key))
            {
                // "<sha> <line in that commit> <line now> [<lines in the group>]"
                var numbers = value.Split(' ');
                original = int.Parse(numbers[0], CultureInfo.InvariantCulture);
                final = int.Parse(numbers[1], CultureInfo.InvariantCulture);
                if (!builders.TryGetValue(key, out current)) builders[key] = current = new Builder(key);
                continue;
            }
            if (current is null) continue;
            switch (key)
            {
                case "author": current.Author = value; break;
                case "author-mail": current.Email = value.Trim('<', '>'); break;
                case "author-time": current.Time = long.Parse(value, CultureInfo.InvariantCulture); break;
                case "author-tz": current.Zone = value; break;
                case "summary": current.Summary = value; break;
                case "boundary": current.Boundary = true; break;
                case "filename": current.Filename = Unquote(value); break;
                case "previous":
                    var gap = value.IndexOf(' ');
                    if (gap > 0)
                    {
                        current.PreviousSha = value[..gap];
                        current.PreviousPath = Unquote(value[(gap + 1)..]);
                    }
                    break;
            }
        }
        return lines;
    }

    /// <summary>Groups consecutive lines last changed by the same commit.</summary>
    public static List<BlameRun> Runs(IReadOnlyList<BlameLine> lines)
    {
        var runs = new List<BlameRun>();
        var start = 0;
        for (var i = 1; i <= lines.Count; i++)
        {
            if (i < lines.Count && lines[i].Commit == lines[start].Commit) continue;
            runs.Add(new BlameRun(start, i - start, lines[start].Commit));
            start = i;
        }
        return lines.Count == 0 ? [] : runs;
    }

    private static bool IsSha(string token) =>
        token.Length is 40 or 64 && token.All(char.IsAsciiHexDigitLower);

    /// <summary>Undoes git's C-style quoting of a path with quotes, backslashes or control characters in it.</summary>
    public static string Unquote(string path)
    {
        if (path.Length < 2 || path[0] != '"' || path[^1] != '"') return path;
        var bytes = new List<byte>();
        for (var i = 1; i < path.Length - 1; i++)
        {
            var c = path[i];
            if (c != '\\' || i + 1 >= path.Length - 1)
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(c.ToString()));
                continue;
            }
            var next = path[++i];
            if (next is >= '0' and <= '7' && i + 2 < path.Length - 1)
            {
                bytes.Add(Convert.ToByte(path.Substring(i, 3), 8));
                i += 2;
                continue;
            }
            bytes.Add(next switch
            {
                'n' => (byte)'\n',
                't' => (byte)'\t',
                'r' => (byte)'\r',
                'a' => 7,
                'b' => 8,
                'f' => 12,
                'v' => 11,
                _ => (byte)next,
            });
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    private sealed class Builder(string sha)
    {
        private BlameCommit? _built;
        public string? Author;
        public string? Email;
        public long Time;
        public string? Zone;
        public string? Summary;
        public string? PreviousSha;
        public string? PreviousPath;
        public string? Filename;
        public bool Boundary;

        public BlameCommit Build() => _built ??= new BlameCommit(sha, Author ?? "", Email ?? "", Date(), Summary ?? "",
            PreviousSha, PreviousPath, Boundary);

        private DateTimeOffset Date()
        {
            var date = DateTimeOffset.FromUnixTimeSeconds(Time);
            if (Zone is { Length: 5 } z && int.TryParse(z.AsSpan(1, 2), out var h) && int.TryParse(z.AsSpan(3, 2), out var m))
            {
                var offset = new TimeSpan(h, m, 0);
                date = date.ToOffset(z[0] == '-' ? -offset : offset);
            }
            return date;
        }
    }
}
