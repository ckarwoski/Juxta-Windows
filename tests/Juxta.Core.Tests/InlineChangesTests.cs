using Juxta.Core;
using static Juxta.Core.Tests.Check;

namespace Juxta.Core.Tests;

public class InlineChangesTests
{
    private static readonly DiffOptions Spaces = new() { IgnoreWhitespace = true }, Case = new() { IgnoreCase = true },
        TimersOnly = new() { IgnoreTimers = true }, All = new() { IgnoreWhitespace = true, IgnoreCase = true, IgnoreTimers = true };

    [Fact]
    public void SameShapeComparesTokensByPosition()
    {
        // By content, either 00 on the right could be the inserted one.
        var inline = Comparator.GetInlineChanges("Last input 00:00:01, output 00:00:00", "Last input 00:00:00, output 00:00:00")!;
        Assert.Equal([new(17, 19)], inline.Left);
        Assert.Equal([new(17, 19)], inline.Right);
        // Realigned columns still count as the same shape; the padding isn't highlighted.
        var realigned = Lit("     5 input errors, 0 CRC", "    50 input errors, 0 CRC")!.Value;
        Assert.Equal(["5"], realigned.Left);
        Assert.Equal(["50"], realigned.Right);
    }

    [Fact]
    public void DifferentShapeMatchesTokensByContent()
    {
        var got = Lit(" permit tcp any any eq 80", " permit udp host 10.0.0.1 any eq 80")!.Value;
        Assert.Equal(["tcp any"], got.Left);
        Assert.Equal(["udp host 10.0.0.1"], got.Right);
        Assert.Equal(["100 ! raised"], Lit("ip ospf cost 10", "ip ospf cost 100 ! raised")!.Value.Right);
        // Realigned padding mustn't outbid the unchanged VLAN.
        Assert.Equal(["notconnect", "auto   auto"], Lit("Gi0/1  connected  10  a-full a-1000 10/100/1000BaseTX",
            "Gi0/1  notconnect 10    auto   auto 10/100/1000BaseTX")!.Value.Right);
    }

    /// <summary>
    /// Ranges are sorted, disjoint, in bounds and cover whole tokens, and the words left unhighlighted are the
    /// same on both sides.
    /// </summary>
    [Fact]
    public void InvariantsOnRandomLines()
    {
        const string separators = " \t./:,-[]()";
        string[] pieces = ["a", "b", "10", "0", " ", "  ", "\t", ".", "/", ":", ",", "-", "[", "]", "(", ")", "é", "e\u0301", "📍"];
        static List<string> PlainWords(string line, IntRange[] ranges)
        {
            var lit = new bool[line.Length];
            int end = 0;
            foreach (var range in ranges)
            {
                Assert.True(range.Length > 0 && range.Start >= end && range.End <= line.Length, line);
                end = range.End;
                Array.Fill(lit, true, range.Start, range.Length);
            }
            var words = new List<string>();
            for (int k = 0; k < line.Length;)
            {
                if (separators.Contains(line[k])) { k++; continue; }
                int start = k;
                while (k < line.Length && !separators.Contains(line[k])) k++;
                Assert.True(lit[start..k].Distinct().Count() == 1, $"partly highlighted token in {line}");
                if (!lit[start]) words.Add(line[start..k]);
            }
            return words;
        }
        var random = new Random();
        for (int round = 0; round < 20_000; round++)
        {
            var a = random.Many(0, 12, () => random.Pick(pieces)).ToList();
            var b = a.ToList();
            for (int edits = random.Next(1, 5); edits > 0; edits--)
            {
                if (b.Count == 0 || random.Next(2) == 0) b.Insert(random.Next(b.Count + 1), random.Pick(pieces));
                else b.RemoveAt(random.Next(b.Count));
            }
            string x = string.Concat(a), y = string.Concat(b);
            if (random.Next(2) == 0) (x, y) = (y, x);
            if (Comparator.GetInlineChanges(x, y) is { } inline)
                Assert.True(PlainWords(x, inline.Left).SequenceEqual(PlainWords(y, inline.Right)), $"{x} | {y}");
        }
    }

    /// <summary>With timers ignored, a highlight holds a timer whole or not at all.</summary>
    [Fact]
    public void NeverSplitsATimer()
    {
        string[] pieces = ["a", "10", " ", "  ", ".", ":", ",", "-", "(", ")", "é", "00:12:44", "1w2d", "3d04h", "5d 3:04:11",
            "2 weeks, 3 days", " never", "input", "x"];
        var random = new Random();
        for (int round = 0; round < 10_000; round++)
        {
            string a = string.Concat(random.Many(1, 10, () => random.Pick(pieces))), b = string.Concat(random.Many(1, 10, () => random.Pick(pieces)));
            if (Comparator.GetInlineChanges(a, b, TimersOnly) is not { } inline) continue;
            foreach (var (line, ranges) in new[] { (a, inline.Left), (b, inline.Right) })
            {
                foreach (var range in ranges)
                {
                    foreach (var timer in Timers.Ranges(line))
                    {
                        bool overlaps = Math.Max(timer.Start, range.Start) < Math.Min(timer.End, range.End);
                        Assert.True(!overlaps || (range.Start <= timer.Start && timer.End <= range.End), $"{line} | {range}");
                    }
                }
            }
        }
    }

    [Fact]
    public void AdjacentTokensMergeIntoOneRange()
    {
        Assert.Equal(["01:02:03"], Lit("via 192.168.1.9, 01:02:03, Gi0/0/1", "via 192.168.1.9, 16:42:40, Gi0/0/1")!.Value.Left);
        // Unchanged tokens between two changes keep them apart.
        Assert.Equal(["2", "128"], Lit("10.0.1.1 255.255.255.0", "10.0.2.1 255.255.255.128")!.Value.Right);
    }

    [Fact]
    public void NeverHoldsAnUnpairedBracket()
    {
        var got = Lit("description dist-sw-01 (temp)", "description dist-sw-02 (perm)")!.Value;
        Assert.Equal(["01", "temp"], got.Left);
        Assert.Equal(["02", "perm"], got.Right);
        // Split at the open bracket rather than reaching past it for the close.
        Assert.Equal(["x", "y z"], Lit("set a (b c) d e f g", "set x (y z) d e f g")!.Value.Right);
        // A closed group stays inside one highlight.
        Assert.Equal(["x (y) z"], Lit("set a (b) c d e f g h", "set x (y) z d e f g h")!.Value.Right);
        // A bracket that is the change itself is still highlighted.
        Assert.Equal(["("], Lit("match community 100 200", "match community (100 200")!.Value.Right);
    }

    [Fact]
    public void FollowsComparisonOptions()
    {
        Assert.Null(Lit("Interface Gi0/1", "interface Gi0/1", Case));
        string a = "Description Uplink to core 1", b = "description uplink to core 2";
        Assert.Equal(["2"], Lit(a, b, Case)!.Value.Right);
        Assert.Equal(["description uplink", "2"], Lit(a, b)!.Value.Right);

        // Width changes on the positional path, and whitespace added or removed.
        Assert.Null(Lit("mtu  9000 x", "mtu 9000 x", Spaces));
        Assert.Null(Lit(" mtu 9000", " mtu 9000  ", Spaces));
        Assert.Null(Lit("  mtu 9000", "mtu 9000", Spaces));
        Assert.Equal(["50"], Lit("     5 input errors", " 50 input  errors", Spaces)!.Value.Right);
        Assert.Equal(["100"], Lit("ip ospf cost 10", "ip ospf  cost 100 ", Spaces)!.Value.Right);

        Assert.Null(Lit("Last input 00:00:01, output 00:00:00", "Last input never, output 00:00:00", TimersOnly));
        string route = "O 10.0.0.1/32 [110/2] via 192.168.1.1, 00:12:44, Gi0/0", newer = "O 10.0.0.1/32 [110/3] via 192.168.1.1, 1w2d, Gi0/0";
        Assert.Equal(["3"], Lit(route, newer, TimersOnly)!.Value.Right);
        Assert.Equal(["3", "1w2d"], Lit(route, newer)!.Value.Right);
        // A timer is one token, whatever its shape, so the line keeps its shape.
        Assert.Equal(["Active"], Lit("10.0.0.2  65002  1200  1300  0  0  1w2d 3:04:05 Establ",
            "10.0.0.2  65002  1200  1300  0  0  5d 23:59:01 Active", TimersOnly)!.Value.Right);
        Assert.Equal(["down"], Lit("Uptime=00:12:44 state up", "Uptime=1w2d state down", TimersOnly)!.Value.Right);
        // A timer replaced by something else is a real change.
        var unknown = Lit("uptime 00:12:44 x", "uptime unknown x", TimersOnly)!.Value;
        Assert.Equal(["00:12:44"], unknown.Left);
        Assert.Equal(["unknown"], unknown.Right);
    }

    /// <summary>
    /// Timers found once whitespace and case are ignored are highlighted, or not, where they are in the line
    /// itself.
    /// </summary>
    [Fact]
    public void TimersWithOtherOptions()
    {
        Assert.Equal(["1500"], Lit("  Last  input  never, MTU 1500", "Last input 00:00:05, mtu 9000", All)!.Value.Left);
        Assert.Equal(["up"], Lit("İ 📍  age  1W2D state  up", "İ 📍 age 3d04h state down", All)!.Value.Left);
        // Against something else, a timer is highlighted whole, with its own spacing.
        Assert.Equal(["2  WEEKS,  3 days"],
            Lit("r1 router uptime is 2  WEEKS,  3 days now", "r1 router uptime is unknown now", All)!.Value.Left);
    }

    [Fact]
    public void OffsetsAreUtf16()
    {
        var inline = Comparator.GetInlineChanges("Café 📍 Zürich – 10.0.0.1", "Café 📍 Zürich – 10.0.0.12")!;
        Assert.Equal([new(24, 25)], inline.Left);
        Assert.Equal([new(24, 26)], inline.Right);
        Assert.Equal(["2"], Lit("Zürich-1 up", "Zürich-2 up")!.Value.Right);
        // Canonically equivalent but different code units still differ.
        Assert.Equal(["Cafe\u0301"], Lit("name Caf\u00E9 x", "name Cafe\u0301 x")!.Value.Right);
    }

    [Fact]
    public void SeparatorOnlyChanges()
    {
        // Nothing to highlight on the left: only the right gained a token run.
        var trailing = Comparator.GetInlineChanges(" mtu 9000", " mtu 9000  ")!;
        Assert.Equal([], trailing.Left);
        Assert.Equal([new(9, 11)], trailing.Right);
        Assert.Equal(["  "], Lit("mtu  9000 x", "mtu 9000 x")!.Value.Left);
        Assert.Null(Lit("", "mtu 9000"));
        Assert.Null(Lit("mtu 9000", "mtu 9000"));
    }

    [Fact]
    public void UnusualSpacesAndInvisiblesAreHighlightedAlone()
    {
        // A no-break space is whitespace that differs in its characters, not its width.
        Assert.Equal(["\u00A0"], Lit("banner Hello world", "banner Hello\u00A0world")!.Value.Right);
        Assert.Equal(["\u2009"], Lit("a b", "a\u2009b")!.Value.Right);
        Assert.Equal([" "], Lit(" description core", "\u00A0description core")!.Value.Left);
        Assert.Equal(["\u00A0 "], Lit("Gi0/1  connected  10", "Gi0/1\u00A0 connected  10")!.Value.Right);
        // Also on the content-matched path, where plain-space runs all match.
        Assert.Equal(["\t", "x"], Lit("\tpermit ip any any x", "    permit ip any any")!.Value.Left);
        Assert.Equal(["x"], Lit("\tpermit ip any any x", "\t\tpermit ip any any")!.Value.Left);
        // A zero-width or control character is a token of its own.
        Assert.Equal(["\u200B"], Lit("match community 65001:100", "match community 65001:\u200B100")!.Value.Right);
        Assert.Equal(["\u200B"], Lit("start", "\u200Bstart")!.Value.Right);
        Assert.Equal(["\u00AD\u200B"], Lit("end", "end\u00AD\u200B")!.Value.Right);
        // Kept at the end of a highlight, where a separator would be trimmed off.
        Assert.Equal(["Caf\u00E9\u200D"], Lit("emoji Cafe x", "emoji Caf\u00E9\u200D x")!.Value.Right);
        Assert.Equal(["\u001B"], Lit("banner motd ^C", "banner motd \u001B^C")!.Value.Right);
        // Ignoring whitespace ignores unusual spaces too, as the line comparison does.
        Assert.True(Comparator.Compare(["a b"], ["a\u00A0b"], Spaces).IsIdentical);
        Assert.Equal(["2"], Lit("banner Hello world 1", "banner Hello\u00A0world 2", Spaces)!.Value.Right);
    }

    /// <summary>Whatever Ignore Whitespace compares as whitespace is never highlighted with it on.</summary>
    [Theory]
    [InlineData("\u000B")]
    [InlineData("\u000C")]
    [InlineData("\u0085")]
    [InlineData("\u00A0")]
    [InlineData("\u1680")]
    [InlineData("\u2028")]
    [InlineData("\u2029")]
    [InlineData("\u205F")]
    [InlineData(" \u000C\t")]
    public void IgnoresAllWhitespace(string space)
    {
        const string plain = "foo bar same words";
        var line = $"foo{space}bar same words";
        Assert.True(Comparator.Compare([line], [plain], Spaces).IsIdentical);
        Assert.Null(Lit(line, plain, Spaces));
        Assert.Equal(["1"], Lit(line + " 1", plain + " 2", Spaces)!.Value.Left);
        // Also when the lines have different shapes.
        Assert.Equal(["1"], Lit(space + line + " 1", plain + " 2", Spaces)!.Value.Left);
        // Otherwise only the space itself is.
        if (space is "\u205F" or "\u1680" or "\u000C") Assert.Equal([space], Lit(line, plain)!.Value.Left);
    }

    [Fact]
    public void MostlyDifferentLinesGetNoHighlights()
    {
        Assert.Null(Lit("ip route 1.2.3.4", "router bgp 65000 x"));
        Assert.Equal(["Disconnect now if you are not authorized"], Lit("Authorized access only.",
            "Authorized access only. Disconnect now if you are not authorized.")!.Value.Right);
    }

    [Fact]
    public void LongLineHighlightsChangedToken()
    {
        var (left, right) = Fixtures.Load("20");
        Assert.True(left.Lines[0].Length > 20_000);
        var got = Lit(left.Lines[0], right.Lines[0])!.Value;
        string x = Assert.Single(got.Left), y = Assert.Single(got.Right);
        Assert.NotEqual(x, y);
        Assert.All(x + y, c => Assert.True(char.IsAsciiDigit(c)));
    }
}
