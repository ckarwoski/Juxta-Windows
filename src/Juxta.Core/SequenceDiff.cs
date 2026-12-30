using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Juxta.Core;

/// <summary>A pair of indices where <c>a[A] == b[B]</c> in the computed alignment.</summary>
public readonly record struct Match(int A, int B);

public static class SequenceDiff
{
    /// <summary>
    /// Aligns two sequences of interned tokens and returns the matched index pairs in increasing order.
    ///
    /// With <paramref name="patience"/>, lines that occur exactly once on each side are used as anchors
    /// to split the input into small independent regions (this keeps huge, mostly-unique inputs like
    /// routing tables fast and produces readable hunks). Each region is then solved with Myers' O(ND)
    /// bisection. If <paramref name="timeLimit"/> (seconds) is exceeded, the remaining unsolved regions
    /// are reported as unmatched.
    /// </summary>
    public static List<Match> Matches(int[] a, int[] b, bool patience = true, double timeLimit = 5) =>
        Align(a, b, patience, timeLimit).Matches;

    /// <summary>
    /// Like <see cref="Matches"/>, but also reports whether the time limit (or cancellation) cut the
    /// search short, in which case the alignment is valid but not minimal.
    /// </summary>
    public static (List<Match> Matches, bool TimedOut) Align(
        int[] a, int[] b, bool patience = true, double timeLimit = 5, CancellationToken cancellation = default)
    {
        var differ = new Differ(a, b, Deadline.After(timeLimit), cancellation);
        differ.Run(patience);
        return (differ.Out, differ.TimedOut);
    }

    /// <summary>
    /// The longest subsequence of <paramref name="candidates"/> (ordered by A) that also increases in
    /// B, found by patience sorting.
    /// </summary>
    internal static List<Match> LongestIncreasingRun(List<Match> candidates)
    {
        if (candidates.Count == 0) return [];
        var tails = new List<int>();
        var previous = new int[candidates.Count];
        for (int k = 0; k < candidates.Count; k++)
        {
            int lo = 0, hi = tails.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (candidates[tails[mid]].B < candidates[k].B) lo = mid + 1; else hi = mid;
            }
            previous[k] = lo > 0 ? tails[lo - 1] : -1;
            if (lo == tails.Count) tails.Add(k); else tails[lo] = k;
        }
        var run = new List<Match>(tails.Count);
        for (int k = tails[^1]; k >= 0; k = previous[k]) run.Add(candidates[k]);
        run.Reverse();
        return run;
    }
}

internal static class Deadline
{
    /// <summary>The <see cref="Stopwatch"/> timestamp <paramref name="seconds"/> from now.</summary>
    public static long After(double seconds) =>
        Stopwatch.GetTimestamp() + (long)(Math.Max(0, seconds) * Stopwatch.Frequency);
}

internal sealed class Differ(int[] a, int[] b, long deadline, CancellationToken cancellation)
{
    public List<Match> Out { get; } = new(Math.Min(a.Length, b.Length));

    /// <summary>
    /// Set only when a region is left unsolved because the deadline passed (or the comparison was cancelled).
    /// </summary>
    public bool TimedOut { get; private set; }

    private bool PastDeadline
    {
        get
        {
            if (!TimedOut && (Stopwatch.GetTimestamp() > deadline || cancellation.IsCancellationRequested))
                TimedOut = true;
            return TimedOut;
        }
    }

    private enum TaskKind { Patience, Myers, Matches, Check, KeepBetter }

    /// <summary>
    /// Work still to do, last first. Regions nest one level per anchor (and per Myers split), which on
    /// some inputs is deeper than a thread's stack allows, so they're queued here rather than solved
    /// recursively. For Matches, ALo and BLo are the first pair and Extra how many there are; for Check
    /// and KeepBetter, Extra is where the region's matches start in Out.
    /// </summary>
    private readonly record struct Work(
        TaskKind Kind, int ALo = 0, int AHi = 0, int BLo = 0, int BHi = 0, int Extra = 0, List<Match>? Anchored = null);

    private readonly Stack<Work> _tasks = new();

    public void Run(bool patience)
    {
        _tasks.Push(new(patience ? TaskKind.Patience : TaskKind.Myers, 0, a.Length, 0, b.Length));
        while (_tasks.TryPop(out var task))
        {
            switch (task.Kind)
            {
                case TaskKind.Patience:
                case TaskKind.Myers:
                    Region(task.ALo, task.AHi, task.BLo, task.BHi, task.Kind == TaskKind.Patience);
                    break;
                case TaskKind.Matches:
                    for (int s = 0; s < task.Extra; s++) Out.Add(new(task.ALo + s, task.BLo + s));
                    break;
                case TaskKind.Check:
                    // Re-solves a region with Myers once its anchored matches are in.
                    if (TimedOut)
                    {
                        _checked = false;
                        break;
                    }
                    var anchored = Out.GetRange(task.Extra, Out.Count - task.Extra);
                    Out.RemoveRange(task.Extra, anchored.Count);
                    _tasks.Push(new(TaskKind.KeepBetter, Extra: task.Extra, Anchored: anchored));
                    Bisect(task.ALo, task.AHi, task.BLo, task.BHi);
                    break;
                case TaskKind.KeepBetter:
                    if (Out.Count - task.Extra <= task.Anchored!.Count)
                    {
                        Out.RemoveRange(task.Extra, Out.Count - task.Extra);
                        Out.AddRange(task.Anchored);
                    }
                    _checked = false;
                    break;
            }
        }
    }

    private void Region(int aLo, int aEnd, int bLo, int bEnd, bool patience)
    {
        while (aLo < aEnd && bLo < bEnd && a[aLo] == b[bLo]) Out.Add(new(aLo++, bLo++));
        int suffix = 0;
        while (aLo < aEnd - suffix && bLo < bEnd - suffix && a[aEnd - 1 - suffix] == b[bEnd - 1 - suffix]) suffix++;
        int aHi = aEnd - suffix, bHi = bEnd - suffix;
        if (suffix > 0) _tasks.Push(new(TaskKind.Matches, aHi, BLo: bHi, Extra: suffix));
        if (aLo < aHi && bLo < bHi && !(patience && PatienceSplit(aLo, aHi, bLo, bHi))) Bisect(aLo, aHi, bLo, bHi);
    }

    // Patience anchoring

    private struct Occurrence
    {
        public int CountA, CountB, IndexB;
    }

    /// <summary>
    /// Returns false if the region contains no unique common lines to anchor on but does share some lines.
    /// </summary>
    private bool PatienceSplit(int aLo, int aHi, int bLo, int bHi)
    {
        // Anchors can nest one per line, each level rescanning its gap, so this phase alone can take
        // O(n²) time.
        if (PastDeadline) return true;
        var table = new Dictionary<int, Occurrence>(aHi - aLo);
        for (int i = aLo; i < aHi; i++) CollectionsMarshal.GetValueRefOrAddDefault(table, a[i], out _).CountA++;
        bool shared = false;
        for (int j = bLo; j < bHi; j++)
        {
            // Only lines present on the left can become anchors.
            ref var entry = ref CollectionsMarshal.GetValueRefOrNullRef(table, b[j]);
            if (System.Runtime.CompilerServices.Unsafe.IsNullRef(ref entry)) continue;
            shared = true;
            entry.CountB++;
            entry.IndexB = j;
        }

        // Unique-in-both lines, ordered by their position on the left.
        var candidates = new List<Match>();
        for (int i = aLo; i < aHi; i++)
        {
            var entry = table[a[i]];
            if (entry.CountA == 1 && entry.CountB == 1) candidates.Add(new(i, entry.IndexB));
        }
        // With nothing in common there is nothing to align, and bisection would take O(n·m) to find that
        // out (every line of a show output changed, unrelated files).
        if (candidates.Count == 0) return !shared;

        var anchors = SequenceDiff.LongestIncreasingRun(candidates);

        // Anchoring on the longest run of unique lines can keep the wrong block when blocks swap places
        // (the bigger one stays, the smaller ones move around it). Small regions are cheap to check
        // against plain Myers, which is minimal; it only wins when it keeps more lines, so patience's
        // tidier hunks stay the rule.
        if (!_checked && (aHi - aLo) + (bHi - bLo) <= MyersCheckLimit)
        {
            _checked = true;
            _tasks.Push(new(TaskKind.Check, aLo, aHi, bLo, bHi, Out.Count));
        }

        int aEnd = aHi, bEnd = bHi;
        for (int k = anchors.Count - 1; k >= 0; k--)
        {
            var anchor = anchors[k];
            _tasks.Push(new(TaskKind.Patience, anchor.A + 1, aEnd, anchor.B + 1, bEnd));
            _tasks.Push(new(TaskKind.Matches, anchor.A, BLo: anchor.B, Extra: 1));
            aEnd = anchor.A;
            bEnd = anchor.B;
        }
        _tasks.Push(new(TaskKind.Patience, aLo, aEnd, bLo, bEnd));
        return true;
    }

    /// <summary>Regions up to this many lines (both sides) are also solved by plain Myers.</summary>
    private const int MyersCheckLimit = 1000;
    /// <summary>A region is being checked against Myers, so the regions nested in it aren't.</summary>
    private bool _checked;

    // Myers bisection (after diff-match-patch's diff_bisect)

    private void Bisect(int aLo, int aHi, int bLo, int bHi)
    {
        if (PastDeadline) return;
        int n = aHi - aLo, m = bHi - bLo;
        int maxD = (n + m + 1) / 2, vOffset = maxD, vLength = 2 * maxD + 2;
        var v1 = new int[vLength];
        var v2 = new int[vLength];
        Array.Fill(v1, -1);
        Array.Fill(v2, -1);
        v1[vOffset + 1] = 0;
        v2[vOffset + 1] = 0;
        int delta = n - m;
        bool front = delta % 2 != 0;
        int k1Start = 0, k1End = 0, k2Start = 0, k2End = 0;

        for (int d = 0; d < maxD; d++)
        {
            if ((d & 63) == 63 && PastDeadline) return;

            for (int k1 = -d + k1Start; k1 <= d - k1End; k1 += 2)
            {
                int k1o = vOffset + k1;
                int x1 = k1 == -d || (k1 != d && v1[k1o - 1] < v1[k1o + 1]) ? v1[k1o + 1] : v1[k1o - 1] + 1;
                int y1 = x1 - k1;
                while (x1 < n && y1 < m && a[aLo + x1] == b[bLo + y1])
                {
                    x1++;
                    y1++;
                }
                v1[k1o] = x1;
                if (x1 > n) k1End += 2;
                else if (y1 > m) k1Start += 2;
                else if (front)
                {
                    int k2o = vOffset + delta - k1;
                    if (k2o >= 0 && k2o < vLength && v2[k2o] != -1 && x1 >= n - v2[k2o])
                    {
                        Split(aLo, aHi, bLo, bHi, x1, y1);
                        return;
                    }
                }
            }

            for (int k2 = -d + k2Start; k2 <= d - k2End; k2 += 2)
            {
                int k2o = vOffset + k2;
                int x2 = k2 == -d || (k2 != d && v2[k2o - 1] < v2[k2o + 1]) ? v2[k2o + 1] : v2[k2o - 1] + 1;
                int y2 = x2 - k2;
                while (x2 < n && y2 < m && a[aHi - x2 - 1] == b[bHi - y2 - 1])
                {
                    x2++;
                    y2++;
                }
                v2[k2o] = x2;
                if (x2 > n) k2End += 2;
                else if (y2 > m) k2Start += 2;
                else if (!front)
                {
                    int k1o = vOffset + delta - k2;
                    if (k1o >= 0 && k1o < vLength && v1[k1o] != -1)
                    {
                        int x1 = v1[k1o], y1 = vOffset + x1 - k1o;
                        if (x1 >= n - x2)
                        {
                            Split(aLo, aHi, bLo, bHi, x1, y1);
                            return;
                        }
                    }
                }
            }
        }
        // No common subsequence: everything in this region is a replacement.
    }

    private void Split(int aLo, int aHi, int bLo, int bHi, int x, int y)
    {
        // Guard against a degenerate split that would loop forever.
        if ((x == 0 && y == 0) || (aLo + x == aHi && bLo + y == bHi)) return;
        _tasks.Push(new(TaskKind.Myers, aLo + x, aHi, bLo + y, bHi));
        _tasks.Push(new(TaskKind.Myers, aLo, aLo + x, bLo, bLo + y));
    }
}
