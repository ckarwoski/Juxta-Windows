using System.Diagnostics;
using Juxta.Core;
using Xunit.Abstractions;

namespace Juxta.Core.Tests;

/// <summary>
/// Load and compare timings, against the release targets in docs/testing-plan.md. Debug builds get three times
/// as long. The numbered ones need the pairs scripts/make-fixtures.py writes.
/// </summary>
[Collection("Timing")]
public class PerformanceTests(ITestOutputHelper output)
{
#if DEBUG
    private const double Slack = 3;
#else
    private const double Slack = 1;
#endif

    private DiffResult Time(string name, double limit, Func<DiffResult> action)
    {
        long start = Stopwatch.GetTimestamp();
        var result = action();
        double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
        output.WriteLine($"{name}: {seconds:F3}s (limit {limit * Slack}s), {result.Hunks.Length} hunks");
        Assert.InRange(seconds, 0, limit * Slack);
        Assert.False(result.IsApproximate);
        return result;
    }

    private DiffResult TimeFixture(string number, double limit)
    {
        TextDocument left = null!, right = null!;
        var result = Time("fixture " + number, limit, () =>
        {
            (left, right) = Fixtures.Load(number, "generated");
            return Comparator.Compare(left.Lines, right.Lines);
        });
        Check.RebuildsBothFiles(result, left.Lines.Length, right.Lines.Length);
        return result;
    }

    private static string[] Routes(int count) => [.. Enumerable.Range(0, count).Select(k =>
        $"O    10.{k / 65536}.{k / 256 % 256}.{k % 256}/32 [110/{k % 7}] via 192.168.1.{k % 250}, 01:02:03, Gi0/0")];

    /// <summary>A 200k-line table with 1% of ages changed, 100 routes removed and 50 statics added.</summary>
    [Fact]
    public void Synthetic200kRoutingTable()
    {
        var left = Routes(200_000);
        var changed = left.ToList();
        for (int k = 0; k < changed.Count; k += 97) changed[k] = changed[k].Replace("01:02:03", "04:05:06");
        changed.RemoveRange(5000, 100);
        changed.InsertRange(90_000, Enumerable.Range(0, 50).Select(k => $"S    172.16.{k}.0/24 [1/0] via 10.0.0.1"));
        string[] right = [.. changed];
        var result = Time("synthetic 200k", 0.5, () => Comparator.Compare(left, right));
        Check.RebuildsBothFiles(result, left.Length, right.Length);
        // With timers ignored every line is scanned and the changed ages drop out.
        result = Time("synthetic 200k ignoring timers", 0.75, () => Comparator.Compare(left, right, new() { IgnoreTimers = true }));
        Assert.Equal((0, 100, 50), (result.ChangedLines, result.DeletedLines, result.InsertedLines));
    }

    /// <summary>One line on each side is paired without the usual setup, but not past the text limit.</summary>
    [Fact]
    public void HugeSingleLinesAreNotPaired()
    {
        static (int, int, int) Counts(DiffResult result) => (result.ChangedLines, result.DeletedLines, result.InsertedLines);
        var line = new string('a', 9 << 20);
        var result = Comparator.Compare([line + "1"], [line + "2"]);
        Assert.True(result.IsApproximate);
        Assert.Equal((0, 1, 1), Counts(result));
        // Later regions still pair.
        Assert.Equal((2, 1, 1), Counts(Comparator.Compare(
            [line + "1", "!", " mtu 9000", " ip mtu 1500"], [line + "2", "!", " mtu 9001", " ip mtu 1501"])));
        // Running out of time doesn't matter for one ordinary line.
        Assert.Equal(1, Comparator.Compare([" mtu 9000"], [" mtu 9001"], timeLimit: 0).ChangedLines);
    }

    /// <summary>
    /// A long block with every line changed goes a little over the usual size of the pairing table, and still
    /// pairs. A million lines with nothing in common would need too big a table.
    /// </summary>
    [Fact]
    public void PairingTableLimits()
    {
        var result = Comparator.Compare([.. Enumerable.Range(0, 50_000).Select(k => $"a b {k} x")],
            [.. Enumerable.Range(0, 50_000).Select(k => $"a b {k} y")], timeLimit: 60);
        Assert.False(result.IsApproximate);
        Assert.Equal(50_000, result.ChangedLines);
        result = Comparator.Compare([.. Enumerable.Repeat("", 1_000_000)], [.. Enumerable.Repeat("x", 1_000_000)], timeLimit: 60);
        Assert.True(result.IsApproximate);
        Assert.Equal((0, 1_000_000, 1_000_000), (result.ChangedLines, result.DeletedLines, result.InsertedLines));
    }

    [GeneratedFixtureFact("60")]
    public void P60Routes20k() => Assert.Equal(1000, TimeFixture("60", 0.25).ChangedLines);

    [GeneratedFixtureFact("61")]
    public void P61Routes200k()
    {
        var result = TimeFixture("61", 1);
        Assert.Equal((1999, 100, 50), (result.ChangedLines, result.DeletedLines, result.InsertedLines));
    }

    [GeneratedFixtureFact("62")]
    public void P62Unrelated20k()
    {
        var result = TimeFixture("62", 0.5);
        Assert.Single(result.Hunks);
        Assert.InRange(result.ChangedLines, 0, 5);
    }

    [GeneratedFixtureFact("63")]
    public void P63Unrelated100k()
    {
        var result = TimeFixture("63", 2.5);
        Assert.Single(result.Hunks);
        Assert.InRange(result.ChangedLines, 0, 5);
    }

    /// <summary>No unique lines to anchor on; the 2% of edits should stay small hunks.</summary>
    [GeneratedFixtureFact("64")]
    public void P64LowUnique100k()
    {
        var result = TimeFixture("64", 0.5);
        Assert.InRange(result.DeletedLines + result.InsertedLines + result.ChangedLines, 0, 4999);
    }

    [GeneratedFixtureFact("65")]
    public void P65BigChangedBlock() => TimeFixture("65", 0.25);

    [GeneratedFixtureFact("66")]
    public void P66EveryLineChanged50k()
    {
        var result = TimeFixture("66", 0.5);
        Assert.Equal(50_000, result.ChangedLines);
        Assert.Single(result.Hunks);
    }
}
