using System.Text;
using Juxta.Core;

namespace Juxta.Core.Tests;

/// <summary>The desired layout for the config fixture pairs (30-53, 65).</summary>
public class AlignmentTests
{
    private sealed class Pair
    {
        public string[] Left { get; }
        public string[] Right { get; }
        public DiffResult Result { get; }

        public Pair(string number, string folder = "pairs")
        {
            var (left, right) = Fixtures.Load(number, folder);
            (Left, Right) = (left.Lines, right.Lines);
            Result = Comparator.Compare(Left, Right);
        }

        public (string A, string B) Text(DiffRow row) => (row.Left >= 0 ? Left[row.Left] : "", row.Right >= 0 ? Right[row.Right] : "");
        public string[][] Hunks => Check.Hunks(Result, Left, Right);
        public DiffRow[] Of(RowKind kind) => [.. Result.Rows.Where(row => row.Kind == kind)];
        public (string A, string B)[] Changed => [.. Of(RowKind.Changed).Select(Text)];
        public void AssertRebuilds() => Check.RebuildsBothFiles(Result, Left.Length, Right.Length);
    }

    // Token helpers

    private static readonly char[] Separators = [.. " \t./:,-[]()"];
    private static string[] Tokens(string line) => line.Split(Separators, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// The tokens the ranges highlight. A partly highlighted token is listed with a "?", so it can never match a
    /// whole token.
    /// </summary>
    private static string[] HighlightedTokens(string line, IntRange[] ranges)
    {
        var result = new List<string>();
        for (int start = 0; start < line.Length;)
        {
            if (Separators.Contains(line[start])) { start++; continue; }
            int end = start;
            while (end < line.Length && !Separators.Contains(line[end])) end++;
            int lit = Enumerable.Range(start, end - start).Count(k => ranges.Any(range => range.Contains(k)));
            if (lit == end - start) result.Add(line[start..end]);
            else if (lit > 0) result.Add(line[start..end] + "?");
            start = end;
        }
        return [.. result];
    }

    private static (string[] Left, string[] Right) Highlights(string a, string b)
    {
        var inline = Comparator.GetInlineChanges(a, b);
        return (HighlightedTokens(a, inline?.Left ?? []), HighlightedTokens(b, inline?.Right ?? []));
    }

    /// <summary>
    /// For lines with the same shape (show output): exactly the tokens that differ position by position are
    /// highlighted, each one whole.
    /// </summary>
    private static void AssertPositionalTokenHighlights(Pair pair)
    {
        foreach (var (a, b) in pair.Changed)
        {
            string[] ta = Tokens(a), tb = Tokens(b);
            Assert.Equal(ta.Length, tb.Length);
            var differing = Enumerable.Range(0, ta.Length).Where(k => ta[k] != tb[k]).ToArray();
            var got = Highlights(a, b);
            Assert.Equal(differing.Select(k => ta[k]), got.Left);
            Assert.Equal(differing.Select(k => tb[k]), got.Right);
        }
    }

    // Sanity helpers

    private static double Dice(string a, string b)
    {
        static List<int> Grams(string line)
        {
            var bytes = Encoding.UTF8.GetBytes(line.Trim(' ', '\t'));
            return bytes.Length < 2 ? [.. bytes.Select(value => value << 16)] : [.. bytes.Zip(bytes.Skip(1), (x, y) => x << 8 | y)];
        }
        List<int> x = Grams(a), y = Grams(b);
        if (x.Count == 0 || y.Count == 0) return x.Count == y.Count ? 1 : 0;
        int total = x.Count + y.Count;
        return 2.0 * x.Count(y.Remove) / total;
    }

    /// <summary>
    /// A changed pair promises the lines are versions of each other: Dice of at least 0.5, or 0.35 for lines
    /// starting with the same word (skipping a leading sequence number).
    /// </summary>
    private static void AssertNoDissimilarPairs(Pair pair)
    {
        static string? Head(string line)
        {
            var words = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            return words.Length > 0 && words[0].All(char.IsAsciiDigit) ? words.ElementAtOrDefault(1) : words.FirstOrDefault();
        }
        Assert.All(pair.Changed, text =>
            Assert.True(Dice(text.A, text.B) >= (Head(text.A) == Head(text.B) ? 0.35 : 0.5), $"{text.A} => {text.B}"));
    }

    // Block boundaries

    [Fact]
    public void P30BlockInserted() => Assert.Equal([[
        "+interface GigabitEthernet0/0/4", "+ description Customer B", "+ ip address 198.51.100.1 255.255.255.0",
        "+ negotiation auto", "+!"]], new Pair("30").Hunks);

    [Theory]
    [InlineData("31", "-interface GigabitEthernet0/0/2")]
    [InlineData("36", "-router bgp 65001")]
    public void P31And36BlockDeleted(string number, string first)
    {
        var hunk = Assert.Single(new Pair(number).Hunks);
        Assert.All(hunk, line => Assert.StartsWith("-", line));
        Assert.Equal(first, hunk[0]);
        Assert.Equal("-!", hunk[^1]);
    }

    [Fact]
    public void P34PrefixListEntryInserted() =>
        Assert.Equal([["+ip prefix-list CUST-A seq 7 permit 192.0.2.128/25"]], new Pair("34").Hunks);

    [Fact]
    public void P35BlockMoved()
    {
        var hunks = new Pair("35").Hunks;
        Assert.Equal(2, hunks.Length);
        Assert.Equal(["+ip access-list extended CUST-A-IN", "+ 10 permit tcp 192.0.2.0 0.0.0.255 any eq 443",
            "+ 20 permit tcp 192.0.2.0 0.0.0.255 any eq 80", "+ 30 permit udp 192.0.2.0 0.0.0.255 any eq 53",
            "+ 40 permit icmp 192.0.2.0 0.0.0.255 any", "+ 50 deny   ip any any log", "+!"], hunks[0]);
        Assert.All(hunks[1], line => Assert.StartsWith("-", line));
        Assert.Equal(7, hunks[1].Length);
        Assert.Equal("-ip access-list extended CUST-A-IN", hunks[1][0]);
        Assert.Equal("-!", hunks[1][^1]);
    }

    [Fact]
    public void P41JunosUnitInserted() => Assert.Equal([[
        "+        unit 20 {", "+            vlan-id 20;", "+            family inet {",
        "+                address 198.51.100.1/24;", "+            }", "+        }"]], new Pair("41").Hunks);

    [Fact]
    public void P44CFunctionInserted() =>
        Assert.Equal([["+int mul(int a, int b)", "+{", "+    return a * b;", "+}", "+"]], new Pair("44").Hunks);

    // Pairing

    [Fact]
    public void P32AclResequencedPairsByContent()
    {
        var pair = new Pair("32");
        static string WithoutSequence(string line) => line.TrimStart(' ').TrimStart([.. "0123456789"]);
        Assert.Single(pair.Hunks);
        Assert.Equal([" 20 permit tcp 192.0.2.0 0.0.0.255 any eq 22"], pair.Of(RowKind.Inserted).Select(row => pair.Text(row).B));
        Assert.Empty(pair.Of(RowKind.Deleted));
        Assert.Equal(4, pair.Changed.Length);
        foreach (var (a, b) in pair.Changed)
        {
            Assert.Equal(WithoutSequence(a), WithoutSequence(b));
            var got = Highlights(a, b);
            Assert.Equal([Tokens(a)[0]], got.Left);
            Assert.Equal([Tokens(b)[0]], got.Right);
        }
    }

    [Fact]
    public void P42BannerLinesPaired()
    {
        Assert.Equal([[
            "~Authorized access only. => Authorized access only. Disconnect now if you are not authorized.",
            "~All activity is logged. => All activity is logged and monitored.",
            "+Contact noc@example.net."]], new Pair("42").Hunks);
        Assert.Equal(["and", "monitored"], Highlights("All activity is logged.", "All activity is logged and monitored.").Right);
    }

    [Fact]
    public void P43ChangesLandOnConfiguredPorts()
    {
        var pair = new Pair("43");
        static string Interface(string[] lines, int index) =>
            lines[..(index + 1)].Last(line => line.StartsWith("interface ", StringComparison.Ordinal));
        var touched = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var row in pair.Result.Rows.Where(row => row.Kind != RowKind.Same))
        {
            if (row.Left >= 0) touched.Add(Interface(pair.Left, row.Left));
            if (row.Right >= 0) touched.Add(Interface(pair.Right, row.Right));
        }
        Assert.Equal(["interface GigabitEthernet1/0/16", "interface GigabitEthernet1/0/7"], touched);
    }

    [Fact]
    public void P49InsertLandsUnderLineVty()
    {
        var pair = new Pair("49");
        Assert.Equal([["+ logging synchronous"]], pair.Hunks);
        var previous = pair.Result.Rows[pair.Result.Hunks[0].Start - 1];
        Assert.Equal(Array.LastIndexOf(pair.Left, " exec-timeout 15 0"), previous.Left);
        Assert.Equal("line vty 0 4", pair.Left[previous.Left - 1]);
    }

    [Fact]
    public void P50MixedEditInBlock() => Assert.Equal([[
        "~ description Customer A =>  description Customer A (migrated)", "+ bandwidth 500000",
        "~ ip address 192.0.2.1 255.255.255.0 =>  ip address 192.0.2.1 255.255.255.128",
        "+ ip address 192.0.2.129 255.255.255.128 secondary"]], new Pair("50").Hunks);

    // Found by comparing with git

    /// <summary>
    /// Blank-separated blocks appended after a block with the same closer take their own blank line, as git shows
    /// them, not the previous block's closer.
    /// </summary>
    [Fact]
    public void P51XrVrfAppended() => Assert.Equal([[
        "+", "+vrf multiple-af", "+  address-family ipv4 unicast", "+    export route-target 1:13", "+  !",
        "+  address-family ipv6 unicast", "+    export route-target 1:16", "+  !", "+!"]], new Pair("51").Hunks);

    [Fact]
    public void P52F5RuleAppended() => Assert.Equal([[
        "+", "+ltm rule /Common/empty {", "+}", "+", "+ltm rule /Common/empty_when {", "+when HTTP_REQUEST {", "+}", "+}"]],
        new Pair("52").Hunks);

    /// <summary>
    /// <c>next</c> closes a FortiOS <c>edit</c> entry; the nested <c>end</c> is deeper than <c>edit</c>, so it doesn't
    /// end the block.
    /// </summary>
    [Fact]
    public void P53FortiOSEditAppended()
    {
        var hunk = Assert.Single(new Pair("53").Hunks);
        Assert.Equal("+    edit \"secondary\"", hunk[0]);
        Assert.Equal("+    next", hunk[^1]);
        Assert.Equal(10, hunk.Length);
    }

    // Inline highlights

    [Fact]
    public void P37HighlightsWholeTokens()
    {
        (string A, string B)[] expected =
        [
            (" ip address 10.0.12.[1] 255.255.255.252", " ip address 10.0.12.[5] 255.255.255.252"),
            (" description Uplink to core-rtr-[03]", " description Uplink to core-rtr-[13]"),
            (" mtu [9000]", " mtu [9216]"),
            (" ip ospf cost [10]", " ip ospf cost [100]"),
            ("interface GigabitEthernet0/0/[3]", "interface GigabitEthernet0/0/[30]"),
            ("ip route vrf MGMT 0.0.0.0 0.0.0.0 172.16.0.[1]", "ip route vrf MGMT 0.0.0.0 0.0.0.0 172.16.0.[254]"),
            (" exec-timeout [15] 0", " exec-timeout [5] 0"),
        ];
        static string Marked(string line, IntRange[] ranges)
        {
            foreach (var range in ranges.Reverse()) line = line.Insert(range.End, "]").Insert(range.Start, "[");
            return line;
        }
        var pair = new Pair("37");
        Assert.All(pair.Hunks.SelectMany(hunk => hunk), line => Assert.StartsWith("~", line));
        Assert.Equal(expected, pair.Changed.Select(text =>
        {
            var inline = Comparator.GetInlineChanges(text.A, text.B)!;
            return (Marked(text.A, inline.Left), Marked(text.B, inline.Right));
        }));
    }

    [Theory]
    [InlineData("38", 1)]
    [InlineData("39", 13)]
    public void P38And39HighlightWholeValues(string number, int changed)
    {
        var pair = new Pair(number);
        Assert.Equal(changed, pair.Changed.Length);
        Assert.Equal(changed, pair.Result.Rows.Count(row => row.Kind != RowKind.Same));
        AssertPositionalTokenHighlights(pair);
    }

    /// <summary>The route prefix, the second field of a <c>show ip route</c> line.</summary>
    private static string Prefix(string line) => line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1];

    [Fact]
    public void P40RouteTable()
    {
        var pair = new Pair("40");
        Assert.All(pair.Changed, text => Assert.Equal(Prefix(text.A), Prefix(text.B)));
        Assert.Equal(["10.0.0.10/32"], pair.Of(RowKind.Deleted).Select(row => Prefix(pair.Text(row).A)));
        Assert.Equal(["172.16.0.0/24", "172.16.1.0/24", "172.16.2.0/24"], pair.Of(RowKind.Inserted).Select(row => Prefix(pair.Text(row).B)));
        AssertPositionalTokenHighlights(pair);
    }

    // No single right answer: sanity only

    [Fact]
    public void P33ReorderedAclSanity()
    {
        var pair = new Pair("33");
        pair.AssertRebuilds();
        Assert.Empty(pair.Changed);
    }

    [Theory]
    [InlineData("45")]
    [InlineData("46")]
    [InlineData("47")]
    [InlineData("48")]
    public void P45To48Sanity(string number)
    {
        var pair = new Pair(number);
        pair.AssertRebuilds();
        AssertNoDissimilarPairs(pair);
        // load and render swap places around summarize; keeping summarize costs 16 rows (load and render each
        // deleted and reinserted). Patience alone anchors on render's 5 unique lines over summarize's 4 (22
        // rows); the Myers check fixes it.
        if (number == "45") Assert.True(pair.Result.Rows.Count(row => row.Kind != RowKind.Same) <= 16);
        if (number == "47")
        {
            Assert.Contains("~  \"neighbors\": [\"10.255.0.2\", \"10.255.0.3\"], =>   \"neighbors\": [\"10.255.0.2\", \"10.255.0.3\", \"10.255.0.4\"],",
                pair.Hunks.SelectMany(hunk => hunk));
        }
    }

    /// <summary>
    /// Lines stay paired despite the inserts. The 1000×1030 region is past the exact pairing limit, so this checks
    /// the key-anchored pairing.
    /// </summary>
    [GeneratedFixtureFact("65")]
    public void P65BigChangedBlockDoesNotDrift()
    {
        var pair = new Pair("65", "generated");
        pair.AssertRebuilds();
        Assert.Equal(30, pair.Of(RowKind.Inserted).Length);
        Assert.Empty(pair.Of(RowKind.Deleted));
        Assert.All(pair.Of(RowKind.Inserted), row => Assert.StartsWith("S    172.17.", pair.Text(row).B));
        Assert.All(pair.Changed, text => Assert.Equal(Prefix(text.A), Prefix(text.B)));
    }
}

/// <summary>Skipped unless scripts/make-fixtures.py has written the pair.</summary>
public sealed class GeneratedFixtureFactAttribute : FactAttribute
{
    public GeneratedFixtureFactAttribute(string number)
    {
        var folder = Path.Combine(Fixtures.Root, "generated");
        if (!Directory.Exists(folder) || Directory.GetDirectories(folder, number + "-*").Length == 0)
            Skip = "run scripts/make-fixtures.py" + (number == "67" ? " --huge" : "");
    }
}
