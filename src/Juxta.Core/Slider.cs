namespace Juxta.Core;

/// <summary>
/// Moves each run of inserted or deleted lines to where a reader expects it. A run can often slide up
/// or down because the lines at its edges are equal: a block deleted between two <c>!</c> separators
/// can take the <c>!</c> above it or its own <c>!</c> below. The diff is equally minimal either way,
/// so this only picks the boundary, like git's <c>xdl_change_compact</c> with its indent heuristic.
///
/// For each run, all positions it can slide to are tried, preferring in order:
/// 1. lining up with a change on the other side, so a replacement stays one hunk;
/// 2. ending on a separator (<c>!</c>, <c>}</c>, <c>end</c>, <c>exit</c>, <c>exit-address-family</c>,
///    <c>end-policy</c>, <c>end-set</c>, <c>next</c>, blank) indented no deeper than the first
///    non-blank line, which is indented no deeper than the line after it, i.e. covering whole config
///    blocks, functions or paragraphs. Leading blank lines are the gap before a blank-separated block;
/// 3. git's indent heuristic: boundaries next to blank lines and at shallow indents score better, and
///    ones that cut into a deeper-indented body score worse.
/// Ties go to the position furthest down, as in git.
/// </summary>
internal static class Slider
{
    public static List<Match> Slide(List<Match> matches, int[] a, int[] b, string[] left, string[] right)
    {
        if (matches.Count == a.Length && matches.Count == b.Length) return matches;
        // changed[k + 1] is line k, with an unchanged sentinel at each end.
        var changedA = Flags(a.Length);
        var changedB = Flags(b.Length);
        foreach (var match in matches)
        {
            changedA[match.A + 1] = false;
            changedB[match.B + 1] = false;
        }
        new Compactor(a, left, changedA, changedB).Run();
        new Compactor(b, right, changedB, changedA).Run();

        // Sliding keeps the unchanged lines of the two sides equal, in step.
        var result = new List<Match>(matches.Count);
        int i = 0, j = 0;
        while (true)
        {
            while (i < a.Length && changedA[i + 1]) i++;
            while (j < b.Length && changedB[j + 1]) j++;
            if (i == a.Length || j == b.Length) return result;
            result.Add(new(i++, j++));
        }
    }

    private static bool[] Flags(int count)
    {
        var flags = new bool[count + 2];
        Array.Fill(flags, true, 1, count);
        return flags;
    }

    /// <summary>
    /// Lines Start to End of one side, all changed, between two unchanged lines (or the ends of the
    /// file). Groups may be empty, so the n-th group of each side sits between the same pair of
    /// matched lines.
    /// </summary>
    private struct Group
    {
        public int Start, End;

        public bool Next(bool[] flags)
        {
            if (End == flags.Length - 2) return false;
            Start = End + 1;
            End = Start;
            while (flags[End + 1]) End++;
            return true;
        }

        public void Previous(bool[] flags)
        {
            End = Start - 1;
            Start = End;
            while (flags[Start]) Start--;
        }
    }

    /// <summary>
    /// Slides the groups of one side (after xdiff's xdl_change_compact). <paramref name="other"/> is
    /// only read, to know where the other side's changes are.
    /// </summary>
    private sealed class Compactor(int[] ids, string[] lines, bool[] changed, bool[] other)
    {
        private Group _g, _go;

        private bool SlideUp()
        {
            if (_g.Start <= 0 || ids[_g.Start - 1] != ids[_g.End - 1]) return false;
            _g.Start--;
            _g.End--;
            changed[_g.Start + 1] = true;
            changed[_g.End + 1] = false;
            while (changed[_g.Start]) _g.Start--;
            return true;
        }

        private bool SlideDown()
        {
            if (_g.End >= ids.Length || ids[_g.Start] != ids[_g.End]) return false;
            changed[_g.Start + 1] = false;
            changed[_g.End + 1] = true;
            _g.Start++;
            _g.End++;
            while (changed[_g.End + 1]) _g.End++;
            return true;
        }

        public void Run()
        {
            while (changed[_g.End + 1]) _g.End++;
            while (other[_go.End + 1]) _go.End++;
            do
            {
                if (_g.End > _g.Start) Place();
            } while (_g.Next(changed) && _go.Next(other));
        }

        private void Place()
        {
            // Slide up, then down as far as possible, merging any groups bumped into, until the group
            // stops growing.
            int size, earliestEnd, endMatchingOther;
            do
            {
                size = _g.End - _g.Start;
                endMatchingOther = -1;
                while (SlideUp()) _go.Previous(other);
                earliestEnd = _g.End;
                if (_go.End > _go.Start) endMatchingOther = _g.End;
                while (SlideDown())
                {
                    _go.Next(other);
                    if (_go.End > _go.Start) endMatchingOther = _g.End;
                }
            } while (size != _g.End - _g.Start);

            // The group is at its lowest position, so only upward moves remain.
            if (_g.End == earliestEnd) return;
            int target = _g.End;
            if (endMatchingOther != -1) target = endMatchingOther;
            else
            {
                Score? best = null;
                // Positions a whole group-length apart look alike; git's bounds.
                for (int end = Math.Max(earliestEnd, Math.Max(_g.End - size - 1, _g.End - 100)); end <= _g.End; end++)
                {
                    var score = new Score(lines, end - size, end);
                    if (best is { } b && b.IsBetterThan(score)) continue;
                    best = score;
                    target = end;
                }
            }
            while (_g.End > target)
            {
                SlideUp();
                _go.Previous(other);
            }
        }
    }

    // Scoring

    private static readonly HashSet<string> Separators =
        ["", "!", "}", "end", "exit", "exit-address-family", "end-policy", "end-set", "next"];

    /// <summary>Columns of leading whitespace (tabs to multiples of 8), or -1 for a blank line.</summary>
    private static int Indent(string line)
    {
        int columns = 0;
        foreach (char c in line)
        {
            switch (c)
            {
                case ' ': columns++; break;
                case '\t': columns += 8 - columns % 8; break;
                case '\v' or '\f' or '\r': break;
                default: return Math.Min(columns, 200);
            }
        }
        return -1;
    }

    /// <summary>How good a position for the group Start to End is.</summary>
    private struct Score
    {
        /// <summary>Rule 2 (see <see cref="Slider"/>) holds.</summary>
        private readonly bool _wholeBlock;
        private int _penalty, _indent;

        public Score(string[] lines, int start, int end)
        {
            _wholeBlock = IsWholeBlock(lines, start, end);
            Add(lines, start);
            Add(lines, end);
        }

        /// <summary>
        /// Rule 2. Leading blank lines count as the gap before the block, so a blank-separated block can
        /// take its own blank line rather than the previous block's closer. A closer deeper than the
        /// block's first line (a nested <c>end</c> or <c>  !</c>) closes an inner block, not this one.
        ///
        /// (Whether the line above is a separator doesn't matter: if it isn't, the group can't slide up,
        /// and one line down, if it can go there, is also a whole block and scores better.)
        /// </summary>
        private static bool IsWholeBlock(string[] lines, int start, int end)
        {
            int head = start;
            while (head < end - 1 && Indent(lines[head]) < 0) head++;
            int first = Indent(lines[head]);
            int second = head + 1 < lines.Length ? Indent(lines[head + 1]) : -1;
            int closer = Indent(lines[end - 1]);
            return Separators.Contains(Text.TrimSpaces(lines[end - 1])) && first >= 0
                && (second < 0 || first <= second) && (closer < 0 || closer <= first);
        }

        public readonly bool IsBetterThan(Score other)
        {
            if (_wholeBlock != other._wholeBlock) return _wholeBlock;
            // git's weighting: total indent of the lines after the splits matters most.
            return 60 * _indent.CompareTo(other._indent) + _penalty - other._penalty < 0;
        }

        /// <summary>
        /// git's measure_split + score_add_split for the boundary just above line
        /// <paramref name="split"/>: blank lines around it are good (especially above), and a line more
        /// indented than the one before (cutting into a body) or a dedent is bad.
        /// </summary>
        private void Add(string[] lines, int split)
        {
            const int maxBlanks = 20;
            int at = split < lines.Length ? Indent(lines[split]) : -1;
            int preBlank = 0, preIndent = -1;
            for (int k = split - 1; k >= 0; k--)
            {
                preIndent = Indent(lines[k]);
                if (preIndent >= 0) break;
                if (++preBlank == maxBlanks) { preIndent = 0; break; }
            }
            int postBlank = 0, postIndent = -1;
            for (int k = split + 1; k < lines.Length; k++)
            {
                postIndent = Indent(lines[k]);
                if (postIndent >= 0) break;
                if (++postBlank == maxBlanks) { postIndent = 0; break; }
            }

            if (preIndent == -1 && preBlank == 0) _penalty += 1; // start of file
            if (split >= lines.Length) _penalty += 21; // end of file
            int blanksAfter = at == -1 ? 1 + postBlank : 0;
            int blanks = preBlank + blanksAfter;
            _penalty += -30 * blanks + 6 * blanksAfter;
            int effective = at != -1 ? at : postIndent;
            _indent += effective;
            if (effective == -1 || preIndent == -1 || effective == preIndent) return;
            if (effective > preIndent) _penalty += blanks > 0 ? 10 : -4;
            else if (postIndent != -1 && postIndent > effective) _penalty += blanks > 0 ? 17 : 24;
            else _penalty += blanks > 0 ? 17 : 23;
        }
    }
}
