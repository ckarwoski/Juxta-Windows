using Juxta.Core;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI.Dispatching;

namespace Juxta;

/// <summary>
/// State shared by every view in one comparison window: the two documents, the diff result, and font metrics.
/// Used on the window's thread only.
/// </summary>
internal sealed class Presentation(DispatcherQueue queue)
{
    internal readonly record struct Segment(IntRange Rows, RowKind Kind);

    /// <summary>Longer line pairs can take up to the diff's time limit each, so they are diffed in the background.</summary>
    private const int BackgroundLength = 1_500;
    public const double TextInset = 8;

    public TextDocument? Left { get; private set; }
    public TextDocument? Right { get; private set; }
    public DiffResult Result { get; private set; } = DiffResult.Empty;
    /// <summary>Runs of rows of one kind that differ, for the change map.</summary>
    public List<Segment> Segments { get; private set; } = [];
    public int? CurrentHunk { get; set; }
    /// <summary>Changes whenever rows may show something else, so views know to drop what they cached.</summary>
    public int Version { get; private set; }

    private DiffOptions _options = Preferences.Options;
    /// <summary>
    /// Highlights depend on the options too, not just the result, so changing them drops the cache right away
    /// instead of waiting for the new comparison.
    /// </summary>
    public DiffOptions Options
    {
        get => _options;
        set { if (value != _options) { _options = value; ResetInlineChanges(); } }
    }

    // Documents and result

    public TextDocument? Document(Side side) => side == Side.Left ? Left : Right;

    /// <summary>
    /// The result must never refer to lines a document lacks, so until the documents are compared again they are
    /// shown unaligned.
    /// </summary>
    public void SetDocument(Side side, TextDocument? document)
    {
        if (side == Side.Left) Left = document; else Right = document;
        SetResult(Unaligned());
    }

    public DiffResult Unaligned() => Comparator.Passthrough(Left?.Lines.Length ?? 0, Right?.Lines.Length ?? 0);

    /// <summary>Only the name changes, so the result stays.</summary>
    public void Rename(Side side, string name)
    {
        if (side == Side.Left) Left = Left is null ? null : Left with { Name = name };
        else Right = Right is null ? null : Right with { Name = name };
    }

    /// <summary>Swapping mirrors the result, which stays valid for the swapped documents.</summary>
    public void Swap()
    {
        (Left, Right) = (Right, Left);
        SetResult(new([.. Result.Rows.Select(row => new DiffRow(row.Right, row.Left, row.Kind switch
        {
            RowKind.Inserted => RowKind.Deleted, RowKind.Deleted => RowKind.Inserted, var kind => kind,
        }))], Result.Hunks)
        {
            ChangedLines = Result.ChangedLines, DeletedLines = Result.InsertedLines, InsertedLines = Result.DeletedLines,
            IsApproximate = Result.IsApproximate,
        });
    }

    public void SetResult(DiffResult result)
    {
        Result = result;
        CurrentHunk = null;
        ResetInlineChanges();
        var segments = new List<Segment>();
        foreach (var hunk in result.Hunks)
        {
            for (int start = hunk.Start, row = start + 1; start < hunk.End; row++)
            {
                if (row < hunk.End && result.Rows[row].Kind == result.Rows[start].Kind) continue;
                segments.Add(new(new(start, row), result.Rows[start].Kind));
                start = row;
            }
        }
        Segments = segments;
    }

    /// <summary>The line shown in the row, or null on a filler row.</summary>
    public string? Line(int row, Side side) =>
        Document(side) is { } document && row >= 0 && row < Result.Rows.Length && Result.Rows[row].Line(side) is >= 0 and var line
            ? document.Lines[line] : null;

    // Changes within lines

    private readonly Dictionary<int, InlineChanges?> _inline = [];
    private readonly HashSet<int> _inlinePending = [];
    private bool _inlineRunning;
    /// <summary>Changes whenever the documents, result or options do, so late answers for stale rows are dropped.</summary>
    private int _inlineGeneration;
    /// <summary>Called with a row whose changes arrived from the background.</summary>
    public event Action<int>? InlineChangesArrived;
    /// <summary>The rows on screen, which are diffed first.</summary>
    public Func<IntRange> VisibleRows { get; set; } = () => default;

    /// <summary>
    /// The changed parts of a modified row, or null if there are none to show. Short pairs are diffed right away;
    /// long ones return null until a background diff finishes.
    /// </summary>
    public InlineChanges? InlineChanges(int row)
    {
        if (_inline.TryGetValue(row, out var known)) return known;
        if (LinePair(row) is not var (left, right)) return null;
        if (left.Length + right.Length >= BackgroundLength)
        {
            if (_inlinePending.Add(row)) StartInlineRequest();
            return null;
        }
        return _inline[row] = Comparator.GetInlineChanges(left, right, Options);
    }

    public bool IsInlinePending(int row) => _inlinePending.Contains(row);

    private (string, string)? LinePair(int row) => Result.Rows[row].Kind == RowKind.Changed
        && Line(row, Side.Left) is { } left && Line(row, Side.Right) is { } right ? (left, right) : null;

    private void ResetInlineChanges()
    {
        Version++;
        _inlineGeneration++;
        _inline.Clear();
        _inlinePending.Clear();
    }

    /// <summary>
    /// Starts diffing the pending row nearest the screen, unless a diff is running. Rows more than a screen away
    /// wait, so this is called again on scrolling.
    /// </summary>
    public void StartInlineRequest()
    {
        if (_inlineRunning || NextInlineRow() is not int row || LinePair(row) is not var (left, right)) return;
        int generation = _inlineGeneration;
        var options = Options;
        _inlineRunning = true;
        Task.Run(() =>
        {
            var changes = Comparator.GetInlineChanges(left, right, options);
            queue.TryEnqueue(() =>
            {
                _inlineRunning = false;
                if (generation == _inlineGeneration)
                {
                    _inlinePending.Remove(row);
                    _inline[row] = changes;
                    if (changes is not null) InlineChangesArrived?.Invoke(row);
                }
                StartInlineRequest();
            });
        });
    }

    /// <summary>Visible rows top down, then outward up to a screen either side.</summary>
    private int? NextInlineRow()
    {
        if (_inlinePending.Count == 0) return null;
        var visible = VisibleRows();
        for (int row = visible.Start; row < visible.End; row++)
            if (_inlinePending.Contains(row)) return row;
        for (int distance = 1; distance <= visible.Length + 1; distance++)
        {
            if (_inlinePending.Contains(visible.End - 1 + distance)) return visible.End - 1 + distance;
            if (_inlinePending.Contains(visible.Start - distance)) return visible.Start - distance;
        }
        return null;
    }

    // Text metrics, in device-independent pixels

    public TextStyle Style { get; private set; } = new();
    public CanvasTextFormat TextFormat { get; private set; } = null!;
    public CanvasTextFormat GutterFormat { get; private set; } = null!;
    /// <summary>Labels the badges for invisible characters; a label must fit in as many columns as it has characters.</summary>
    public CanvasTextFormat BadgeFormat { get; private set; } = null!;
    /// <summary>Set on every layout; null when ligatures are wanted.</summary>
    public CanvasTypography? Typography { get; private set; }
    public double LineHeight { get; private set; } = 18;
    /// <summary>From the top of a row to the text baseline.</summary>
    public double Baseline { get; private set; } = 13;
    public double CharWidth { get; private set; } = 8;
    public double DigitWidth { get; private set; } = 7;
    /// <summary>From the baseline up to the middle of lowercase letters, where whitespace marks go.</summary>
    public double MiddleRise { get; private set; } = 4;

    /// <summary>Rows are a whole number of pixels tall at <paramref name="scale"/>, so there are no seams between them.</summary>
    public void SetTextStyle(TextStyle style, double scale)
    {
        Version++;
        Style = style;
        CanvasTextFormat?[] replaced = [TextFormat, GutterFormat, BadgeFormat];
        var device = CanvasDevice.GetSharedDevice();
        var format = style.Format(style.EffectiveSize);
        double ascent, descent;
        using (var sample = new CanvasTextLayout(device, new string('0', 100), format, 0, 0))
        {
            CharWidth = sample.LayoutBounds.Width / 100;
            ascent = sample.LineMetrics[0].Baseline;
            descent = sample.LineMetrics[0].Height - ascent;
        }
        LineHeight = Math.Ceiling((ascent + descent + format.FontSize * style.ExtraSpacing) * scale) / scale;
        Baseline = Math.Round(((LineHeight - ascent - descent) / 2 + ascent) * scale) / scale;
        MiddleRise = format.FontSize * 0.26;
        // Whatever fonts a line falls back to, its baseline stays put.
        format.LineSpacingMode = CanvasLineSpacingMode.Uniform;
        format.LineSpacing = (float)LineHeight;
        format.LineSpacingBaseline = (float)Baseline;
        format.IncrementalTabStop = (float)(CharWidth * 4);
        format.Options = CanvasDrawTextOptions.EnableColorFont;
        TextFormat = format;

        GutterFormat = style.Format(style.EffectiveSize - 0.75);
        GutterFormat.FontWeight = new(400);
        GutterFormat.FontStyle = Windows.UI.Text.FontStyle.Normal;
        GutterFormat.HorizontalAlignment = CanvasHorizontalAlignment.Right;
        GutterFormat.VerticalAlignment = CanvasVerticalAlignment.Center;
        using (var digits = new CanvasTextLayout(device, new string('0', 100), GutterFormat, 0, 0))
            DigitWidth = digits.LayoutBounds.Width / 100;
        BadgeFormat = style.Format(style.EffectiveSize * 0.65);
        BadgeFormat.HorizontalAlignment = CanvasHorizontalAlignment.Center;
        BadgeFormat.VerticalAlignment = CanvasVerticalAlignment.Center;
        foreach (var old in replaced) old?.Dispose();

        Typography?.Dispose();
        Typography = null;
        if (style.Ligatures) return;
        // Coding fonts draw -> and != as ligatures or contextual alternates.
        Typography = new();
        foreach (var feature in new[]
        {
            CanvasTypographyFeatureName.StandardLigatures, CanvasTypographyFeatureName.ContextualLigatures,
            CanvasTypographyFeatureName.ContextualAlternates,
        }) Typography.AddFeature(feature, 0);
    }
}
