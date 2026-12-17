using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using TotalGit.App.Services;
using TotalGit.Core.Avatars;
using TotalGit.Core.Git;

namespace TotalGit.App.Views;

/// <summary>
/// A file with, beside each run of lines, who last changed it, when and why; a coloured bar shows how old each run is.
/// Click a run to pick it. Draws only the visible lines.
/// </summary>
public sealed class BlameView : Control
{
    public static readonly StyledProperty<BlameResult?> ResultProperty =
        AvaloniaProperty.Register<BlameView, BlameResult?>(nameof(Result));

    public static readonly StyledProperty<BlameRun?> SelectedRunProperty =
        AvaloniaProperty.Register<BlameView, BlameRun?>(nameof(SelectedRun), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<IReadOnlyDictionary<string, Bitmap>?> AvatarsProperty =
        AvaloniaProperty.Register<BlameView, IReadOnlyDictionary<string, Bitmap>?>(nameof(Avatars));

    private const double LineHeight = 19;
    private const double FontSize = 12.5;
    private const double AgeBarWidth = 4;
    private const double NumberWidth = 46;
    private const double AvatarSize = 14;

    private readonly Typeface _mono = new("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, monospace");
    private readonly Typeface _ui = new(FontFamily.Default);
    private readonly Typeface _uiBold = new(FontFamily.Default, weight: FontWeight.SemiBold);
    private double _offset;
    private double _hOffset;
    private double _charWidth = 7.5;
    private int _longestLine;
    private bool _syncing;
    private bool _revealPending;
    private ScrollBar? _scrollBar;
    private ScrollBar? _hScrollBar;
    private int[] _runOfLine = [];
    // How old each commit looks, 0 (oldest in the file) to 1 (newest), by order rather than by date, so a file
    // with one very old line still spreads its colours.
    private Dictionary<BlameCommit, double> _age = [];
    private IReadOnlyList<SyntaxSpan>[] _syntax = [];
    private CancellationTokenSource? _syntaxCts;
    private int _hoverRun = -1;

    static BlameView()
    {
        AffectsRender<BlameView>(ResultProperty, SelectedRunProperty, AvatarsProperty);
        ClipToBoundsProperty.OverrideDefaultValue<BlameView>(true);
        FocusableProperty.OverrideDefaultValue<BlameView>(true);
    }

    public BlameView()
    {
        Palette.Changed += InvalidateVisual;
    }

    public BlameResult? Result
    {
        get => GetValue(ResultProperty);
        set => SetValue(ResultProperty, value);
    }

    public BlameRun? SelectedRun
    {
        get => GetValue(SelectedRunProperty);
        set => SetValue(SelectedRunProperty, value);
    }

    /// <summary>Avatars by lower-case email.</summary>
    public IReadOnlyDictionary<string, Bitmap>? Avatars
    {
        get => GetValue(AvatarsProperty);
        set => SetValue(AvatarsProperty, value);
    }

    /// <summary>A run was right-clicked (and picked): show its menu.</summary>
    public event Action<BlameRun>? RunContextRequested;

    /// <summary>The width of the who-and-when column: a third of the view, within limits.</summary>
    private double BlameWidth => Math.Clamp(Bounds.Width * 0.3, 190, 320);

    private double CodeLeft => AgeBarWidth + BlameWidth + NumberWidth;
    private int LineCount => Result?.Lines.Count ?? 0;
    private double MaxOffset => Math.Max(0, LineCount * LineHeight - Bounds.Height);
    private double MaxHOffset => Math.Max(0, _longestLine * _charWidth + 24 - (Bounds.Width - CodeLeft - 12));

    public void AttachScrollBar(ScrollBar scrollBar)
    {
        _scrollBar = scrollBar;
        scrollBar.SmallChange = LineHeight;
        scrollBar.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty && !_syncing) SetOffset(scrollBar.Value);
        };
    }

    public void AttachHorizontalScrollBar(ScrollBar scrollBar)
    {
        _hScrollBar = scrollBar;
        scrollBar.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty && !_syncing) SetHOffset(scrollBar.Value);
        };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ResultProperty)
        {
            var result = change.GetNewValue<BlameResult?>();
            var old = change.GetOldValue<BlameResult?>();
            _runOfLine = new int[result?.Lines.Count ?? 0];
            if (result is not null)
                for (var r = 0; r < result.Runs.Count; r++)
                    for (var i = result.Runs[r].Start; i < result.Runs[r].End; i++) _runOfLine[i] = r;
            var order = result?.Commits.Select(c => c.Commit).OrderBy(c => c.AuthorDate).ToList() ?? [];
            _age = order.Select((c, i) => (c, order.Count == 1 ? 1.0 : (double)i / (order.Count - 1))).ToDictionary(p => p.c, p => p.Item2);
            _longestLine = result?.Lines.Select(l => l.Text.Length + l.Text.Count(c => c == '\t') * 3).DefaultIfEmpty(0).Max() ?? 0;
            _hoverRun = -1;
            UpdateSyntax(old, result);
            // The same file again (whitespace setting, refresh) stays where it was; another version shows the pick.
            if (old is not null && result is not null && old.Path == result.Path && old.Revision == result.Revision) SetOffset(_offset);
            else
            {
                _hOffset = 0;
                SetOffset(0);
                _revealPending = true;
            }
            SetHOffset(_hOffset);
        }
        else if (change.Property == SelectedRunProperty && _revealPending)
        {
            RevealSelected();
        }
        else if (change.Property == BoundsProperty)
        {
            if (_revealPending) RevealSelected();
            SetOffset(_offset);
            SetHOffset(_hOffset);
        }
    }

    /// <summary>Brings the picked run into sight, a third of the way down, if it's off screen.</summary>
    private void RevealSelected()
    {
        if (Bounds.Height <= 0 || SelectedRun is not { } run) return;
        _revealPending = false;
        var top = run.Start * LineHeight;
        if (top < _offset || top + LineHeight > _offset + Bounds.Height) SetOffset(top - Bounds.Height / 3);
    }

    private void SetOffset(double value)
    {
        _offset = Math.Clamp(value, 0, MaxOffset);
        if (_scrollBar is not null)
        {
            _syncing = true;
            _scrollBar.Maximum = MaxOffset;
            _scrollBar.ViewportSize = Bounds.Height;
            _scrollBar.LargeChange = Math.Max(LineHeight, Bounds.Height - LineHeight);
            _scrollBar.Value = _offset;
            _scrollBar.IsVisible = MaxOffset > 0;
            _syncing = false;
        }
        InvalidateVisual();
    }

    private void SetHOffset(double value)
    {
        _hOffset = Math.Clamp(value, 0, MaxHOffset);
        if (_hScrollBar is not null)
        {
            _syncing = true;
            _hScrollBar.Maximum = MaxHOffset;
            _hScrollBar.ViewportSize = Math.Max(1, Bounds.Width - CodeLeft);
            _hScrollBar.SmallChange = _charWidth * 4;
            _hScrollBar.LargeChange = Math.Max(_charWidth, (Bounds.Width - CodeLeft) / 3);
            _hScrollBar.Value = _hOffset;
            _hScrollBar.IsVisible = MaxHOffset > 0;
            _syncing = false;
        }
        InvalidateVisual();
    }

    private void UpdateSyntax(BlameResult? old, BlameResult? result)
    {
        if (result is not null && old is not null && old.Path == result.Path && old.Lines.Select(l => l.Text).SequenceEqual(result.Lines.Select(l => l.Text)))
            return;
        _syntaxCts?.Cancel();
        _syntaxCts = null;
        _syntax = [];
        if (result is null || result.Lines.Count == 0 || SyntaxHighlighter.ForPath(result.Path) is not { } highlighter) return;
        var cts = _syntaxCts = new CancellationTokenSource();
        var lines = result.Lines.Select(l => l.Text).ToList();
        _ = Task.Run(() =>
        {
            try
            {
                var syntax = highlighter.Highlight(lines, cancellationToken: cts.Token);
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (cts.IsCancellationRequested || !ReferenceEquals(Result, result)) return;
                    _syntax = syntax;
                    InvalidateVisual();
                });
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.Delta.X != 0)
            SetHOffset(_hOffset - (e.Delta.X != 0 ? e.Delta.X : e.Delta.Y) * _charWidth * 6);
        else
            SetOffset(_offset - e.Delta.Y * LineHeight * 3);
        UpdateHover(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        UpdateHover(e.GetPosition(this));
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        SetHover(-1);
    }

    private void UpdateHover(Point p) => SetHover(RunAt(p) is { } r ? r : -1);

    private void SetHover(int run)
    {
        if (run == _hoverRun) return;
        _hoverRun = run;
        var tip = run >= 0 && Result is { } result ? TipFor(result.Runs[run].Commit) : null;
        ToolTip.SetTip(this, tip);
        Cursor = run >= 0 ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
        InvalidateVisual();
    }

    private static string TipFor(BlameCommit c) => c.IsUncommitted
        ? "Not committed yet"
        : $"{c.Summary}\n{c.AuthorName} · {c.AuthorDate.LocalDateTime:d MMMM yyyy HH:mm} · {c.ShortSha}";

    private int? RunAt(Point p)
    {
        if (Result is null) return null;
        var line = (int)Math.Floor((p.Y + _offset) / LineHeight);
        return line >= 0 && line < _runOfLine.Length ? _runOfLine[line] : null;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (Result is not { } result || RunAt(e.GetPosition(this)) is not { } run) return;
        SelectedRun = result.Runs[run];
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.InitialPressMouseButton != MouseButton.Right || Result is not { } result || RunAt(e.GetPosition(this)) is not { } run) return;
        SelectedRun = result.Runs[run];
        RunContextRequested?.Invoke(result.Runs[run]);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var page = Math.Max(LineHeight, Bounds.Height - LineHeight);
        double? target = e.Key switch
        {
            Key.Down => _offset + LineHeight,
            Key.Up => _offset - LineHeight,
            Key.PageDown => _offset + page,
            Key.PageUp => _offset - page,
            Key.Home => 0,
            Key.End => MaxOffset,
            _ => null,
        };
        if (target is { } t)
        {
            SetOffset(t);
            e.Handled = true;
        }
    }

    public override void Render(DrawingContext ctx)
    {
        var width = Bounds.Width;
        var height = Bounds.Height;
        ctx.FillRectangle(Palette.Surface, new Rect(0, 0, width, height));
        if (Result is not { } result || result.Lines.Count == 0) return;

        _charWidth = Text("M", Palette.TextCode).Width;
        var blameRight = AgeBarWidth + BlameWidth;
        ctx.FillRectangle(Palette.Gutter, new Rect(0, 0, blameRight + NumberWidth, height));

        var first = Math.Max(0, (int)Math.Floor(_offset / LineHeight));
        var last = Math.Min(result.Lines.Count - 1, (int)Math.Ceiling((_offset + height) / LineHeight));
        var selected = SelectedRun;
        var selectedBrush = new SolidColorBrush(Palette.SelectedFill.Color, Palette.IsLight ? 0.8 : 0.45);
        var separator = new Pen(Palette.Separator, 1);

        // Backgrounds and the age bar, run by run.
        var firstRun = _runOfLine[first];
        for (var r = firstRun; r < result.Runs.Count && result.Runs[r].Start <= last; r++)
        {
            var run = result.Runs[r];
            var top = run.Start * LineHeight - _offset;
            var bottom = run.End * LineHeight - _offset;
            var box = new Rect(0, top, width, bottom - top);
            if (selected is not null && run.Start == selected.Start && run.Commit == selected.Commit)
                ctx.FillRectangle(selectedBrush, box);
            else if (r == _hoverRun)
                ctx.FillRectangle(Palette.SubtleFill, new Rect(0, top, blameRight, bottom - top));
            ctx.FillRectangle(AgeBrush(run.Commit), new Rect(0, top, AgeBarWidth, bottom - top));
            if (run.Start > 0) ctx.DrawLine(separator, new Point(0, Math.Round(top) + 0.5), new Point(width, Math.Round(top) + 0.5));
            DrawRunLabel(ctx, run, top, bottom);
        }
        ctx.DrawLine(new Pen(Palette.Border, 1), new Point(blameRight + 0.5, 0), new Point(blameRight + 0.5, height));

        for (var i = first; i <= last; i++)
        {
            var line = result.Lines[i];
            var y = i * LineHeight - _offset;
            var number = Text(line.Number.ToString(CultureInfo.InvariantCulture), Palette.TextDim);
            ctx.DrawText(number, new Point(blameRight + NumberWidth - 8 - number.Width, y + 2));
            using (ctx.PushClip(new Rect(CodeLeft, y, Math.Max(0, width - CodeLeft), LineHeight)))
            {
                var text = Text(line.Text.Replace("\t", "    "), Palette.TextCode);
                SyntaxBrushes.Apply(text, line.Text, i < _syntax.Length ? _syntax[i] : null);
                ctx.DrawText(text, new Point(CodeLeft + 10 - _hOffset, y + 2));
            }
        }
    }

    /// <summary>
    /// Who and when on the run's first line, why on its second (or after who, for a one-line run). A run that starts
    /// above the view keeps its label in sight at the top while any of it shows.
    /// </summary>
    private void DrawRunLabel(DrawingContext ctx, BlameRun run, double top, double bottom)
    {
        var c = run.Commit;
        var y = Math.Max(top, Math.Min(0, bottom - LineHeight * Math.Min(run.Count, 2)));
        var left = AgeBarWidth + 8;
        var right = AgeBarWidth + BlameWidth - 8;
        using var _ = ctx.PushClip(new Rect(AgeBarWidth, top, BlameWidth, bottom - top));

        var centre = new Point(left + AvatarSize / 2, y + LineHeight / 2);
        if (!c.IsUncommitted && Avatars?.GetValueOrDefault(c.AuthorEmail.ToLowerInvariant()) is { } avatar)
        {
            var rect = new Rect(left, centre.Y - AvatarSize / 2, AvatarSize, AvatarSize);
            using (ctx.PushGeometryClip(new EllipseGeometry(rect))) ctx.DrawImage(avatar, rect);
        }
        else
        {
            var fill = c.IsUncommitted ? Palette.Accent : new SolidColorBrush(HslColor.FromHsl(AvatarIdentity.Hue(c.AuthorEmail), 0.45, 0.42).ToRgb());
            ctx.DrawEllipse(fill, null, centre, AvatarSize / 2, AvatarSize / 2);
            var initials = UiText(c.IsUncommitted ? "" : AvatarIdentity.Initials(c.AuthorName), 7.5, Brushes.White, _uiBold);
            ctx.DrawText(initials, new Point(centre.X - initials.Width / 2, centre.Y - initials.Height / 2));
        }

        var who = c.IsUncommitted ? "You" : c.AuthorName;
        var date = UiText(c.IsUncommitted ? "not committed" : c.AuthorDate.LocalDateTime.ToString("d MMM yyyy", CultureInfo.CurrentCulture), 11, Palette.TextDim, _ui);
        var dateX = right - date.Width;
        ctx.DrawText(date, new Point(dateX, y + (LineHeight - date.Height) / 2));
        var nameLeft = left + AvatarSize + 6;
        var maxName = Math.Max(1, dateX - 8 - nameLeft);
        var subject = c.IsUncommitted ? "Not committed yet" : c.Summary;
        if (run.Count == 1)
        {
            var line = UiText($"{who} · {subject}", 11.5, Palette.TextSecondary, _ui, maxName);
            ctx.DrawText(line, new Point(nameLeft, y + (LineHeight - line.Height) / 2));
            return;
        }
        var name = UiText(who, 11.5, Palette.TextStrong, _uiBold, maxName);
        ctx.DrawText(name, new Point(nameLeft, y + (LineHeight - name.Height) / 2));
        var why = UiText(subject, 11.5, Palette.TextMuted, _ui, Math.Max(1, right - nameLeft));
        ctx.DrawText(why, new Point(nameLeft, y + LineHeight + (LineHeight - why.Height) / 2));
    }

    /// <summary>Newer runs get a warmer, stronger bar; lines not committed yet get the accent colour.</summary>
    private IBrush AgeBrush(BlameCommit commit)
    {
        if (commit.IsUncommitted) return Palette.Accent;
        var t = _age.GetValueOrDefault(commit);
        Color from = Palette.Separator.Color, to = Palette.MergeBase.Color;
        static byte Mix(byte a, byte b, double t) => (byte)Math.Round(a + (b - a) * t);
        return new SolidColorBrush(Color.FromRgb(Mix(from.R, to.R, t), Mix(from.G, to.G, t), Mix(from.B, to.B, t)));
    }

    private FormattedText Text(string text, IBrush brush) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, _mono, FontSize, brush);

    private static FormattedText UiText(string text, double size, IBrush brush, Typeface typeface, double maxWidth = 0)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, size, brush);
        if (maxWidth > 0)
        {
            ft.MaxTextWidth = maxWidth;
            ft.MaxLineCount = 1;
            ft.Trimming = TextTrimming.CharacterEllipsis;
        }
        return ft;
    }
}
