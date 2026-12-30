using Juxta.Core;
using static Juxta.Core.TextSelection;

namespace Juxta.Core.Tests;

public class TextSelectionTests
{
    private static readonly string[] Left = ["interface Gi0/1", " ip address 10.1.1.1/24", "", " shutdown", "!"];
    private static readonly string[] Right = ["interface Gi0/1", " ip address 10.1.1.2/24", " description core", "", "!"];
    /// <summary>Row 2 is a filler on the left, row 4 on the right.</summary>
    private static readonly DiffResult Result = new([
        new(0, 0, RowKind.Same), new(1, 1, RowKind.Changed), new(-1, 2, RowKind.Inserted),
        new(2, 3, RowKind.Same), new(3, -1, RowKind.Deleted), new(4, 4, RowKind.Same)], [new(1, 3), new(4, 5)]);
    /// <summary>The same documents unaligned: line n of each side is in row n.</summary>
    private static readonly DiffResult Unaligned = Comparator.Passthrough(5, 5);

    private static TextSelection Select(int row, int offset, int toRow, int toOffset) => new(new(row, offset), new(toRow, toOffset));
    private static TextSelection LeftRows(int anchor, int head) => TextSelection.Rows(anchor, head, Result, Side.Left, Left);
    private static TextSelection RightRows(int anchor, int head) => TextSelection.Rows(anchor, head, Result, Side.Right, Right);
    private static string LeftText(TextSelection selection) => selection.GetText(Result, Side.Left, Left);
    private static string RightText(TextSelection selection) => selection.GetText(Result, Side.Right, Right);
    private static SavedLines? SaveLeft(TextSelection selection) => selection.Save(Result, Side.Left, Left);
    private static Span Part(int start, int end, bool through) => new(new(start, end), through);

    [Fact]
    public void StartAndEndAreOrdered()
    {
        var backward = Select(3, 2, 1, 5);
        Assert.Equal(new(1, 5), backward.Start);
        Assert.Equal(new(3, 2), backward.End);
        Assert.Equal(4, Select(1, 9, 1, 4).Start.Offset);
        Assert.True(Select(1, 4, 1, 4).IsEmpty);
        Assert.False(backward.IsEmpty);
    }

    [Fact]
    public void CopiesText()
    {
        Assert.Equal("address", LeftText(Select(1, 4, 1, 11)));
        Assert.Equal("10.1.1.1/24", LeftText(Select(1, 23, 1, 12)));
        Assert.Equal("", LeftText(Select(1, 4, 1, 4)));
        // Row 2 is a filler on the left; row 3 is an empty line.
        Assert.Equal("10.1.1.1/24\n\n shutdown\n!", LeftText(Select(1, 12, 5, 1)));
        Assert.Equal("10.1.1.1/24\n\n shutdown\n!", LeftText(Select(5, 1, 1, 12)));
        // The same rows on the right skip row 4 instead.
        Assert.Equal("10.1.1.2/24\n description core\n\n!", RightText(Select(1, 12, 5, 1)));
    }

    [Fact]
    public void EndAtColumnZeroTakesTheBreakButNotTheLine()
    {
        Assert.Equal("interface Gi0/1\n", LeftText(Select(0, 0, 1, 0)));
        Assert.Equal("interface Gi0/1\n ip address 10.1.1.1/24\n\n", LeftText(Select(0, 0, 4, 0)));
        // From the end of a line, just the break.
        Assert.Equal("\n", LeftText(Select(0, 15, 1, 0)));
        // Ending on a filler row takes no break after the last line.
        Assert.Equal(" ip address 10.1.1.1/24", LeftText(Select(1, 0, 2, 0)));
    }

    [Fact]
    public void CopiesTheFileTextNotTheDisplay()
    {
        var rows = new DiffResult([new(0, 0, RowKind.Changed), new(1, 1, RowKind.Changed)], []);
        Assert.Equal("\tb\n65001:\u200B", Select(0, 1, 1, 7).GetText(rows, Side.Left, ["a\tb", "65001:\u200B100"]));
    }

    [Fact]
    public void WholeRowsMatchTheLinesTheyShow()
    {
        var all = LeftRows(0, 5);
        Assert.Equal((new Position(0, 0), new Position(5, 1)), (all.Anchor, all.Head));
        Assert.Equal(string.Join('\n', Left), LeftText(all));
        // Dragging up anchors at the end of the first row clicked.
        var up = RightRows(3, 1);
        Assert.Equal((new Position(3, 0), new Position(1, 0)), (up.Anchor, up.Head));
        Assert.Equal(new(4, 0), RightRows(1, 4).Head); // a filler row
        Assert.Equal(" ip address 10.1.1.2/24\n description core\n", RightText(RightRows(1, 4)));
        Assert.Equal(Left[1], LeftText(LeftRows(1, 1)));
        Assert.Equal(" ip address 10.1.1.1/24\n\n shutdown", LeftText(LeftRows(4, 1)));
    }

    [Fact]
    public void WholeRowsSelectEveryRowThroughItsLineEnd()
    {
        var rows = LeftRows(1, 3);
        Assert.True(rows.WholeRows);
        Assert.Null(rows.SpanInRow(0, 15));
        Assert.Equal(Part(0, 23, true), rows.SpanInRow(1, 23));
        Assert.Equal(Part(0, 0, true), rows.SpanInRow(3, 0));
        Assert.Null(rows.SpanInRow(4, 9));
        Assert.Equal(Part(0, 1, true), LeftRows(4, 5).SpanInRow(5, 1));
        Assert.Equal(" shutdown\n!", LeftText(LeftRows(4, 5)));
        // A single empty row is still a selection, and copies its (empty) line.
        Assert.False(LeftRows(3, 3).IsEmpty);
        Assert.Equal(Part(0, 0, true), LeftRows(3, 3).SpanInRow(3, 0));
        Assert.Equal("", LeftText(LeftRows(3, 3)));
        Assert.False(LeftRows(2, 2).IsEmpty);
        Assert.True(Select(3, 0, 3, 0).IsEmpty);
    }

    [Fact]
    public void HasTextAgreesWithText()
    {
        Assert.False(LeftRows(2, 2).HasText(Result, Side.Left, Left));
        var fillers = new DiffResult([new(0, 0, RowKind.Same), new(-1, 1, RowKind.Inserted), new(-1, 2, RowKind.Inserted)], [new(1, 3)]);
        Assert.False(Select(1, 0, 2, 0).HasText(fillers, Side.Left, ["a"]));
        Assert.True(Select(1, 0, 2, 1).HasText(fillers, Side.Right, ["a", "x", "y"]));
        foreach (var (side, lines) in new[] { (Side.Left, Left), (Side.Right, Right) })
            for (int first = 0; first < 6; first++)
                for (int last = 0; last < 6; last++)
                    foreach (var made in new[] { TextSelection.Rows(first, last, Result, side, lines), Select(first, 0, last, 0), Select(first, 3, last, 1) })
                        Assert.True(made.HasText(Result, side, lines) == (made.GetText(Result, side, lines).Length > 0), made.ToString());
    }

    [Fact]
    public void Spans()
    {
        var across = Select(3, 0, 1, 12);
        Assert.Null(across.SpanInRow(0, 15));
        Assert.Equal(Part(12, 23, true), across.SpanInRow(1, 23));
        Assert.Equal(Part(0, 0, true), across.SpanInRow(2, 0));
        // Ending at offset 0 selects nothing in the last row.
        Assert.Null(across.SpanInRow(3, 0));
        Assert.Null(across.SpanInRow(4, 9));
        Assert.Equal(Part(0, 0, true), Select(1, 4, 4, 3).SpanInRow(3, 0));
        Assert.Equal(Part(0, 3, false), Select(1, 4, 4, 3).SpanInRow(4, 9));
        Assert.Equal(Part(4, 11, false), Select(1, 4, 1, 11).SpanInRow(1, 23));
        Assert.Null(Select(1, 4, 1, 4).SpanInRow(1, 23));
        // From the end of a line, only its break; offsets past the end are clamped.
        Assert.Equal(Part(15, 15, true), Select(0, 15, 1, 2).SpanInRow(0, 15));
        Assert.Equal(Part(23, 23, true), Select(1, 30, 2, 0).SpanInRow(1, 23));
    }

    [Fact]
    public void SavedWholeRowsStayWholeRows()
    {
        var saved = SaveLeft(LeftRows(3, 3))!.Value;
        Assert.Equal(new(new(2, 0), new(2, 0), true), saved);
        var restored = TextSelection.Restore(saved, Unaligned, Side.Left)!.Value;
        Assert.Equal(TextSelection.Rows(2, 2, Unaligned, Side.Left, Left), restored);
        Assert.False(restored.IsEmpty);
        // Dragged up over a filler: the restored rows are the lines', anchored at the bottom.
        var up = LeftRows(3, 1);
        var savedUp = SaveLeft(up)!.Value;
        var restoredUp = TextSelection.Restore(savedUp, Unaligned, Side.Left)!.Value;
        Assert.Equal(TextSelection.Rows(2, 1, Unaligned, Side.Left, Left), restoredUp);
        Assert.Equal(LeftText(up), restoredUp.GetText(Unaligned, Side.Left, Left));
        Assert.Equal(up, TextSelection.Restore(savedUp, Result, Side.Left));
        // Only a filler on this side: nothing to keep.
        Assert.Null(RightRows(4, 4).Save(Result, Side.Right, Right));
    }

    [Fact]
    public void SavedSelectionRestoresTheSameLinesInANewResult()
    {
        var backward = Select(4, 3, 1, 12);
        var saved = SaveLeft(backward)!.Value;
        Assert.Equal(new(new(3, 3), new(1, 12)), saved);
        var restored = TextSelection.Restore(saved, Unaligned, Side.Left)!.Value;
        Assert.Equal(Select(3, 3, 1, 12), restored);
        Assert.Equal(LeftText(backward), restored.GetText(Unaligned, Side.Left, Left));
        Assert.Equal(backward, TextSelection.Restore(saved, Result, Side.Left));
        var oneLine = Select(1, 4, 1, 11).Save(Result, Side.Right, Right)!.Value;
        Assert.Equal(Select(1, 4, 1, 11), TextSelection.Restore(oneLine, Unaligned, Side.Right));
    }

    [Fact]
    public void SavedEndsOnFillerRowsMoveToTheLinesTheySelect()
    {
        string Restored(SavedLines saved) => TextSelection.Restore(saved, Unaligned, Side.Left)!.Value.GetText(Unaligned, Side.Left, Left);
        // A start on the filler moves to the start of line 2.
        var from = SaveLeft(Select(2, 0, 4, 3))!.Value;
        Assert.Equal(new(2, 0), from.Anchor);
        Assert.Equal("\n sh", LeftText(Select(2, 0, 4, 3)));
        Assert.Equal("\n sh", Restored(from));
        // An end on the filler moves to the end of line 1, so no break is added.
        var to = SaveLeft(Select(1, 12, 2, 0))!.Value;
        Assert.Equal(new(1, 23), to.Head);
        Assert.Equal("10.1.1.1/24", Restored(to));
    }

    [Fact]
    public void NothingToSaveWithoutSelectedText()
    {
        Assert.Null(SaveLeft(Select(2, 0, 2, 0)));
        Assert.Null(SaveLeft(Select(1, 5, 1, 5)));
        Assert.Null(Select(4, 0, 4, 3).Save(Result, Side.Right, Right));
        // From the end of line 1 to the filler after it: no text.
        Assert.Null(SaveLeft(Select(1, 23, 2, 0)));
        // Lines the new result doesn't show.
        Assert.Null(TextSelection.Restore(new(new(7, 0), new(9, 1)), Result, Side.Left));
    }

    [Fact]
    public void RangesOfEachUnit()
    {
        static (int, int) Range(Unit unit, int offset)
        {
            var range = RangeOf(unit, new(1, offset), Left[1]);
            Assert.Equal((1, 1), (range.Start.Row, range.End.Row));
            return (range.Start.Offset, range.End.Offset);
        }
        Assert.Equal((4, 4), Range(Unit.Character, 4));
        Assert.Equal((23, 23), Range(Unit.Character, 40));
        Assert.Equal((12, 23), Range(Unit.Word, 15));
        Assert.Equal((1, 3), Range(Unit.Word, 2));
        // Past the end, the last word; a space is a word of its own.
        Assert.Equal((12, 23), Range(Unit.Word, 23));
        Assert.Equal((0, 1), Range(Unit.Word, 0));
        Assert.Equal((0, 23), Range(Unit.Line, 7));
        Assert.Equal((0, 23), Range(Unit.Row, 7));
        // Filler rows and empty lines have only offset 0.
        foreach (var unit in Enum.GetValues<Unit>())
        {
            Assert.Equal(new(new(2, 0), new(2, 0)), RangeOf(unit, new(2, 5), null));
            Assert.Equal(new(new(3, 0), new(3, 0)), RangeOf(unit, new(3, 5), ""));
        }
    }

    [Fact]
    public void Extending()
    {
        static PositionRange At(int row, int offset) => new(new(row, offset), new(row, offset));
        static PositionRange Word(int row, int offset, string line) => RangeOf(Unit.Word, new(row, offset), line);
        static PositionRange Line(int row, string line) => RangeOf(Unit.Line, new(row, 0), line);
        Assert.Equal(Select(1, 4, 3, 0), Extend(At(1, 4), At(3, 0)));
        Assert.Equal(Select(1, 4, 0, 2), Extend(At(1, 4), At(0, 2)));
        Assert.True(Extend(At(1, 4), At(1, 4)).IsEmpty);

        // By words, the first word stays selected.
        var word = Word(1, 15, Left[1]);
        Assert.Equal("10.1.1.1/24", LeftText(Extend(word, Word(1, 20, Left[1]))));
        Assert.Equal(Select(1, 23, 1, 1), Extend(word, Word(1, 2, Left[1])));
        Assert.Equal("10.1.1.1/24\n\n shutdown", LeftText(Extend(word, Word(4, 3, Left[3]))));
        // A shift-click by characters from a word keeps the word too.
        Assert.Equal("address 10.1.1.1/24", LeftText(Extend(word, At(1, 4))));

        Assert.Equal(Select(3, 0, 4, 9), Extend(Line(3, Left[2]), Line(4, Left[3])));
        Assert.Equal(" ip address 10.1.1.1/24\n", LeftText(Extend(Line(3, Left[2]), Line(1, Left[1]))));
        // Rows extend the same way, then select whole rows from anchor to head.
        var rows = Extend(new(new(1, 0), new(2, 0)), RangeOf(Unit.Row, new(0, 0), Left[0]));
        Assert.Equal(LeftRows(2, 0), LeftRows(rows.Anchor.Row, rows.Head.Row));
    }
}
