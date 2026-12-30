using System.Text;
using System.Text.RegularExpressions;

namespace TotalGit.Core.Git;

/// <summary>
/// Whether two versions of a file differ only in their comments (and blank lines), for leaving comment-only changes
/// out of a review. Knows the comment and string syntax of common languages by file extension; files of any other
/// kind, and files with syntax it can't follow safely, are never treated as comment-only. When unsure it keeps text
/// as code: wrongly calling a code change comment-only hides it from the reviewer.
/// </summary>
public static partial class CodeComments
{
    /// <summary>A string literal: copied through untouched, so comment markers inside it don't count.</summary>
    /// <param name="QuoteRun">The opening run of quotes can be longer (C# raw strings, <c>""""…""""</c>), and closes only with as many.</param>
    /// <param name="Interpolation">What opens an expression inside the string (<c>{</c> in C#, <c>${</c> in JavaScript): the
    /// string doesn't end inside one, and strings within it are copied whole.</param>
    private sealed record StringRule(string Open, string Close, char? Escape = null, bool MultiLine = false, bool DoubledClose = false,
        bool QuoteRun = false, string? Interpolation = null);

    /// <summary>A language's comments and strings.</summary>
    /// <param name="HashNeedsSpace">A <c>#</c> comment starts only at the start of a line or after whitespace (shell).</param>
    /// <param name="RegexLiterals"><c>/…/</c> after an operator is a regular expression, kept as code (JavaScript, TypeScript).</param>
    /// <param name="Unsafe">Text this can't follow safely (heredocs, YAML block or multi-line quoted text): such a file is never comment-only.</param>
    /// <param name="WholeLineOnly">Only lines that are all comment count (YAML, Makefiles, Dockerfiles): where quotes aren't
    /// reliable, a comment after code can't be told from text.</param>
    private sealed record Syntax(
        string[] LineComments,
        (string Open, string Close)[] BlockComments,
        StringRule[] Strings,
        bool HashNeedsSpace = false,
        bool RegexLiterals = false,
        Func<string, bool>? Unsafe = null,
        bool WholeLineOnly = false);

    private static readonly StringRule[] CStrings =
    [
        new("\"\"\"", "\"\"\"", MultiLine: true, QuoteRun: true),
        new("$@\"", "\"", MultiLine: true, DoubledClose: true, Interpolation: "{"),
        new("@$\"", "\"", MultiLine: true, DoubledClose: true, Interpolation: "{"),
        new("@\"", "\"", MultiLine: true, DoubledClose: true),
        new("$\"", "\"", '\\', Interpolation: "{"),
        new("R\"(", ")\"", MultiLine: true),
        new("\"", "\"", '\\'),
        new("'", "'", '\\'),
        new("`", "`", '\\', MultiLine: true, Interpolation: "${"),
    ];

    private static readonly StringRule[] CssStrings = [new("url(", ")"), new("\"", "\"", '\\'), new("'", "'", '\\')];

    private static readonly Syntax CLike = new(["//"], [("/*", "*/")], CStrings);
    // Go's `raw strings` have no escapes.
    private static readonly Syntax Go = CLike with { Strings = [new("\"", "\"", '\\'), new("'", "'", '\\'), new("`", "`", MultiLine: true)] };
    // JSX text isn't a string (so "//" in it isn't a comment): files with tags in them are left alone.
    private static readonly Syntax Script = CLike with
    {
        RegexLiterals = true,
        Unsafe = text => text.Contains("</", StringComparison.Ordinal) || text.Contains("/>", StringComparison.Ordinal),
    };
    private static readonly Syntax Css = new([], [("/*", "*/")], CssStrings);
    private static readonly Syntax CssWithLineComments = Css with { LineComments = ["//"] };
    private static readonly Syntax Hash = new(["#"], [],
        [new("\"\"\"", "\"\"\"", '\\', MultiLine: true), new("'''", "'''", MultiLine: true), new("\"", "\"", '\\', MultiLine: true), new("'", "'", MultiLine: true)],
        HashNeedsSpace: true);
    private static readonly Syntax Shell = Hash with { Unsafe = text => text.Contains("<<", StringComparison.Ordinal) };
    private static readonly Syntax HashLines = new(["#"], [], [], WholeLineOnly: true);
    private static readonly Syntax Yaml = HashLines with { Unsafe = YamlUnsafe };
    private static readonly Syntax Dockerfile = HashLines with { Unsafe = text => text.Contains("<<", StringComparison.Ordinal) };
    private static readonly Syntax PowerShell = new(["#"], [("<#", "#>")],
        [new("@\"", "\"@", MultiLine: true), new("@'", "'@", MultiLine: true), new("\"", "\"", '`', MultiLine: true), new("'", "'", MultiLine: true, DoubledClose: true)],
        HashNeedsSpace: true);
    // Docstrings are strings here: telling one from a string value needs a real parser.
    private static readonly Syntax Python = new(["#"], [],
        [new("\"\"\"", "\"\"\"", '\\', MultiLine: true), new("'''", "'''", '\\', MultiLine: true), new("\"", "\"", '\\'), new("'", "'", '\\')]);
    private static readonly Syntax Markup = new([], [("<!--", "-->")], []);
    private static readonly Syntax Razor = new([], [("@*", "*@"), ("<!--", "-->")], []);
    private static readonly Syntax Sql = new(["--"], [("/*", "*/")], [new("'", "'", MultiLine: true, DoubledClose: true), new("\"", "\"")]);

    /// <summary>
    /// Comments that tools act on (build constraints, embeds, shebangs, linters, type checkers, bundlers): changing one
    /// changes what the code does, so they count as code.
    /// </summary>
    [GeneratedRegex(@"^(//\s*go:|//\s*\+build|//\s*#|#!|#\s*requires|///\s*<reference|//\s*@ts-|/\*\s*@ts-|/[/*]\s*eslint|/[/*]\s*jshint|/[/*]\s*global\s|#\s*type:|#\s*noqa|#\s*pylint:|#\s*pyright:|#\s*mypy:|#\s*-\*-|#\s*frozen_string_literal|#\s*shellcheck|#\s*fmt:|#\s*isort:|/[/*]\s*prettier-ignore|//\s*nolint|//\s*NOLINT|/[/*]\s*@flow|/\*\s*@jsx|//\s*<auto-generated|/[/*]\s*istanbul|/\*\s*webpack|/\*\s*[#@]__PURE__|//\s*biome-ignore|//\s*deno-|//\s*swiftlint:|//\s*@generated|#\s*rubocop:|#\s*pragma|--\s*liquibase|#\s*syntax=|#\s*escape=|#\s*check=)", RegexOptions.IgnoreCase)]
    private static partial Regex DirectivePattern();

    /// <summary>A YAML block scalar (<c>key: |</c>, <c>- &gt;-</c>): its <c>#</c> lines are text, not comments.</summary>
    [GeneratedRegex(@"[:\-]\s*[|>][-+0-9]*\s*(#.*)?$", RegexOptions.Multiline)]
    private static partial Regex BlockScalarPattern();

    /// <summary>A YAML value that starts with a quote: after any list dashes and a key.</summary>
    [GeneratedRegex(@"^\s*(?:-\s+)*(?:[^\s#'""][^#]*?:\s+)?([""'])(.*)$")]
    private static partial Regex QuotedValuePattern();

    private static readonly Dictionary<string, Syntax> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = CLike, [".csx"] = CLike, [".java"] = CLike, [".kt"] = CLike, [".kts"] = CLike, [".scala"] = CLike,
        [".jsonc"] = CLike, [".go"] = Go, [".swift"] = CLike, [".dart"] = CLike, [".c"] = CLike, [".h"] = CLike,
        [".cc"] = CLike, [".cpp"] = CLike, [".cxx"] = CLike, [".hpp"] = CLike, [".hh"] = CLike, [".m"] = CLike,
        [".mm"] = CLike, [".proto"] = CLike,
        [".js"] = Script, [".mjs"] = Script, [".cjs"] = Script, [".ts"] = Script, [".mts"] = Script, [".cts"] = Script,
        [".css"] = Css, [".scss"] = CssWithLineComments, [".less"] = CssWithLineComments,
        [".sh"] = Shell, [".bash"] = Shell, [".zsh"] = Shell, [".dockerfile"] = Dockerfile,
        [".yml"] = Yaml, [".yaml"] = Yaml,
        [".toml"] = Hash, [".rb"] = Hash, [".r"] = Hash, [".tf"] = Hash,
        [".ps1"] = PowerShell, [".psm1"] = PowerShell, [".psd1"] = PowerShell,
        [".py"] = Python, [".pyw"] = Python, [".pyi"] = Python,
        [".xml"] = Markup, [".xaml"] = Markup, [".axaml"] = Markup, [".csproj"] = Markup, [".vbproj"] = Markup,
        [".fsproj"] = Markup, [".props"] = Markup, [".targets"] = Markup, [".html"] = Markup, [".htm"] = Markup,
        [".svg"] = Markup, [".config"] = Markup, [".resx"] = Markup, [".nuspec"] = Markup, [".xsd"] = Markup,
        [".xsl"] = Markup, [".xslt"] = Markup, [".plist"] = Markup,
        [".cshtml"] = Razor, [".razor"] = Razor,
        [".sql"] = Sql,
    };

    private static readonly Dictionary<string, Syntax> ByFileName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Dockerfile"] = Dockerfile, ["Makefile"] = HashLines, [".gitignore"] = HashLines, [".gitattributes"] = HashLines,
        [".dockerignore"] = HashLines, [".editorconfig"] = HashLines,
    };

    private static Syntax? SyntaxOf(string path)
    {
        var name = Path.GetFileName(path);
        return ByFileName.GetValueOrDefault(name) ?? ByExtension.GetValueOrDefault(Path.GetExtension(name));
    }

    /// <summary>Whether this kind of file's comments are known.</summary>
    public static bool Supports(string path) => SyntaxOf(path) is not null;

    /// <summary>
    /// True when the two versions have the same code once comments and blank lines are left out. Whitespace otherwise
    /// counts, indentation included, and so do comments that tools act on. False for files whose comments aren't known
    /// or can't be followed safely, for a file added or deleted (null on one side: even an empty file can matter, like
    /// Python's <c>__init__.py</c>), and when the versions are the same (nothing changed to leave out).
    /// </summary>
    public static bool OnlyCommentsDiffer(string path, string? before, string? after)
    {
        if (SyntaxOf(path) is not { } syntax || before is null || after is null || before == after) return false;
        before = before.Replace("\r\n", "\n");
        after = after.Replace("\r\n", "\n");
        if (syntax.Unsafe is { } @unsafe && (@unsafe(before) || @unsafe(after))) return false;
        return Code(syntax, before).SequenceEqual(Code(syntax, after));
    }

    /// <summary>YAML with block scalars, or quoted text running onto the next line: <c>#</c> lines inside are text.</summary>
    private static bool YamlUnsafe(string text) => BlockScalarPattern().IsMatch(text) || text.Split('\n').Any(OpensMultiLineQuote);

    private static bool OpensMultiLineQuote(string line)
    {
        if (line.TrimStart().StartsWith('#') || QuotedValuePattern().Match(line) is not { Success: true } m) return false;
        var quote = m.Groups[1].Value[0];
        var rest = m.Groups[2].Value;
        for (var i = 0; i < rest.Length; i++)
        {
            if (quote == '"' && rest[i] == '\\') i++;
            else if (quote == '\'' && rest[i] == '\'' && i + 1 < rest.Length && rest[i + 1] == '\'') i++;
            else if (rest[i] == quote) return false;
        }
        return true;
    }

    // Stands in for a line break inside a string, so the string stays on one line for comparing and isn't trimmed.
    private const char StringLineBreak = '\u0001';

    /// <summary>A file's code without its comments: its non-blank lines, without trailing whitespace.</summary>
    private static List<string> Code(Syntax syntax, string text)
    {
        var lines = new List<string>();
        foreach (var raw in StripComments(syntax, text).Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Length > 0) lines.Add(line);
        }
        return lines;
    }

    private static string StripComments(Syntax syntax, string text)
    {
        if (syntax.WholeLineOnly) return WholeLineCommentsOut(syntax, text);
        var output = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];

            // A block comment becomes one space, so the code either side doesn't run together, or a line break when it
            // has one (where line breaks matter, as in JavaScript's automatic semicolons).
            (string Open, string Close) block = default;
            foreach (var b in syntax.BlockComments)
                if (At(text, i, b.Open)) { block = b; break; }
            if (block.Open is not null)
            {
                var close = text.IndexOf(block.Close!, i + block.Open.Length, StringComparison.Ordinal);
                var end = close < 0 ? text.Length : close + block.Close!.Length;
                var comment = text[i..end];
                if (DirectivePattern().IsMatch(comment)) output.Append(comment);
                else output.Append(comment.Contains('\n') ? '\n' : ' ');
                i = end;
                continue;
            }

            // A line comment goes up to the end of its line.
            var lineComment = false;
            foreach (var l in syntax.LineComments)
                if (At(text, i, l) && !(syntax.HashNeedsSpace && l == "#" && i > 0 && !char.IsWhiteSpace(text[i - 1]))) { lineComment = true; break; }
            if (lineComment)
            {
                var end = text.IndexOf('\n', i);
                if (end < 0) end = text.Length;
                if (DirectivePattern().IsMatch(text.AsSpan(i, end - i))) output.Append(text, i, end - i);
                i = end;
                continue;
            }

            // A string (or a regular expression) is kept as it is.
            StringRule? rule = null;
            foreach (var s in syntax.Strings)
                if (At(text, i, s.Open)) { rule = s; break; }
            if (rule is not null)
            {
                i = CopyString(text, i, rule, output);
                continue;
            }
            if (syntax.RegexLiterals && c == '/' && StartsRegex(output))
            {
                i = CopyRegex(text, i, output);
                continue;
            }

            output.Append(c);
            i++;
        }
        return output.ToString();
    }

    /// <summary>Leaves out the lines whose first text is a comment marker (unless a tool acts on it); every other line is kept whole.</summary>
    private static string WholeLineCommentsOut(Syntax syntax, string text) => string.Join('\n', text.Split('\n')
        .Where(line => line.TrimStart() is var t
            && !(syntax.LineComments.Any(marker => t.StartsWith(marker, StringComparison.Ordinal)) && !DirectivePattern().IsMatch(t))));

    /// <summary>The last character of code so far that isn't whitespace, or null at the start.</summary>
    private static char? LastCodeChar(StringBuilder output)
    {
        for (var i = output.Length - 1; i >= 0; i--)
            if (!char.IsWhiteSpace(output[i])) return output[i];
        return null;
    }

    /// <summary>Whether a <c>/</c> here starts a regular expression: after an operator, an opening bracket, or a keyword like <c>return</c>.</summary>
    private static bool StartsRegex(StringBuilder output)
    {
        if (LastCodeChar(output) is not { } last) return true;
        if ("(,=:[!&|?{};+-*%>~^".Contains(last)) return true;
        return EndsWithWord(output, "return") || EndsWithWord(output, "typeof") || EndsWithWord(output, "case") || EndsWithWord(output, "in");
    }

    /// <summary>Whether the code so far ends (before any whitespace) with a whole word.</summary>
    private static bool EndsWithWord(StringBuilder output, string word)
    {
        var end = output.Length - 1;
        while (end >= 0 && char.IsWhiteSpace(output[end])) end--;
        var start = end - word.Length + 1;
        if (start < 0) return false;
        for (var k = 0; k < word.Length; k++)
            if (output[start + k] != word[k]) return false;
        return start == 0 || !(char.IsLetterOrDigit(output[start - 1]) || output[start - 1] is '_' or '$' or '.');
    }

    /// <summary>Copies a regular expression literal (to its closing <c>/</c>, outside any <c>[…]</c>); stops at the line's end.</summary>
    private static int CopyRegex(string text, int start, StringBuilder output)
    {
        output.Append('/');
        var i = start + 1;
        var inClass = false;
        while (i < text.Length && text[i] != '\n')
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length && text[i + 1] != '\n')
            {
                output.Append(c).Append(text[i + 1]);
                i += 2;
                continue;
            }
            output.Append(c);
            i++;
            if (c == '[') inClass = true;
            else if (c == ']') inClass = false;
            else if (c == '/' && !inClass) break;
        }
        return i;
    }

    /// <summary>Copies a string literal starting at <paramref name="start"/>; returns where the code carries on.</summary>
    private static int CopyString(string text, int start, StringRule rule, StringBuilder output)
    {
        var open = rule.Open;
        var close = rule.Close;
        if (rule.QuoteRun)
        {
            var run = rule.Open.Length;
            while (start + run < text.Length && text[start + run] == rule.Open[0]) run++;
            open = close = new string(rule.Open[0], run);
        }
        var i = start + open.Length;
        output.Append(open);
        while (i < text.Length)
        {
            var c = text[i];
            if (rule.Interpolation is { } hole && At(text, i, hole))
            {
                // C#'s {{ is a brace, not an expression.
                if (hole == "{" && At(text, i + 1, "{"))
                {
                    output.Append("{{");
                    i += 2;
                    continue;
                }
                i = CopyExpression(text, i + hole.Length, output.Append(hole));
                continue;
            }
            if (c == '\n' && !rule.MultiLine) return i;
            if (rule.Escape == c && i + 1 < text.Length && text[i + 1] != '\n')
            {
                output.Append(c).Append(text[i + 1]);
                i += 2;
                continue;
            }
            if (At(text, i, close))
            {
                // '' inside '…' (and "" inside @"…") is a quote, not the end.
                if (rule.DoubledClose && At(text, i + close.Length, close))
                {
                    output.Append(close).Append(close);
                    i += close.Length * 2;
                    continue;
                }
                output.Append(close);
                return i + close.Length;
            }
            output.Append(c == '\n' ? StringLineBreak : c);
            i++;
        }
        return i;
    }

    /// <summary>
    /// Copies an expression inside a string (after its opening brace) up to its closing brace, with any strings in it
    /// whole; returns where the string carries on.
    /// </summary>
    private static int CopyExpression(string text, int start, StringBuilder output)
    {
        var depth = 1;
        var i = start;
        while (i < text.Length)
        {
            var c = text[i];
            if (c is '"' or '\'' or '`')
            {
                output.Append(c);
                i++;
                while (i < text.Length && text[i] != c)
                {
                    if (text[i] == '\\' && i + 1 < text.Length) output.Append(text[i++]);
                    output.Append(text[i] == '\n' ? StringLineBreak : text[i]);
                    i++;
                }
                if (i < text.Length) output.Append(text[i++]);
                continue;
            }
            output.Append(c == '\n' ? StringLineBreak : c);
            i++;
            if (c == '{') depth++;
            else if (c == '}' && --depth == 0) return i;
        }
        return i;
    }

    private static bool At(string text, int i, string token) =>
        i + token.Length <= text.Length && string.CompareOrdinal(text, i, token, 0, token.Length) == 0;
}
