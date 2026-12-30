using System.Diagnostics;
using Juxta.Core;

namespace Juxta.Core.Tests;

public class SequenceDiffTests
{
    private static int LcsLength(int[] a, int[] b)
    {
        var dp = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i < a.Length; i++)
            for (int j = 0; j < b.Length; j++)
                dp[i + 1, j + 1] = a[i] == b[j] ? dp[i, j] + 1 : Math.Max(dp[i, j + 1], dp[i + 1, j]);
        return dp[a.Length, b.Length];
    }

    internal static void AssertValid(List<Match> matches, int[] a, int[] b)
    {
        var last = new Match(-1, -1);
        foreach (var match in matches)
        {
            Assert.True(match.A > last.A && match.B > last.B);
            Assert.Equal(a[match.A], b[match.B]);
            last = match;
        }
    }

    [Fact]
    public void MyersIsOptimalOnRandomInputs()
    {
        var random = new Random();
        for (int round = 0; round < 2000; round++)
        {
            var a = random.Many(0, 30, () => random.Next(5));
            var b = random.Many(0, 30, () => random.Next(5));
            var matches = SequenceDiff.Matches(a, b, patience: false);
            AssertValid(matches, a, b);
            Assert.True(LcsLength(a, b) == matches.Count, $"a={string.Join(',', a)} b={string.Join(',', b)}");
        }
    }

    [Fact]
    public void PatienceProducesValidAlignment()
    {
        var random = new Random();
        for (int round = 0; round < 2000; round++)
        {
            var a = random.Many(0, 40, () => random.Next(26));
            var b = random.Many(0, 40, () => random.Next(26));
            AssertValid(SequenceDiff.Matches(a, b), a, b);
        }
    }

    /// <summary>
    /// Matches for seeded inputs from small to past the size checked against Myers, hashed. The value is the
    /// one the Swift engine's tests expect, so this shows the two find exactly the same matches.
    /// </summary>
    [Fact]
    public void MatchesAreTheSameAsTheSwiftEngines()
    {
        ulong state = 1;
        int Next(int bound)
        {
            state = state * 6364136223846793005 + 1442695040888963407;
            return (int)((state >> 33) % (ulong)bound);
        }
        ulong hash = 14_695_981_039_346_656_037;
        void Mix(int value) => hash = (hash ^ (ulong)(long)value) * 1_099_511_628_211;
        int[] counts = [20, 200, 700, 3000], vocabularies = [3, 30, 300, 100_000];
        for (int round = 0; round < 400; round++)
        {
            int count = counts[round % 4], vocabulary = vocabularies[round / 4 % 4];
            var a = new int[Next(count) + 1];
            for (int k = 0; k < a.Length; k++) a[k] = Next(vocabulary);
            var b = a.ToList();
            for (int edits = Next(a.Length / 4 + 2); edits > 0; edits--)
            {
                int k = Next(b.Count + 1);
                switch (Next(3))
                {
                    case 0: b.Insert(k, Next(vocabulary)); break;
                    case 1 when k < b.Count: b.RemoveAt(k); break;
                    default: if (k < b.Count) b[k] = Next(vocabulary); break;
                }
            }
            foreach (bool patience in new[] { true, false })
            {
                var matches = SequenceDiff.Matches(a, [.. b], patience, timeLimit: 60);
                Mix(matches.Count);
                foreach (var match in matches) { Mix(match.A); Mix(match.B); }
            }
        }
        Assert.Equal(1_852_842_628_762_876_396UL, hash);
    }

    [Fact]
    public void TimeoutIsReportedAndStillValid()
    {
        // No unique lines and no common prefix/suffix, so only bisection can align these.
        var a = Enumerable.Range(0, 400).Select(k => k % 7).ToArray();
        var b = Enumerable.Range(0, 400).Select(k => (k + 3) % 5).ToArray();
        var (matches, timedOut) = SequenceDiff.Align(a, b, timeLimit: 0);
        Assert.True(timedOut);
        AssertValid(matches, a, b);
        var result = Comparator.Compare([.. a.Select(k => $"line {k}")], [.. b.Select(k => $"line {k}")], timeLimit: 0);
        Assert.True(result.IsApproximate);
        Check.RebuildsBothFiles(result, 400, 400);
    }

    [Fact]
    public void NormalCompareIsNotApproximate()
    {
        Assert.False(Comparator.Compare(["a", "b", "c"], ["a", "x", "c"]).IsApproximate);
        Assert.False(Comparator.Compare(["a", "b"], ["c", "d"]).IsApproximate);
        string[] left = [.. Enumerable.Range(0, 300).Select(k => $"l{k}")], right = [.. Enumerable.Range(0, 300).Select(k => $"r{k}")];
        // Long enough for bisection to check the clock mid-search; the shared but repeated "x" leaves no
        // unique line to anchor on.
        var distant = Comparator.Compare([.. left, "x", "x"], ["x", "x", .. right]);
        Assert.False(distant.IsApproximate);
        Assert.Equal(2, distant.Rows.Count(row => row.Kind == RowKind.Same));
        // Disjoint inputs need no search at all.
        Assert.False(Comparator.Compare(left, right).IsApproximate);
        Assert.False(SequenceDiff.Align([1, 2, 1, 2], [2, 1, 2, 1]).TimedOut);
    }

    /// <summary>
    /// Each level's first left line is unique and anchors; the right side repeats the next level's anchor
    /// just before it, so that line only becomes unique inside the gap after the anchor. Patience anchoring
    /// nests one level per line.
    /// </summary>
    internal static (int[] A, int[] B) Nested(int levels)
    {
        var a = new List<int>();
        var b = new List<int>();
        for (int k = levels; k >= 1; k--)
        {
            a.Add(k);
            b.AddRange([k - 1, k]);
        }
        return ([.. a, -1], [.. b, -2]);
    }

    [Fact]
    public void DeeplyNestedAnchorsFitASmallStack()
    {
        var (a, b) = Nested(1_500);
        List<Match> matches = [];
        var thread = new Thread(() => matches = SequenceDiff.Matches(a, b), 256 * 1024);
        thread.Start();
        thread.Join();
        Assert.Equal(Enumerable.Range(0, 1_500).Select(k => new Match(k, 2 * k + 1)), matches);
    }

    [Fact]
    public void UncancelledResultIsTheSame()
    {
        string[] left = ["hostname r1", "interface Gi0/1", " mtu 9000", "!"];
        string[] right = ["hostname r1", "interface Gi0/1", " mtu 1514", " shutdown", "!"];
        using var source = new CancellationTokenSource();
        var plain = Comparator.Compare(left, right);
        var result = Comparator.Compare(left, right, null, 5, source.Token)!;
        Assert.Equal(plain.Rows, result.Rows);
        Assert.Equal(plain.Hunks, result.Hunks);
    }
}

[Collection("Timing")]
public class CancellationTests
{
    /// <summary>
    /// Random lines from a four-line vocabulary: nothing unique to anchor on, so Myers bisection has to search
    /// with a huge edit distance (seconds, up to the time limit).
    /// </summary>
    private static int[] Pathological(int count, ulong state)
    {
        var result = new int[count];
        for (int k = 0; k < count; k++)
        {
            state = state * 6364136223846793005 + 1442695040888963407;
            result[k] = (int)(state >> 62);
        }
        return result;
    }

    private static string[] Lines(int[] ids) => [.. ids.Select(id => $"line {id}")];

    [Fact]
    public void CancelStopsAPathologicalCompare()
    {
        string[] left = Lines(Pathological(40_000, 1)), right = Lines(Pathological(40_000, 2));
        // It really is slow: a short limit runs out.
        Assert.True(Comparator.Compare(left, right, timeLimit: 0.2).IsApproximate);
        using var source = new CancellationTokenSource(50);
        long start = Stopwatch.GetTimestamp();
        Assert.Null(Comparator.Compare(left, right, null, 5, source.Token));
        Assert.InRange(Stopwatch.GetElapsedTime(start).TotalSeconds, 0, 0.3);
    }

    [Fact]
    public void CancelledBeforeStartReturnsNothing()
    {
        var cancelled = new CancellationToken(canceled: true);
        Assert.Null(Comparator.Compare(["a", "b"], ["a", "c"], null, 5, cancelled));
        // A cancelled search also gives up inside the engine, not just at the end.
        Assert.True(SequenceDiff.Align(Pathological(2_000, 3), Pathological(2_000, 4), cancellation: cancelled).TimedOut);
    }

    [Fact]
    public void DeeplyNestedAnchorsHonourTheTimeLimit()
    {
        var (a, b) = SequenceDiffTests.Nested(20_000);
        long start = Stopwatch.GetTimestamp();
        Assert.True(SequenceDiff.Align(a, b, timeLimit: 0.1).TimedOut);
        Assert.InRange(Stopwatch.GetElapsedTime(start).TotalSeconds, 0, 0.5);

        using var source = new CancellationTokenSource(50);
        start = Stopwatch.GetTimestamp();
        Assert.True(SequenceDiff.Align(a, b, timeLimit: 60, cancellation: source.Token).TimedOut);
        Assert.InRange(Stopwatch.GetElapsedTime(start).TotalSeconds, 0, 0.5);
    }
}
