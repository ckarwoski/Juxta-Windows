namespace Juxta.Core;

/// <summary>
/// Selected text in one pane, from an anchor (where the drag started) to a head (where it is now). Positions
/// are rows of the result and UTF-16 offsets in that row's line on the pane's side, matching the
/// inline-change ranges. A whole-row selection is offset 0 of its first row to the end of its last row's
/// line, so drawing and copying have just one case, but it is marked <see cref="WholeRows"/> so that every
/// row in it, empty or not, draws as selected to the pane's edge.
///
/// As in a text box, the line break after a row is selected when the selection goes on past that row, and
/// copied as "\n". A selection that ends at offset 0 of a row takes none of that row's line, but does take
/// the break before it; one that ends on a filler row takes no break after the last line, like whole rows,
/// which copy without a final newline.
/// </summary>
public readonly record struct TextSelection
{
    /// <param name="Offset">UTF-16 offset in the row's line; ignored on filler rows.</param>
    public readonly record struct Position(int Row, int Offset) : IComparable<Position>
    {
        public int CompareTo(Position other) => (Row, Offset).CompareTo((other.Row, other.Offset));
        public static bool operator <(Position a, Position b) => a.CompareTo(b) < 0;
        public static bool operator >(Position a, Position b) => a.CompareTo(b) > 0;
        public static bool operator <=(Position a, Position b) => a.CompareTo(b) <= 0;
        public static bool operator >=(Position a, Position b) => a.CompareTo(b) >= 0;
    }

    public readonly record struct PositionRange(Position Start, Position End);

    public Position Anchor { get; }
    public Position Head { get; }
    /// <summary>
    /// Selected by rows (in the gutter, or a whole change), not characters: every row from start to end is
    /// selected through its line end, even an empty one.
    /// </summary>
    public bool WholeRows { get; }

    public TextSelection(Position anchor, Position head) : this(anchor, head, false) { }

    private TextSelection(Position anchor, Position head, bool wholeRows) =>
        (Anchor, Head, WholeRows) = (anchor, head, wholeRows);

    /// <summary>
    /// Whole rows, either way round, as clicking and dragging in the line-number gutter selects them.
    /// </summary>
    public static TextSelection Rows(int anchorRow, int headRow, DiffResult result, Side side, string[] lines)
    {
        int Length(int row) => LineAt(row, result, side, lines)?.Length ?? 0;
        return headRow >= anchorRow
            ? new(new(anchorRow, 0), new(headRow, Length(headRow)), true)
            : new(new(anchorRow, Length(anchorRow)), new(headRow, 0), true);
    }

    public Position Start => Anchor <= Head ? Anchor : Head;
    public Position End => Anchor <= Head ? Head : Anchor;
    public bool IsEmpty => !WholeRows && Anchor == Head;

    /// <summary>The selected part of one row, for drawing.</summary>
    /// <param name="Offsets">UTF-16 offsets in the row's line.</param>
    /// <param name="ThroughLineEnd">
    /// The line break after the row is selected too, so the fill runs on to the pane's right edge and a block
    /// of rows reads as a block.
    /// </param>
    public readonly record struct Span(IntRange Offsets, bool ThroughLineEnd);

    /// <summary>
    /// The selected part of <paramref name="row"/>, whose line is <paramref name="lineLength"/> UTF-16 units
    /// long, or null when none of it is selected.
    /// </summary>
    public Span? SpanInRow(int row, int lineLength)
    {
        var (start, end) = (Start, End);
        if (row < start.Row || row > end.Row) return null;
        if (WholeRows) return new(new(0, lineLength), true);
        int lower = row == start.Row ? Math.Min(start.Offset, lineLength) : 0;
        if (row < end.Row) return new(new(lower, Math.Max(lower, lineLength)), true);
        int upper = Math.Min(end.Offset, lineLength);
        return lower < upper ? new(new(lower, upper), false) : null;
    }

    /// <summary>
    /// The selected text of the file on <paramref name="side"/> (<paramref name="lines"/> are its document's
    /// lines): filler rows are skipped and lines are joined with "\n". Taken from the lines, not the display
    /// string, so tabs and invisible characters copy as themselves.
    /// </summary>
    public string GetText(DiffResult result, Side side, string[] lines) =>
        string.Join('\n', SelectedParts(result, side, lines));

    /// <summary>
    /// Whether <see cref="GetText"/> would be anything but empty, without building it: false when only filler
    /// rows, or nothing but one empty line, are selected.
    /// </summary>
    public bool HasText(DiffResult result, Side side, string[] lines)
    {
        bool foundLine = false;
        foreach (var part in SelectedParts(result, side, lines))
        {
            // A second line brings a line break with it.
            if (foundLine || part.Length > 0) return true;
            foundLine = true;
        }
        return false;
    }

    /// <summary>The selected part of each line, leaving out filler rows.</summary>
    private IEnumerable<string> SelectedParts(DiffResult result, Side side, string[] lines)
    {
        var (start, end) = (Start, End);
        var rows = new IntRange(start.Row, end.Row + 1).Clamped(result.Rows.Length);
        for (int row = rows.Start; row < rows.End; row++)
        {
            if (LineAt(row, result, side, lines) is not { } line) continue;
            int lower = !WholeRows && row == start.Row ? Math.Min(start.Offset, line.Length) : 0;
            int upper = !WholeRows && row == end.Row ? Math.Min(end.Offset, line.Length) : line.Length;
            yield return lower < upper ? line[lower..upper] : "";
        }
    }

    // Extending

    /// <summary>What a click selects, and so what dragging after it extends the selection by.</summary>
    public enum Unit
    {
        /// <summary>A click or drag in the text.</summary>
        Character,
        /// <summary>A double-click in the text.</summary>
        Word,
        /// <summary>A triple-click in the text.</summary>
        Line,
        /// <summary>A click in the line-number gutter, which selects whole rows.</summary>
        Row,
    }

    /// <summary>
    /// The positions <paramref name="unit"/> covers in a row showing <paramref name="line"/> (null for a filler
    /// row): an empty range for a character, the word around the character (see <see cref="Words"/>), or the
    /// whole line for a line or a row. Offsets past the end of the line are clamped; a filler row has only
    /// offset 0.
    /// </summary>
    public static PositionRange RangeOf(Unit unit, Position position, string? line)
    {
        int length = line?.Length ?? 0, offset = Math.Clamp(position.Offset, 0, length);
        var range = unit switch
        {
            Unit.Character => new(offset, offset),
            Unit.Word => line is null ? default : Words.RangeAt(offset, line),
            _ => new IntRange(0, length),
        };
        return new(position with { Offset = range.Start }, position with { Offset = range.End });
    }

    /// <summary>
    /// Characters from <paramref name="origin"/>, what a gesture first selected, to <paramref name="target"/>,
    /// the same unit where the mouse is now. All of the origin stays selected, as when dragging after a
    /// double-click in a text box: going back past its start anchors at its end. For rows, pass the rows of
    /// the result to <see cref="Rows"/>.
    /// </summary>
    public static TextSelection Extend(PositionRange origin, PositionRange target) =>
        target.Start < origin.Start
            ? new(origin.End, target.Start)
            : new(origin.Start, origin.End > target.End ? origin.End : target.End);

    /// <summary>The line shown on <paramref name="side"/> in <paramref name="row"/>, or null on a filler row.</summary>
    public static string? LineAt(int row, DiffResult result, Side side, string[] lines)
    {
        if ((uint)row >= (uint)result.Rows.Length) return null;
        int index = result.Rows[row].Line(side);
        return index >= 0 ? lines[index] : null;
    }

    // Recompute

    /// <summary>A position as one side's line and an offset in it.</summary>
    public readonly record struct LinePosition(int Line, int Offset);

    /// <summary>
    /// The selection in terms of one side's lines, to keep it across a recompute: rows change with the result,
    /// lines don't.
    /// </summary>
    public readonly record struct SavedLines(LinePosition Anchor, LinePosition Head, bool WholeRows = false);

    /// <summary>
    /// The selection as <paramref name="side"/>'s lines, or null when it selects nothing there. An end on a
    /// filler row moves to the nearest edge of the lines it selects (the start of the next line, or the end of
    /// the previous one), which copies the same text.
    /// </summary>
    public SavedLines? Save(DiffResult result, Side side, string[] lines)
    {
        var (start, end) = (Start, End);
        if (result.LinesIn(new(start.Row, end.Row + 1), side) is not { } shown) return null;
        // On a line, `line` is the line it is on; on a filler row, the line next to it.
        LinePosition At(Position position, int line, int fillerOffset) =>
            new(line, LineAt(position.Row, result, side, lines) is null
                ? fillerOffset : Math.Min(position.Offset, lines[line].Length));
        var first = At(start, shown.First, 0);
        var last = At(end, shown.Last, lines[shown.Last].Length);
        if (!WholeRows && (first.Line, first.Offset).CompareTo((last.Line, last.Offset)) >= 0) return null;
        return Anchor <= Head ? new(first, last, WholeRows) : new(last, first, WholeRows);
    }

    /// <summary>
    /// The same lines and offsets in a new result for the same documents, or null when the result doesn't show
    /// them.
    /// </summary>
    public static TextSelection? Restore(SavedLines saved, DiffResult result, Side side)
    {
        bool forward = saved.Anchor.Line <= saved.Head.Line;
        var (first, last) = forward ? (saved.Anchor, saved.Head) : (saved.Head, saved.Anchor);
        // A side's lines appear in order, so the first row shows `first` and the last `last`.
        if (result.RowsShowing(first.Line, last.Line, side) is not { } rows) return null;
        var start = new Position(rows.Start, first.Offset);
        var end = new Position(rows.End - 1, last.Offset);
        return forward ? new(start, end, saved.WholeRows) : new(end, start, saved.WholeRows);
    }
}
