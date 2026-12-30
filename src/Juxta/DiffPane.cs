using System.Numerics;
using Juxta.Core;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using static Juxta.Core.TextSelection;

namespace Juxta;

/// <summary>
/// Draws one side of the comparison, line numbers included. Only the rows on screen are drawn, so drawing cost
/// doesn't depend on file size. The window owns the scroll position, which both sides share.
/// </summary>
internal sealed partial class DiffPane : UserControl
{
    private readonly CanvasControl _canvas = new() { UseSharedDevice = true };
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _autoscroll;
    private CompareWindow _window = null!;
    private Presentation _presentation = null!;
    public Side Side { get; private set; }

    public DiffPane()
    {
        Content = _canvas;
        IsTabStop = true;
        ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateY | ManipulationModes.TranslateInertia;
        UseSystemFocusVisuals = true;
        FocusVisualPrimaryThickness = new(2);
        FocusVisualMargin = new(1);
        _canvas.Draw += (_, args) => Draw(args.DrawingSession);
        _canvas.CreateResources += (_, _) => ClearLayouts();
        // A canvas keeps itself alive through its parent unless it's removed.
        Unloaded += (_, _) => { ClearLayouts(); _canvas.RemoveFromVisualTree(); };
        _autoscroll = DispatcherQueue.CreateTimer();
        _autoscroll.Interval = TimeSpan.FromMilliseconds(16);
        _autoscroll.Tick += (_, _) => DragTo(_dragPoint);
        GotFocus += (_, _) => { _window.PaneFocused(this); Redraw(); };
        LostFocus += (_, _) => Redraw();
        ContextFlyout = MakeContextMenu();
    }

    public void Attach(CompareWindow window, Side side)
    {
        (_window, _presentation, Side) = (window, window.Presentation, side);
    }

    public void Redraw() => _canvas.Invalidate();

    /// <summary>Call after the documents, result, font or colors change.</summary>
    public void Refresh()
    {
        _canvas.ClearColor = _window.Palette.Background;
        Redraw();
        if (FrameworkElementAutomationPeer.FromElement(this) is DiffPanePeer peer) peer.RowsChanged();
    }

    // Geometry

    /// <summary>Left padding plus room for the widest sign.</summary>
    private double SignColumn => 6 + _presentation.DigitWidth * 1.2;

    public double GutterWidth => _presentation.Document(Side) is not { } document ? 0
        : Math.Ceiling(SignColumn + Math.Max(3, document.Lines.Length.ToString().Length) * _presentation.DigitWidth + 14);

    /// <summary>The width text can show in, right of the line numbers.</summary>
    public double TextWidth => Math.Max(0, ActualWidth - GutterWidth);

    /// <summary>The width needed to show every line whole.</summary>
    public double ContentWidth => _presentation.Document(Side) is { } document
        ? Presentation.TextInset * 2 + document.MaxColumns * _presentation.CharWidth : 0;

    private double OffsetX => _window.OffsetX(Side);

    public IntRange VisibleRows
    {
        get
        {
            double height = _presentation.LineHeight, top = _window.OffsetY;
            int count = _presentation.Document(Side) is null ? 0 : _presentation.Result.Rows.Length;
            int first = Math.Clamp((int)(top / height), 0, count);
            return new(first, Math.Clamp((int)Math.Ceiling((top + ActualHeight) / height), first, count));
        }
    }

    // Laying out lines

    /// <summary>How a row's line is laid out. Drawing and hit testing both use it, so a click lands on the character under it.</summary>
    private sealed class RowLayout : IDisposable
    {
        /// <summary>The columns of a long line that were laid out, or null for the whole line.</summary>
        public required IntRange? Columns { get; init; }
        /// <summary>Marks for invisible characters, on rows that differ; null when there are none.</summary>
        public required Invisibles.Layout? Invisibles { get; init; }
        /// <summary>The slice, with badged characters replaced by spaces.</summary>
        public required string Display { get; init; }
        public required CanvasTextLayout Text { get; init; }
        public required double CharWidth { get; init; }
        public required bool IsPlainAscii { get; init; }

        public int Start => Columns?.Start ?? 0;
        /// <summary>Where the laid-out text starts, from the left edge of the line's text area.</summary>
        public double OriginX => Presentation.TextInset + Start * CharWidth;

        /// <summary>
        /// x of an index in the display string, from <see cref="OriginX"/>. In printable ASCII every character is
        /// one column of the monospaced font; asking DirectWrite is only needed for the rest.
        /// </summary>
        public double Offset(int index) => IsPlainAscii ? index * CharWidth
            : Display.Length == 0 ? 0
            : index >= Display.Length ? Text.GetCaretPosition(Display.Length - 1, true).X : Text.GetCaretPosition(index, false).X;

        /// <summary>x of an offset in the line; offsets outside the slice go to its edges.</summary>
        public double X(int lineOffset)
        {
            int index = Columns is { } columns ? Math.Clamp(lineOffset, columns.Start, columns.End) - Start : lineOffset;
            return OriginX + Offset(Invisibles?.DisplayOffset(index) ?? index);
        }

        /// <summary>The offset in the line at x, the inverse of <see cref="X"/>, clamped to the line's length.</summary>
        public int LineOffset(double x, HitTest.Rounding rounding, int length)
        {
            double local = x - OriginX;
            int index;
            if (IsPlainAscii) index = HitTest.OffsetAt(local, CharWidth, Display.Length, rounding);
            else if (local <= 0 || Display.Length == 0) index = 0;
            else if (local >= Offset(Display.Length)) index = Display.Length;
            else
            {
                Text.HitTest((float)local, 1, out var region, out bool trailing);
                index = region.CharacterIndex + (trailing && rounding == HitTest.Rounding.NearestEdge ? region.CharacterCount : 0);
            }
            if (Invisibles is not null) index = HitTest.SourceOffset(index, Invisibles, rounding);
            return Math.Min(Start + index, length);
        }

        public void Dispose() => Text.Dispose();
    }

    private readonly Dictionary<int, RowLayout> _layouts = [];
    private int _layoutVersion = -1;

    private void ClearLayouts()
    {
        foreach (var layout in _layouts.Values) layout.Dispose();
        _layouts.Clear();
    }

    private RowLayout Layout(int row, string text)
    {
        var p = _presentation;
        if (_layoutVersion != p.Version || _layouts.Count > 500)
        {
            ClearLayouts();
            _layoutVersion = p.Version;
        }
        var columns = VisibleColumns(text);
        if (_layouts.TryGetValue(row, out var known))
        {
            if (known.Columns == columns) return known;
            known.Dispose();
        }
        var shaped = columns is { } slice ? text[slice.Start..slice.End] : text;
        // Invisibles are marked only on rows that differ: there they can explain the difference, elsewhere they
        // would be clutter.
        var invisibles = p.Result.Rows[row].Kind == RowKind.Same ? null
            : Invisibles.GetLayout(shaped, atLineEnd: columns is null || columns.Value.End == text.Length);
        var display = WithoutBreaks(invisibles?.Display ?? shaped);
        var layout = new CanvasTextLayout(CanvasDevice.GetSharedDevice(), display, p.TextFormat, 0, 0);
        if (p.Typography is not null && display.Length > 0) layout.SetTypography(0, display.Length, p.Typography);
        return _layouts[row] = new()
        {
            Columns = columns, Invisibles = invisibles, Display = display, Text = layout, CharWidth = p.CharWidth,
            IsPlainAscii = IsPlain(display),
        };
    }

    private static bool IsPlain(string text) => !text.AsSpan().ContainsAnyExceptInRange(' ', '~');

    /// <summary>DirectWrite would start a new line at these characters, which are inside a line here.</summary>
    private static string WithoutBreaks(string text)
    {
        ReadOnlySpan<char> breaks = "\u000B\u000C\u0085\u2028\u2029";
        if (text.AsSpan().IndexOfAny(breaks) < 0) return text;
        return string.Concat(text.Select(c => c is '\u000B' or '\u000C' or '\u0085' or '\u2028' or '\u2029' ? ' ' : c));
    }

    /// <summary>
    /// The columns of a long line worth laying out, or null for all of it: laying out a huge line is slow. Only
    /// printable ASCII qualifies, where each character is exactly one column. Cut at multiples of 64 columns, so
    /// scrolling sideways doesn't lay out every row again at each step.
    /// </summary>
    private IntRange? VisibleColumns(string text)
    {
        if (text.Length <= 1_000 || !IsPlain(text)) return null;
        double width = _presentation.CharWidth;
        int first = Math.Clamp((int)(OffsetX / width) / 64 * 64 - 64, 0, text.Length);
        int last = (int)Math.Min(text.Length, ((long)((OffsetX + TextWidth) / width) / 64 + 2) * 64);
        return new(first, Math.Max(first, last));
    }

    // Drawing

    private void Draw(CanvasDrawingSession session)
    {
        var p = _presentation;
        var palette = _window.Palette;
        if (p.Document(Side) is not { } document) return;
        var visible = VisibleRows;
        double height = p.LineHeight, top = _window.OffsetY, gutter = GutterWidth, width = ActualWidth;
        double Y(int row) => row * height - top;
        var selectionColor = HasFocus ? palette.Selection : palette.UnfocusedSelection;

        // Row backgrounds, across the line numbers too. A fully selected line fills its row, so a block of rows
        // reads as a block; part of a line fills just its columns.
        var fillers = new List<Rect>();
        for (int row = visible.Start; row < visible.End; row++)
        {
            var kind = p.Result.Rows[row].Kind;
            if (p.Result.Rows[row].Line(Side) < 0)
            {
                int end = row + 1;
                while (end < visible.End && p.Result.Rows[end].Line(Side) < 0) end++;
                fillers.Add(new(0, Y(row), width, (end - row) * height));
                row = end - 1;
                continue;
            }
            var span = SelectedSpan(row);
            bool whole = IsWhole(span);
            if (whole) session.FillRectangle(new Rect(0, Y(row), width, height), selectionColor);
            else
            {
                if (kind != RowKind.Same && !palette.IsHighContrast)
                    session.FillRectangle(new Rect(0, Y(row), width, height), palette.Row(kind));
                if (span is not null) session.FillRectangle(new Rect(0, Y(row), gutter, height), selectionColor);
            }
        }
        DrawFillers(session, fillers, palette);

        for (int row = visible.Start; row < visible.End; row++)
        {
            int line = p.Result.Rows[row].Line(Side);
            if (line >= 0) DrawNumber(session, row, line, Y(row), gutter, palette);
        }
        session.DrawLine((float)gutter - 0.5f, 0, (float)gutter - 0.5f, (float)ActualHeight, palette.Separator);

        using (session.CreateLayer(1, new Rect(gutter, 0, Math.Max(0, width - gutter), ActualHeight)))
        {
            for (int row = visible.Start; row < visible.End; row++)
                if (p.Line(row, Side) is { Length: > 0 } text) DrawText(session, row, text, gutter - OffsetX, Y(row), palette, selectionColor);
                else if (SelectedSpan(row) is { } span && !IsWhole(span)) DrawSpan(session, gutter, width, Y(row), selectionColor);
        }

        // Outline the change most recently navigated to.
        if (p.CurrentHunk is int current && current < p.Result.Hunks.Length)
        {
            var hunk = p.Result.Hunks[current];
            session.FillRectangle(new Rect(0, Y(hunk.Start), width, 1.5), palette.Accent);
            session.FillRectangle(new Rect(0, Y(hunk.End) - 1.5, width, 1.5), palette.Accent);
        }
    }

    private static bool IsWhole(Span? span) => span is { ThroughLineEnd: true, Offsets.Start: 0 };

    private void DrawSpan(CanvasDrawingSession session, double left, double right, double y, Color color) =>
        session.FillRectangle(new Rect(left, y, Math.Max(right - left, 0), _presentation.LineHeight), color);

    /// <summary>Hatching that scrolls with the rows and is continuous across them.</summary>
    private void DrawFillers(CanvasDrawingSession session, List<Rect> areas, Palette palette)
    {
        if (areas.Count == 0) return;
        foreach (var area in areas) session.FillRectangle(area, palette.Filler);
        var shapes = areas.Select(area => CanvasGeometry.CreateRectangle(session, area)).ToArray();
        using var clip = CanvasGeometry.CreateGroup(session, shapes);
        using (session.CreateLayer(1, clip))
        {
            const double spacing = 7;
            double phase = spacing - _window.OffsetY % spacing, bottom = ActualHeight;
            for (double c = phase - spacing; c <= ActualWidth + bottom; c += spacing)
                session.DrawLine((float)c, 0, (float)(c - bottom), (float)bottom, palette.FillerHatch, 1);
        }
        foreach (var shape in shapes) shape.Dispose();
    }

    private void DrawNumber(CanvasDrawingSession session, int row, int line, double y, double gutter, Palette palette)
    {
        var p = _presentation;
        var color = SelectedSpan(row) is not null ? palette.SelectedText : palette.LineNumber;
        session.DrawText((line + 1).ToString(), new Rect(0, y, gutter - 8, p.LineHeight), color, p.GutterFormat);
        DrawSign(session, p.Result.Rows[row].Kind, new((float)((6 + SignColumn) / 2), (float)(y + p.LineHeight / 2)),
            (float)(p.DigitWidth * 0.9), color);
    }

    /// <summary>
    /// What happened to this side's line, as in a unified diff, so the kind doesn't rest on color alone. Drawn as
    /// strokes: at this size a font's ~ is barely taller than its −.
    /// </summary>
    private static void DrawSign(CanvasDrawingSession session, RowKind kind, Vector2 center, float size, Color color)
    {
        float half = size / 2, stroke = Math.Max(1.5f, size * 0.16f);
        using var style = new CanvasStrokeStyle { StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round };
        if (kind is RowKind.Inserted or RowKind.Deleted)
            session.DrawLine(center.X - half, center.Y, center.X + half, center.Y, color, stroke, style);
        if (kind == RowKind.Inserted)
            session.DrawLine(center.X, center.Y - half, center.X, center.Y + half, color, stroke, style);
        if (kind != RowKind.Changed) return;
        // One full sine period, tall enough to read as a wave, not a dash.
        var previous = center with { X = center.X - half };
        for (int step = 1; step <= 16; step++)
        {
            float t = step / 16f;
            var next = new Vector2(center.X - half + size * t, center.Y - size * 0.28f * MathF.Sin(2 * MathF.PI * t));
            session.DrawLine(previous, next, color, stroke, style);
            previous = next;
        }
    }

    private void DrawText(CanvasDrawingSession session, int row, string text, double left, double y, Palette palette, Color selectionColor)
    {
        var p = _presentation;
        var layout = Layout(row, text);
        var span = SelectedSpan(row);
        bool whole = IsWhole(span);
        double origin = left + layout.OriginX, height = p.LineHeight;
        var kind = p.Result.Rows[row].Kind;

        // On a changed row, only trailing whitespace that differs from the other side's is marked, so unchanged
        // spaces don't look changed.
        if (layout.Invisibles?.TrailingStart is int trailing && !whole && (kind != RowKind.Changed || TrailingWhitespaceDiffers(row)))
        {
            double start = layout.Offset(trailing), end = layout.Offset(layout.Display.Length);
            var area = new Rect(origin + start, y + 1, Math.Max(0, end - start), height - 2);
            session.FillRectangle(area, palette.TrailingWhitespace);
            if (palette.IsHighContrast) session.DrawRectangle(area, palette.Text, 1);
        }
        if (kind == RowKind.Changed && !whole && p.InlineChanges(row) is { } inline)
        {
            foreach (var range in Side == Side.Left ? inline.Left : inline.Right)
            {
                // Highlights that lie wholly outside the slice are skipped.
                if (layout.Columns is { } columns && (range.End < columns.Start || range.Start > columns.End)) continue;
                double start = layout.X(range.Start), end = layout.X(range.End);
                var area = new Rect(left + start, y + 1, Math.Max(end - start, 2), height - 2);
                session.FillRectangle(area, palette.Highlight);
                if (palette.IsHighContrast)
                    session.DrawRectangle(new Rect(area.X + 1, area.Y + 1, Math.Max(area.Width - 2, 1), area.Height - 2), palette.ChangedMarker, 2);
            }
        }
        Rect? selected = whole ? new Rect(0, y, ActualWidth, height) : null;
        if (span is { } part && !whole)
        {
            double start = left + layout.X(part.Offsets.Start);
            double end = part.ThroughLineEnd ? ActualWidth : left + layout.X(part.Offsets.End);
            selected = new Rect(start, y, Math.Max(end - start, 0), height);
            session.FillRectangle(selected.Value, selectionColor);
        }
        session.DrawTextLayout(layout.Text, (float)origin, (float)y, palette.Text);
        if (selected is { } area2 && palette.SelectedText != palette.Text)
        {
            using (session.CreateLayer(1, area2))
            {
                session.FillRectangle(area2, selectionColor);
                session.DrawTextLayout(layout.Text, (float)origin, (float)y, palette.SelectedText);
            }
        }
        if (layout.Invisibles is { } invisibles) DrawInvisibles(session, layout, invisibles, origin, y, palette);
    }

    /// <summary>
    /// Faint marks for whitespace, and badges for characters that draw nothing. Badges cover the spaces put in
    /// their place in the display string.
    /// </summary>
    private void DrawInvisibles(CanvasDrawingSession session, RowLayout layout, Invisibles.Layout invisibles, double origin,
        double y, Palette palette)
    {
        var p = _presentation;
        float middle = (float)(y + p.Baseline - p.MiddleRise);
        using var round = new CanvasStrokeStyle { StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round };
        foreach (var marker in invisibles.Markers)
        {
            float start = (float)(origin + layout.Offset(marker.Range.Start)), end = (float)(origin + layout.Offset(marker.Range.End));
            if (end < 0 || start > ActualWidth) continue;
            float center = (start + end) / 2;
            switch (marker.Kind)
            {
                case Invisibles.MarkerKind.Tab:
                    // An arrow spanning the tab, with its head at the tab stop.
                    float head = Math.Min(3, (end - start) / 3), left = start + 2, right = Math.Max(end - 2, left + head);
                    session.DrawLine(left, middle, right, middle, palette.Invisible, 1, round);
                    session.DrawLine(right - head, middle - head, right, middle, palette.Invisible, 1, round);
                    session.DrawLine(right - head, middle + head, right, middle, palette.Invisible, 1, round);
                    break;
                case Invisibles.MarkerKind.Space:
                    session.FillCircle(center, middle, 1.25f, palette.Invisible);
                    break;
                case Invisibles.MarkerKind.UnusualSpace:
                    // A ring where a space would be, so it can't pass for a plain space.
                    session.DrawCircle(center, middle, 2, palette.Invisible, 1);
                    break;
                case Invisibles.MarkerKind.Badge:
                    var area = new Rect(start + 1, y + 2, Math.Max(0, end - start - 2), p.LineHeight - 4);
                    session.FillRoundedRectangle(area, 3, 3, palette.BadgeFill);
                    session.DrawRoundedRectangle(area, 3, 3, palette.Invisible, 0.5f);
                    session.DrawText(marker.Label, area, palette.Text, p.BadgeFormat);
                    break;
            }
        }
    }

    private bool TrailingWhitespaceDiffers(int row) =>
        _presentation.Line(row, Side.Left) is not { } left || _presentation.Line(row, Side.Right) is not { } right
        || Invisibles.TrailingWhitespace(left) != Invisibles.TrailingWhitespace(right);

    // Selection

    private TextSelection? _selection;
    public TextSelection? Selection
    {
        get => _selection;
        private set
        {
            if (_selection == value) return;
            _selection = value;
            Redraw();
            _window.SelectionChanged();
        }
    }

    private bool HasFocus => FocusState != FocusState.Unfocused && _window.IsActive;

    /// <summary>
    /// The selected part of the row's line, or null when none of it is selected. A filler row inside the
    /// selection counts as selected, with an empty line.
    /// </summary>
    public Span? SelectedSpan(int row) =>
        _selection is { } selection && selection.Start.Row <= row && row <= selection.End.Row
            ? selection.SpanInRow(row, _presentation.Line(row, Side)?.Length ?? 0) : null;

    public void ClearSelection() => Selection = null;

    /// <summary>The selection as this side's lines: rows change with the result, lines don't.</summary>
    public SavedLines? SaveSelection() => _selection is { } selection && _presentation.Document(Side) is { } document
        ? selection.Save(_presentation.Result, Side, document.Lines) : null;

    /// <summary>Selects the same lines and columns in a new result for the same documents.</summary>
    public void RestoreSelection(SavedLines? saved) =>
        Selection = saved is { } lines ? TextSelection.Restore(lines, _presentation.Result, Side) : null;

    /// <summary>
    /// The mouse gesture that made the selection, so that dragging or shift-clicking goes on from it by the same
    /// unit. <c>Origin</c> is what the click that began it selected: extending keeps all of it.
    /// </summary>
    private sealed record Gesture(PositionRange Origin, Unit Unit, TextSelection? Made);

    private Gesture? _gesture;
    /// <summary>
    /// The gesture, while the selection is the one it made: once Select All, Escape or a new comparison has changed
    /// the selection, it is over.
    /// </summary>
    private Gesture? CurrentGesture => _gesture is not null && _selection is not null && _gesture.Made == _selection ? _gesture : null;

    private int RowAt(double y) => Math.Clamp((int)Math.Floor((y + _window.OffsetY) / _presentation.LineHeight), 0,
        Math.Max(_presentation.Result.Rows.Length - 1, 0));

    private bool IsBelowLastRow(double y) => y + _window.OffsetY >= _presentation.Result.Rows.Length * _presentation.LineHeight;

    /// <summary>
    /// The row and line offset at a point. Above the first row is the start of the first line and below the last
    /// row the end of the last, so dragging past either selects to there; a filler row has only offset 0.
    /// </summary>
    private Position PositionAt(Point point, HitTest.Rounding rounding)
    {
        int count = _presentation.Result.Rows.Length;
        if (count == 0 || point.Y + _window.OffsetY < 0) return new(0, 0);
        if (IsBelowLastRow(point.Y)) return new(count - 1, _presentation.Line(count - 1, Side)?.Length ?? 0);
        int row = RowAt(point.Y);
        if (_presentation.Line(row, Side) is not { Length: > 0 } text) return new(row, 0);
        return new(row, Layout(row, text).LineOffset(point.X - GutterWidth + OffsetX, rounding, text.Length));
    }

    private void SelectRows(int anchor, int head)
    {
        if (_presentation.Document(Side) is { } document)
            Selection = TextSelection.Rows(anchor, head, _presentation.Result, Side, document.Lines);
    }

    private PositionRange RowRange(int row) => RangeOf(Unit.Row, new(row, 0), _presentation.Line(row, Side));

    /// <summary>Whole rows from origin to target, keeping all of the origin, as a gesture in the line numbers.</summary>
    private void SelectRows(PositionRange origin, PositionRange target)
    {
        var ends = Extend(origin, target);
        SelectRows(ends.Anchor.Row, ends.Head.Row);
        _gesture = new(origin, Unit.Row, _selection);
    }

    /// <summary>
    /// What a unit covers at a point. A word is the one under the point; for the others, the nearer edge between
    /// characters counts.
    /// </summary>
    private PositionRange UnitAt(Unit unit, Point point)
    {
        var position = PositionAt(point, unit == Unit.Word ? HitTest.Rounding.CharacterUnder : HitTest.Rounding.NearestEdge);
        return RangeOf(unit, position, _presentation.Line(position.Row, Side));
    }

    private void Select(PositionRange origin, PositionRange target, Unit unit)
    {
        Selection = Extend(origin, target);
        _gesture = new(origin, unit, _selection);
    }

    /// <summary>
    /// In the line numbers, a click selects the row, a double-click the change, and a shift-click extends by rows.
    /// In the text, a click selects nothing (there's no caret, but a shift-click goes on from it), a double-click a
    /// word and a triple-click the line.
    /// </summary>
    private void Press(Point point, int clicks, bool shift)
    {
        if (_presentation.Document(Side) is null || _presentation.Result.Rows.Length == 0) return;
        // A click in the empty space below the last row selects nothing.
        if (!shift && IsBelowLastRow(point.Y))
        {
            ClearSelection();
            return;
        }
        if (point.X < GutterWidth)
        {
            int row = RowAt(point.Y);
            if (shift && _selection is { } rows)
                SelectRows(CurrentGesture?.Origin ?? new(rows.Anchor, rows.Anchor), RowRange(row));
            else if (clicks == 2 && _presentation.Result.HunkContaining(row) is int hunk)
            {
                var change = _presentation.Result.Hunks[hunk];
                var range = new PositionRange(RowRange(change.Start).Start, RowRange(change.End - 1).End);
                SelectRows(range, range);
            }
            else SelectRows(RowRange(row), RowRange(row));
            return;
        }
        if (shift && _selection is { } selection)
        {
            // By characters, from what the gesture that made the selection first took. Whole rows become
            // characters, from the start of the first or, going back past it, the end of the last.
            var origin = selection.WholeRows ? new PositionRange(selection.Start, selection.End)
                : CurrentGesture?.Origin ?? new(selection.Anchor, selection.Anchor);
            Select(origin, UnitAt(Unit.Character, point), Unit.Character);
            return;
        }
        var unit = shift ? Unit.Character : clicks switch { 1 => Unit.Character, 2 => Unit.Word, _ => Unit.Line };
        var clicked = UnitAt(unit, point);
        Select(clicked, clicked, unit);
    }

    public bool CanCopy => _selection is { } selection && _presentation.Document(Side) is { } document
        && selection.HasText(_presentation.Result, Side, document.Lines);

    public string SelectedText => _selection is { IsEmpty: false } selection && _presentation.Document(Side) is { } document
        ? selection.GetText(_presentation.Result, Side, document.Lines) : "";

    /// <summary>Copies the file's text: tabs and invisible characters copy as themselves.</summary>
    public void Copy()
    {
        // Selected filler rows have nothing to copy, so the clipboard keeps what it has.
        if (!CanCopy) return;
        var data = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        // Windows programs expect CR LF between lines of text on the clipboard.
        data.SetText(SelectedText.Replace("\n", "\r\n"));
        try
        {
            Clipboard.SetContent(data);
            Clipboard.Flush();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            Native.Beep(); // another program has the clipboard open
        }
    }

    public void SelectAll()
    {
        if (_presentation.Document(Side) is not null && _presentation.Result.Rows.Length > 0)
            SelectRows(0, _presentation.Result.Rows.Length - 1);
    }

    private MenuFlyout MakeContextMenu()
    {
        MenuFlyoutItem Item(string text, string glyph, Action action)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            item.Click += (_, _) => action();
            return item;
        }
        var copy = Item("Copy", "\uE8C8", Copy);
        var selectAll = Item("Select all", "\uE8B3", SelectAll);
        var menu = new MenuFlyout();
        menu.Items.Add(copy);
        menu.Items.Add(Item("Paste here", "\uE77F", () => _ = _window.PasteInto(Side)));
        menu.Items.Add(selectAll);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Open file here…", "\uE8E5", () => _ = _window.ChooseFile(Side)));
        menu.Opening += (_, _) =>
        {
            copy.IsEnabled = CanCopy;
            selectAll.IsEnabled = _presentation.Document(Side) is not null;
        };
        return menu;
    }

    // Mouse, pen and touch

    private Point _dragPoint, _lastClick;
    private long _lastClickTime;
    private int _clicks;
    private bool _dragging;

    protected override void OnPointerPressed(PointerRoutedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus(FocusState.Pointer);
        var point = e.GetCurrentPoint(this);
        // Touch scrolls; a double tap selects a word.
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch || !point.Properties.IsLeftButtonPressed) return;
        double scale = XamlRoot.RasterizationScale;
        var (width, height) = Native.DoubleClickSize;
        long now = Environment.TickCount64;
        bool again = now - _lastClickTime <= Native.GetDoubleClickTime()
            && Math.Abs(point.Position.X - _lastClick.X) * scale <= width && Math.Abs(point.Position.Y - _lastClick.Y) * scale <= height;
        _clicks = again ? _clicks + 1 : 1;
        (_lastClick, _lastClickTime) = (point.Position, now);
        Press(point.Position, _clicks, e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift));
        _dragging = CapturePointer(e.Pointer);
        _dragPoint = point.Position;
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerRoutedEventArgs e)
    {
        base.OnPointerMoved(e);
        var point = e.GetCurrentPoint(this).Position;
        if (!_dragging)
        {
            var shape = _presentation.Document(Side) is not null && point.X >= GutterWidth ? InputSystemCursorShape.IBeam : InputSystemCursorShape.Arrow;
            if ((ProtectedCursor as InputSystemCursor)?.CursorShape != shape) ProtectedCursor = InputSystemCursor.Create(shape);
            return;
        }
        if (point == _dragPoint) return;
        _dragPoint = point;
        DragTo(point);
        // Held still past an edge, a drag keeps scrolling.
        if (Overshoot(point) == default) _autoscroll.Stop();
        else if (!_autoscroll.IsRunning) _autoscroll.Start();
    }

    private (double X, double Y) Overshoot(Point point)
    {
        static double Past(double value, double start, double end) => value < start ? value - start : value > end ? value - end : 0;
        double x = _gesture?.Unit == Unit.Row ? 0 : Past(point.X, GutterWidth, ActualWidth);
        return (x, Past(point.Y, 0, ActualHeight));
    }

    private void DragTo(Point point)
    {
        if (CurrentGesture is not { } gesture) return;
        var (x, y) = Overshoot(point);
        if (x != 0 || y != 0) _window.ScrollBy(Math.Clamp(x / 4, -40, 40), Math.Clamp(y / 4, -80, 80));
        if (gesture.Unit == Unit.Row) SelectRows(gesture.Origin, RowRange(RowAt(point.Y)));
        else Select(gesture.Origin, UnitAt(gesture.Unit, new(Math.Clamp(point.X, GutterWidth, ActualWidth), point.Y)), gesture.Unit);
    }

    protected override void OnPointerReleased(PointerRoutedEventArgs e)
    {
        base.OnPointerReleased(e);
        ReleasePointerCapture(e.Pointer);
    }

    protected override void OnPointerCaptureLost(PointerRoutedEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragging = false;
        _autoscroll.Stop();
    }

    protected override void OnPointerWheelChanged(PointerRoutedEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        _window.Wheel(e, this);
    }

    protected override void OnManipulationDelta(ManipulationDeltaRoutedEventArgs e)
    {
        base.OnManipulationDelta(e);
        if (e.PointerDeviceType == PointerDeviceType.Touch) _window.ScrollBy(-e.Delta.Translation.X, -e.Delta.Translation.Y);
    }

    protected override void OnDoubleTapped(DoubleTappedRoutedEventArgs e)
    {
        base.OnDoubleTapped(e);
        if (e.PointerDeviceType == PointerDeviceType.Touch) Press(e.GetPosition(this), 2, shift: false);
    }

    // Keyboard

    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        base.OnKeyDown(e);
        static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        bool control = Down(VirtualKey.Control), shift = Down(VirtualKey.Shift);
        if (e.KeyStatus.IsMenuKeyDown || control && e.Key is not (VirtualKey.Home or VirtualKey.End)) return;
        double line = _presentation.LineHeight, column = _presentation.CharWidth * 4;
        double page = Math.Max(line, ActualHeight - line * 2);
        switch (e.Key)
        {
            case VirtualKey.N or VirtualKey.J: _window.Navigate(forward: true); break;
            case VirtualKey.P or VirtualKey.K: _window.Navigate(forward: false); break;
            case VirtualKey.Down: _window.ScrollBy(0, line, animated: true); break;
            case VirtualKey.Up: _window.ScrollBy(0, -line, animated: true); break;
            case VirtualKey.Right: _window.ScrollBy(column, 0, animated: true); break;
            case VirtualKey.Left: _window.ScrollBy(-column, 0, animated: true); break;
            case VirtualKey.PageDown: _window.ScrollBy(0, page, animated: true); break;
            case VirtualKey.PageUp: _window.ScrollBy(0, -page, animated: true); break;
            case VirtualKey.Space: _window.ScrollBy(0, shift ? -page : page, animated: true); break;
            case VirtualKey.Home when control: _window.ScrollTo(y: 0); break;
            case VirtualKey.End when control: _window.ScrollTo(y: double.MaxValue); break;
            case VirtualKey.Home: _window.ScrollTo(x: 0); break;
            case VirtualKey.End: _window.ScrollTo(x: double.MaxValue); break;
            case VirtualKey.Escape: if (!_window.CancelWork()) ClearSelection(); break;
            default: return;
        }
        e.Handled = true;
    }

    // Accessibility

    protected override AutomationPeer OnCreateAutomationPeer() => new DiffPanePeer(this);

    /// <summary>What a screen reader says for the pane.</summary>
    internal string AccessibleName
    {
        get
        {
            var name = Side == Side.Left ? "Left" : "Right";
            return _presentation.Document(Side) is not { } document ? $"{name}: no file"
                : $"{name}: {document.Name}" + (document.Lines.Length == 0 ? ", empty file" : "");
        }
    }

    /// <summary>A row's line number, kind, text and, on modified rows, the highlighted parts.</summary>
    internal string AccessibleRow(int row)
    {
        var p = _presentation;
        if (p.Document(Side) is null || row >= p.Result.Rows.Length) return "";
        var kind = p.Result.Rows[row].Kind;
        if (p.Line(row, Side) is not { } text)
            return $"No line, {(kind == RowKind.Inserted ? "added" : "removed")} on the {(Side == Side.Left ? "right" : "left")}";
        // Saying "unchanged" on most rows would be noise.
        var change = kind switch { RowKind.Changed => ", modified", RowKind.Deleted => ", removed", RowKind.Inserted => ", added", _ => "" };
        var label = $"Line {p.Result.Rows[row].Line(Side) + 1}{change}: {(text.Length == 0 ? "blank" : Truncated(text, 300))}";
        if (kind != RowKind.Changed || p.InlineChanges(row) is not { } inline) return label;
        var parts = (Side == Side.Left ? inline.Left : inline.Right).Take(4)
            .Select(range => Truncated(text[range.Start..range.End].Trim(), 40)).Where(part => part.Length > 0).ToList();
        return parts.Count == 0 ? label : label + ". Changed: " + string.Join(", ", parts);
    }

    private static string Truncated(string text, int limit) => text.Length > limit ? text[..limit] + "…" : text;

    /// <summary>The row's place, from the pane's top-left corner.</summary>
    internal Rect RowArea(int row)
    {
        double top = Math.Max(0, row * _presentation.LineHeight - _window.OffsetY);
        double bottom = Math.Min(ActualHeight, (row + 1) * _presentation.LineHeight - _window.OffsetY);
        return new(0, top, ActualWidth, Math.Max(0, bottom - top));
    }
}
