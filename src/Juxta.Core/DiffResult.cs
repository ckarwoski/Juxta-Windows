namespace Juxta.Core;

public sealed record DiffOptions
{
    /// <summary>Treat runs of whitespace as a single space and ignore leading and trailing whitespace.</summary>
    public bool IgnoreWhitespace { get; init; }
    public bool IgnoreCase { get; init; }
    /// <summary>Compare timer and uptime values in show output (<c>00:12:44</c>, <c>1w2d</c>) as equal; see <see cref="Timers"/>.</summary>
    public bool IgnoreTimers { get; init; }

    public static readonly DiffOptions Default = new();

    public bool IgnoresAny => IgnoreWhitespace || IgnoreCase || IgnoreTimers;
}

/// <summary>A half-open range of rows, lines or UTF-16 offsets.</summary>
public readonly record struct IntRange(int Start, int End)
{
    public int Length => End - Start;
    public bool IsEmpty => End <= Start;
    public bool Contains(int value) => value >= Start && value < End;

    internal IntRange Clamped(int count)
    {
        int start = Math.Clamp(Start, 0, count);
        return new(start, Math.Clamp(End, start, count));
    }

    public override string ToString() => $"{Start}..<{End}";
}

public enum RowKind : byte { Same, Changed, Deleted, Inserted }

public enum Side { Left, Right }

/// <summary>
/// One visual row of the side-by-side view. Line indices are -1 where that side has no line
/// (a filler row opposite an insertion or deletion).
/// </summary>
public readonly record struct DiffRow(int Left, int Right, RowKind Kind)
{
    public int Line(Side side) => side == Side.Left ? Left : Right;
}

public sealed class DiffResult(DiffRow[] rows, IntRange[] hunks)
{
    public static readonly DiffResult Empty = new([], []);

    public DiffRow[] Rows { get; } = rows;
    /// <summary>The contiguous runs of non-identical rows.</summary>
    public IntRange[] Hunks { get; } = hunks;
    public int ChangedLines { get; init; }
    public int DeletedLines { get; init; }
    public int InsertedLines { get; init; }
    /// <summary>
    /// The comparison hit its time limit, so some regions that could have matched are shown as changes.
    /// </summary>
    public bool IsApproximate { get; init; }

    public bool IsIdentical => Hunks.Length == 0;

    /// <summary>Index of the first hunk whose rows start at or after <paramref name="row"/>.</summary>
    public int FirstHunkAtOrAfter(int row)
    {
        int lo = 0, hi = Hunks.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (Hunks[mid].Start < row) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    /// <summary>Index of the hunk containing <paramref name="row"/>, if any.</summary>
    public int? HunkContaining(int row)
    {
        int next = FirstHunkAtOrAfter(row + 1);
        return next > 0 && Hunks[next - 1].Contains(row) ? next - 1 : null;
    }

    /// <summary>
    /// The first and last of one side's lines shown in <paramref name="rows"/>, or null when they
    /// are all fillers on that side.
    /// </summary>
    public (int First, int Last)? LinesIn(IntRange rows, Side side)
    {
        rows = rows.Clamped(Rows.Length);
        int first = rows.Start, last = rows.End - 1;
        while (first <= last && Rows[first].Line(side) < 0) first++;
        while (last >= first && Rows[last].Line(side) < 0) last--;
        return first <= last ? (Rows[first].Line(side), Rows[last].Line(side)) : null;
    }

    /// <summary>
    /// The rows from the first to the last showing any of one side's lines <paramref name="firstLine"/>
    /// to <paramref name="lastLine"/> (inclusive), or null when none of them is shown.
    /// </summary>
    public IntRange? RowsShowing(int firstLine, int lastLine, Side side)
    {
        bool Shows(DiffRow row) => row.Line(side) >= firstLine && row.Line(side) <= lastLine && row.Line(side) >= 0;
        int first = Array.FindIndex(Rows, Shows);
        return first < 0 ? null : new IntRange(first, Array.FindLastIndex(Rows, Shows) + 1);
    }
}

/// <summary>UTF-16 ranges that differ within a pair of changed lines.</summary>
public sealed record InlineChanges(IntRange[] Left, IntRange[] Right);
