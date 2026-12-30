using Juxta.Core;

namespace Juxta.Core.Tests;

/// <summary>Where an insertion or deletion lands when it could slide over equal lines.</summary>
public class SliderTests
{
    private static string[][] Hunks(string[] left, string[] right) => Check.Hunks(Comparator.Compare(left, right), left, right);

    /// <summary>
    /// Starts from every alignment that inserts the extra lines of <paramref name="full"/> into
    /// <paramref name="part"/> (and deletes them, the other way round), and checks sliding moves them to the
    /// expected place.
    /// </summary>
    private static void AssertSlides(string[] part, string[] full, int start, int end)
    {
        int[] a = [.. part.Select(line => Array.IndexOf(full, line))], b = [.. full.Select(line => Array.IndexOf(full, line))];
        int count = full.Length - part.Length;
        Assert.Equal(count, end - start);
        var placements = Enumerable.Range(0, part.Length + 1)
            .Where(at => full[..at].Concat(full[(at + count)..]).SequenceEqual(part)).ToArray();
        Assert.Contains(start, placements);
        var expected = Enumerable.Range(start, count);
        foreach (int at in placements)
        {
            var matches = Enumerable.Range(0, part.Length).Select(k => new Match(k, k < at ? k : k + count)).ToList();
            var inserted = Slider.Slide(matches, a, b, part, full);
            Assert.Equal(expected, Enumerable.Range(0, full.Length).Except(inserted.Select(match => match.B)));
            var deleted = Slider.Slide(matches.ConvertAll(match => new Match(match.B, match.A)), b, a, full, part);
            Assert.Equal(expected, Enumerable.Range(0, full.Length).Except(deleted.Select(match => match.A)));
        }
    }

    private static string[] IosConfig(params int[] ports) =>
        ["hostname r1", "!", .. ports.SelectMany(port => new[] { $"interface Gi0/{port}", $" description port {port}", "!" }), "end"];

    [Fact]
    public void IosBlockAnywhere()
    {
        int[] ports = [1, 2, 3, 4];
        for (int position = 0; position <= ports.Length; position++)
        {
            int first = 2 + 3 * position;
            AssertSlides(IosConfig(ports), IosConfig([.. ports[..position], 9, .. ports[position..]]), first, first + 3);
        }
    }

    [Fact]
    public void IosTwoBlocksTogether() => AssertSlides(IosConfig(1, 4), IosConfig(1, 2, 3, 4), 5, 11);

    [Fact] // Blocks with no body: `!` is both the separator and what's inserted.
    public void IosBlankBlocks() => AssertSlides(["a", "!", "!", "b"], ["a", "!", "!", "!", "b"], 3, 4);

    [Fact]
    public void JunosUnit()
    {
        string[] before = ["interfaces {", "    ge-0/0/0 {", "        unit 0 {", "            family inet;", "        }",
            "        unit 10 {", "            vlan-id 10;", "        }", "    }", "}"];
        string[] after = [.. before[..8], "        unit 20 {", "            vlan-id 20;", "        }", .. before[8..]];
        AssertSlides(before, after, 8, 11);
        Assert.Equal([["+        unit 20 {", "+            vlan-id 20;", "+        }"]], Hunks(before, after));
    }

    [Fact]
    public void CNestedBlock()
    {
        string[] before = ["int f(int x) {", "    if (x) {", "        a();", "    }", "    return 0;", "}"];
        AssertSlides(before, [.. before[..4], "    if (x) {", "        b();", "    }", .. before[4..]], 4, 7);
    }

    [Fact]
    public void CFunctionsWithBlankLines()
    {
        string[] f = ["int f(void)", "{", "    return 1;", "}", ""], g = ["int g(void)", "{", "    return 1;", "}", ""];
        string[] main = ["int main(void)", "{", "}"];
        AssertSlides([.. f, .. main], [.. f, .. g, .. main], 5, 10);
    }

    [Fact]
    public void BlankSeparatedParagraph()
    {
        string[] before = ["First paragraph,", "two lines.", "", "Last paragraph.", "", "Signature"];
        AssertSlides(before, [.. before[..3], "New paragraph,", "two lines.", "", .. before[3..]], 3, 6);
    }

    [Fact] // Not the previous vrf's `!` through the new vrf's nested `  !`.
    public void BlankSeparatedBlockTakesItsOwnBlankLine()
    {
        static string[] Vrf(string name) => [$"vrf {name}", "  address-family ipv4 unicast", "    rd 1:1", "  !", "!"];
        string[] before = ["hostname r1", "!", "", .. Vrf("a")];
        AssertSlides(before, [.. before, "", .. Vrf("b")], 8, 14);
    }

    [Fact]
    public void BlankSeparatedBlocksAppended()
    {
        string[] before = ["ltm rule a {", "when HTTP_REQUEST {", "}", "}"];
        AssertSlides(before, [.. before, "", "ltm rule b {", "}", "", "ltm rule c {", "when HTTP_REQUEST {", "}", "}"], 4, 12);
    }

    [Fact] // The blank line stays after the new block, though the group could also start on the one above it.
    public void BlockFollowedByBlankLineKeepsItsBlankLine()
    {
        static string[] Block(int port) => [$"interface Gi0/{port}", $" description port {port}", "!", ""];
        AssertSlides(["hostname r1", "", .. Block(1), .. Block(3), "end"],
            ["hostname r1", "", .. Block(1), .. Block(2), .. Block(3), "end"], 6, 10);
    }

    [Fact]
    public void FortiOSEntryWithNestedEnd()
    {
        static string[] Entry(string name) => [$"    edit \"{name}\"", "        set ip 10.0.0.1/24", "        config secondaryip",
            "            edit 1", "            next", "        end", "    next"];
        AssertSlides(["config system interface", .. Entry("port1"), "end"],
            ["config system interface", .. Entry("port1"), .. Entry("port2"), "end"], 8, 15);
    }

    [Fact] // Not `!` through `  exit`: a closer deeper than the group's first line is nested.
    public void IndentedBlockEndsOnItsOwnCloser()
    {
        static string[] Block(int n) => [$"  router {n}", "    area 0", "  exit", "!"];
        AssertSlides(["x", .. Block(1), "end"], ["x", .. Block(1), .. Block(2), "end"], 5, 9);
    }

    [Fact]
    public void InsertionNextToAnEditJoinsItsHunk() =>
        Assert.Single(Hunks(["a", " old value", "!", "b"], ["a", " new value", "!", "!", "b"]));

    [Fact]
    public void UnambiguousChangesStayPut()
    {
        int[] a = [0, 1, 2, 3, 4], b = [0, 1, 5, 3, 4, 6];
        string[] lines = ["a", "b", "c", "d", "e", "f", "g"];
        var matches = SequenceDiff.Matches(a, b);
        Assert.Equal(matches, Slider.Slide(matches, a, b, [.. a.Select(k => lines[k])], [.. b.Select(k => lines[k])]));
        Assert.Equal([["+x"]], Hunks(["a", "b", "c", "d"], ["a", "b", "x", "c", "d"]));
    }

    /// <summary>Sliding never changes how many lines match, and keeps matches equal and in order.</summary>
    [Fact]
    public void SlidingKeepsAValidMinimalAlignment()
    {
        var random = new Random();
        string[] words = ["!", "", "}", " x", "  y", "end", "a"];
        for (int round = 0; round < 2000; round++)
        {
            var a = random.Many(0, 30, () => random.Next(7));
            var b = random.Many(0, 30, () => random.Next(7));
            var matches = SequenceDiff.Matches(a, b);
            var slid = Slider.Slide(matches, a, b, [.. a.Select(k => words[k])], [.. b.Select(k => words[k])]);
            Assert.Equal(matches.Count, slid.Count);
            SequenceDiffTests.AssertValid(slid, a, b);
        }
    }
}
