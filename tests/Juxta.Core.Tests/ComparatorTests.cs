using Juxta.Core;
using static Juxta.Core.RowKind;

namespace Juxta.Core.Tests;

public class ComparatorTests
{
    private static readonly DiffOptions Spaces = new() { IgnoreWhitespace = true }, Case = new() { IgnoreCase = true },
        TimersOnly = new() { IgnoreTimers = true }, All = new() { IgnoreWhitespace = true, IgnoreCase = true, IgnoreTimers = true };

    private static RowKind[] Kinds(string[] left, string[] right) => [.. Comparator.Compare(left, right).Rows.Select(row => row.Kind)];
    private static bool Same(string a, string b, DiffOptions options) => Comparator.Compare([a], [b], options).IsIdentical;

    private static void AssertRebuilds(DiffResult result, string[] left, string[] right)
    {
        Assert.Equal(left, result.Rows.Where(row => row.Left >= 0).Select(row => left[row.Left]));
        Assert.Equal(right, result.Rows.Where(row => row.Right >= 0).Select(row => right[row.Right]));
    }

    [Fact]
    public void RowsReconstructBothSides()
    {
        var random = new Random();
        string[] words = ["interface Gi0/1", " description uplink", " ip address 10.0.0.1 255.255.255.0", "!", " shutdown",
            " no shutdown", "router ospf 1", " network 10.0.0.0 0.0.0.255 area 0"];
        for (int round = 0; round < 500; round++)
        {
            var left = random.Many(0, 25, () => random.Pick(words));
            var right = random.Many(0, 25, () => random.Pick(words));
            var result = Comparator.Compare(left, right);
            AssertRebuilds(result, left, right);
            Assert.Equal(left.SequenceEqual(right), result.IsIdentical);
            Assert.All(result.Rows.Where(row => row.Kind == RowKind.Same), row => Assert.Equal(left[row.Left], right[row.Right]));
        }
    }

    [Fact]
    public void RowsReconstructBothSidesWithOptions()
    {
        var random = new Random();
        string[] words = ["interface Gi0/1", "Interface  Gi0/1 ", " shutdown", "  SHUTDOWN", "!", " mtu 9000", "", " ",
            "via 10.0.0.1, 00:12:44, Gi0/0", "via 10.0.0.1, 1w2d, Gi0/0", "  Last input never, output 00:00:00"];
        foreach (var options in new[] { Spaces, Case, Spaces with { IgnoreCase = true }, TimersOnly, All })
        {
            for (int round = 0; round < 300; round++)
            {
                var left = random.Many(0, 25, () => random.Pick(words));
                var right = random.Many(0, 25, () => random.Pick(words));
                var result = Comparator.Compare(left, right, options);
                AssertRebuilds(result, left, right);
                if (options != TimersOnly) continue;
                Assert.All(result.Rows.Where(row => row.Kind == RowKind.Same),
                    row => Assert.Equal(Timers.Masked(left[row.Left]), Timers.Masked(right[row.Right])));
            }
        }
    }

    [Fact]
    public void SimilarLinesArePaired()
    {
        string[] left = ["hostname r1", "interface Gi0/1", " ip address 10.0.0.1 255.255.255.0", "end"];
        string[] right = ["hostname r1", "banner motd x", "interface Gi0/1", " ip address 10.0.0.2 255.255.255.0", "end"];
        Assert.Equal([RowKind.Same, Inserted, RowKind.Same, Changed, RowKind.Same], Kinds(left, right));
        Assert.Equal(2, Comparator.Compare(left, right).Hunks.Length);
        var inline = Comparator.GetInlineChanges(left[2], right[3])!;
        Assert.Equal([new(19, 20)], inline.Left);
        Assert.Equal([new(19, 20)], inline.Right);
    }

    [Fact]
    public void DissimilarLinesAreNotPaired()
    {
        Assert.Equal([RowKind.Same, Changed, Deleted, Inserted, RowKind.Same], Kinds(
            ["hostname r1", " description uplink to core", "! unrelated comment", "end"],
            ["hostname r1", " description uplink to core-2", "router ospf 1", "end"]));
        // A lone pair gets the same check.
        Assert.Equal([RowKind.Same, Deleted, Inserted, RowKind.Same], Kinds(["a", "banner motd x", "b"], ["a", "router ospf 1", "b"]));
    }

    [Theory]
    // Bigrams {ab, bc} vs {ab, bd}: Dice 0.5, paired. {ab, bc, cd} vs {ab, bx, xy}: Dice 1/3, not paired.
    [InlineData("abc", "abd", true)]
    [InlineData("abcd", "abxy", false)]
    // Dice 0.43-0.45: the value is most of the line.
    [InlineData(" mtu 9000", " mtu 1514", true)]
    [InlineData(" name USERS", " name VOICE", true)]
    [InlineData(" password 7 0822455D0A16", " password 7 1511021F0725", true)]
    [InlineData(" switchport access vlan 10", " switchport mode trunk", true)]
    // The first word after a sequence number.
    [InlineData(" 15 name USERS", " 20 name VOICE", true)]
    // The same first word with little else in common (Dice 0.17, 0.19).
    [InlineData(" ip address 10.0.0.1 255.255.255.0", " ip ospf cost 10", false)]
    [InlineData("set interfaces ge-0/0/1 unit 0", "set protocols ospf area 0", false)]
    public void PairingThresholds(string a, string b, bool paired) =>
        Assert.Equal(paired ? [RowKind.Same, Changed, RowKind.Same] : [RowKind.Same, Deleted, Inserted, RowKind.Same],
            Kinds(["<", a, ">"], ["<", b, ">"]));

    [Fact]
    public void OversizedRegionIsLeftUnpairedAndApproximate()
    {
        // 2 × 3000 lines of 3 KB: past the pairing byte limit.
        var filler = new string('x', 3000);
        string[] left = [.. Enumerable.Range(0, 3000).Select(k => $"a{k} {filler}")], right = [.. Enumerable.Range(0, 3000).Select(k => $"b{k} {filler}")];
        var result = Comparator.Compare(left, right);
        Assert.True(result.IsApproximate);
        Assert.Equal(0, result.ChangedLines);
        Check.RebuildsBothFiles(result, 3000, 3000);
    }

    /// <summary>
    /// Blocks past the exact pairing limit, every line changed, with lines inserted and deleted inside: each
    /// line still pairs with its counterpart.
    /// </summary>
    [Fact]
    public void LargeChangedBlockPairsWithoutDrift()
    {
        static void CheckBlock(Func<int, int, string> line, HashSet<int> inserted, HashSet<int> deleted)
        {
            var all = Enumerable.Range(0, 1500).ToArray();
            string[] left = [.. all.Where(k => !inserted.Contains(k)).Select(k => line(k, 0))];
            string[] right = [.. all.Where(k => !deleted.Contains(k)).Select(k => line(k, 1))];
            var result = Comparator.Compare(left, right);
            Check.RebuildsBothFiles(result, left.Length, right.Length);
            // Lines differ only in the version suffix, so pairs must share the rest.
            Assert.All(result.Rows.Where(row => row.Kind == Changed), row => Assert.Equal(left[row.Left][..^2], right[row.Right][..^2]));
            Assert.Equal(inserted.Select(k => line(k, 1)).Order(),
                result.Rows.Where(row => row.Kind == Inserted).Select(row => right[row.Right]).Order());
            Assert.Equal(deleted.Select(k => line(k, 0)).Order(),
                result.Rows.Where(row => row.Kind == Deleted).Select(row => left[row.Left]).Order());
        }
        static string Name(int k)
        {
            const string digits = "0123456789abcdefghijklmnopqrstuvwxyz";
            var name = "";
            for (ulong value = (ulong)k * 11_400_714_819_323_198_485; value > 0; value /= 36) name = digits[(int)(value % 36)] + name;
            return name;
        }
        HashSet<int> inserted = [3, 4, 5, 400, 401, 900, 1499], deleted = [0, 200, 201, 202, 1000];
        // Unique keys (the prefix): anchored.
        CheckBlock((k, v) => $"O    10.0.{k / 256}.{k % 256}/32 [110/2] via 192.168.1.1, age {v}", inserted, deleted);
        // Keys ("set x") repeat, so pairs come from the banded alignment. The random names keep neighbors
        // dissimilar, so only the counterpart can pair.
        string Member(int k, int v) => $"  set x {Name(k + 1)}{Name(k + 5000)} {v}";
        CheckBlock(Member, inserted, deleted);
        // The band must also span lines inserted all at one end.
        CheckBlock(Member, [.. Enumerable.Range(0, 100)], []);
    }

    [Fact]
    public void IgnoreWhitespaceAndCase()
    {
        string[] left = ["Interface  Gi0/1 ", "  mtu 9000"], right = ["interface Gi0/1", "mtu 9000"];
        Assert.False(Comparator.Compare(left, right).IsIdentical);
        Assert.False(Comparator.Compare(left, right, Spaces).IsIdentical);
        Assert.True(Comparator.Compare(left, right, Spaces with { IgnoreCase = true }).IsIdentical);
    }

    [Fact]
    public void IgnoreTimers()
    {
        string[] left = ["Gateway of last resort is not set", "O    10.0.0.1/32 [110/2] via 192.168.1.1, 00:12:44, Gi0/0",
            "O    10.0.0.2/32 [110/2] via 192.168.1.1, 1w2d, Gi0/0", "O    10.0.0.3/32 [110/2] via 192.168.1.1, 3d04h, Gi0/0"];
        string[] right = ["Gateway of last resort is not set", "O    10.0.0.1/32 [110/2] via 192.168.1.1, 00:13:50, Gi0/0",
            "S    172.16.0.0/24 [1/0] via 10.0.0.1", "O    10.0.0.2/32 [110/2] via 192.168.1.1, 1w3d, Gi0/0",
            "O    10.0.0.3/32 [110/2] via 192.168.1.1, 3d05h, Gi0/0"];
        Assert.Equal([new(-1, 2, Inserted)], Comparator.Compare(left, right, TimersOnly).Rows.Where(row => row.Kind != RowKind.Same));
        Assert.Equal(3, Comparator.Compare(left, right).ChangedLines);
        // With the other options too.
        Assert.True(Same("Neighbor 10.0.0.2  UP  00:12:44", "neighbor 10.0.0.2 UP 1w2d", All));
        Assert.False(Same("Neighbor 10.0.0.2  UP  00:12:44", "neighbor 10.0.0.2 UP 1w2d", TimersOnly));
    }

    [Theory]
    [InlineData("ipv6 address fe80::1:22:33", "ipv6 address fe80::1:22:34")]
    [InlineData("periodic weekdays 08:00 to 17:00", "periodic weekdays 08:00 to 18:00")]
    [InlineData("set community 65000:100", "set community 65000:200")]
    [InlineData("10.0.0.5  0  aabb.1d00.0100  ARPA", "10.0.0.5  0  aabb.1d00.0101  ARPA")]
    [InlineData("mac 00:11:22:33:44:55", "mac 00:11:22:33:44:56")]
    [InlineData("  Last reset never", "  Last reset 00:00:05")]
    public void ThingsThatLookLikeTimersStillDiffer(string a, string b) => Assert.False(Same(a, b, All));

    /// <summary>Ignoring timers as well never makes lines differ that whitespace or case had made equal.</summary>
    [Fact]
    public void IgnoreTimersNeverAddsDifferences()
    {
        foreach (var (a, b, options) in new[]
        {
            ("Last input never", "Last input  never", Spaces), ("Last input never", "Last input\u00A0never", Spaces),
            ("up 2 weeks, 3 days", "up 2  weeks,\t3 days", Spaces), ("age 1w2d", "age 1W2D", Case),
            ("Last input never", "Last Input Never", Case),
        })
        {
            Assert.True(Same(a, b, options), b);
            Assert.True(Same(a, b, options with { IgnoreTimers = true }), b);
            Assert.Null(Comparator.GetInlineChanges(a, b, options with { IgnoreTimers = true }));
        }

        // Lines built from the same pieces, spaced and cased differently.
        string[] pieces = ["Last", "input", "output", "never", "00:12:44", "1w2d", "5d", "3:04:11", "2", "weeks,", "3", "days",
            "x", "é", "İ", "📍"];
        string[] spaces = [" ", "  ", "\t", "\u00A0", " \u2009"];
        var random = new Random();
        for (int round = 0; round < 5_000; round++)
        {
            var words = random.Many(1, 8, () => random.Pick(pieces));
            foreach (var options in new[] { Spaces, Case, Spaces with { IgnoreCase = true } })
            {
                string Variant() => string.Concat(words.Select(word => (options.IgnoreWhitespace ? random.Pick(spaces) : " ")
                    + (options.IgnoreCase && random.Next(2) == 0 ? word.ToUpperInvariant() : word)));
                string a = Variant(), b = Variant();
                if (!Same(a, b, options)) continue;
                Assert.True(Same(a, b, options with { IgnoreTimers = true }), $"{a} | {b}");
                Assert.True(Comparator.GetInlineChanges(a, b, options with { IgnoreTimers = true }) is null, $"{a} | {b}");
            }
        }
    }

    [Fact]
    public void LowercasingMatchesSwift()
    {
        // İ lowercases to i and a combining dot, which .NET's invariant casing leaves alone.
        Assert.True(Same("İ", "i\u0307", Case));
        Assert.True(Same("ÉCOLE ΣΑΣ", "école σασ", Case));
        Assert.False(Same("Caf\u00E9", "Cafe\u0301", Case));
    }

    /// <summary>
    /// A selection is kept as lines across results; the rows found for it must exist in the new result, which
    /// can be shorter (a cancelled comparison shows passthrough rows).
    /// </summary>
    [Fact]
    public void LinesMapToRowsInANewResult()
    {
        var compared = Comparator.Compare(["alpha", "beta", "gamma"], ["one", "two", "three", "four"]);
        Assert.Equal(7, compared.Rows.Length);
        Assert.Equal((0, 2), compared.LinesIn(new(0, 7), Side.Left));
        Assert.Equal((0, 3), compared.LinesIn(new(0, 7), Side.Right));
        Assert.Equal((0, 2), compared.LinesIn(new(0, 99), Side.Left));
        var passthrough = Comparator.Passthrough(3, 4);
        Assert.Equal(new(0, 3), passthrough.RowsShowing(0, 2, Side.Left));
        Assert.Equal(new(0, 4), passthrough.RowsShowing(0, 3, Side.Right));
        Assert.Equal(new(1, 2), passthrough.RowsShowing(1, 1, Side.Left));
        // Filler rows hold no lines, so a selection of only those maps to nothing.
        int first = Array.FindIndex(compared.Rows, row => row.Left < 0), last = Array.FindLastIndex(compared.Rows, row => row.Left < 0);
        Assert.True(first >= 0);
        Assert.Null(compared.LinesIn(new(first, last + 1), Side.Left));
        Assert.Null(passthrough.RowsShowing(5, 6, Side.Left));
        // And back: the lines selected in passthrough rows map to the rows showing them.
        var rows = compared.RowsShowing(0, 2, Side.Left)!.Value;
        Assert.Equal([0, 1, 2], compared.Rows[rows.Start..rows.End].Select(row => row.Left).Where(line => line >= 0));
    }

    [Fact]
    public void FindsHunksByRow()
    {
        var result = Comparator.Compare(["a", "b", "c", "d", "e"], ["a", "x", "c", "d", "e", "f"]);
        Assert.Equal([new(1, 3), new(6, 7)], result.Hunks);
        Assert.Equal([null, 0, 0, null, null, null, 1, null], Enumerable.Range(0, 8).Select(result.HunkContaining));
        Assert.Equal([0, 0, 1, 1, 1, 1, 1, 2], Enumerable.Range(0, 8).Select(result.FirstHunkAtOrAfter));
    }
}
