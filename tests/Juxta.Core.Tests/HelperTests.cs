using Juxta.Core;
using static Juxta.Core.Invisibles;

namespace Juxta.Core.Tests;

public class TimersTests
{
    private static string[] Found(string line) => [.. Timers.Ranges(line).Select(range => line[range.Start..range.End])];

    [Theory]
    [InlineData("O 10.0.0.1/32 [110/2] via 10.0.0.1, 00:12:44, Gi0/0", "00:12:44")]
    [InlineData("via 10.0.0.1, 0:04:12, Gi0/0", "0:04:12")]
    [InlineData("*10:15:32.123 UTC Mon Oct 7 2026", "10:15:32.123")]
    [InlineData("10.255.0.2  1  FULL/DR  00:00:34  10.0.12.2  Gi0/0", "00:00:34")]
    [InlineData("Uptime=00:12:44 state up", "00:12:44")]
    [InlineData("age 1w2d, x", "1w2d")]
    [InlineData("age 3d04h, x", "3d04h")]
    [InlineData("age 2y15w, x", "2y15w")]
    [InlineData("age 1d02h03m, x", "1d02h03m")]
    [InlineData("age 01w2d03h, x", "01w2d03h")]
    [InlineData("*via 10.0.0.1, Eth1/1, [110/41], 1d02h, ospf-1, intra", "1d02h")]
    [InlineData("10.0.0.2  4 65002  1200  1300  41  0  0 1w2d 5", "1w2d")]
    [InlineData("*[OSPF/10] 3w2d 04:11:22, metric 2", "3w2d 04:11:22")]
    [InlineData("*[BGP/170] 5d 3:04:11, localpref 100", "5d 3:04:11")]
    [InlineData("Last flap (5w1d 02:03 ago)", "5w1d 02:03")]
    [InlineData("10.0.0.2  65002  1200  1300  0  0  1w2d 3:04:05 Establ", "1w2d 3:04:05")]
    [InlineData("r1 uptime is 2 weeks, 3 days, 4 hours, 5 minutes", "2 weeks, 3 days, 4 hours, 5 minutes")]
    [InlineData("Kernel uptime is 12 day(s), 3 hour(s), 4 minute(s), 5 second(s)", "12 day(s), 3 hour(s), 4 minute(s), 5 second(s)")]
    [InlineData("Uptime: 2 weeks, 3 days, 4 hours and 5 minutes", "2 weeks, 3 days, 4 hours and 5 minutes")]
    [InlineData("uptime is 1 year, 1 week, and 1 day.", "1 year, 1 week, and 1 day")]
    [InlineData("up 3 days, 4 hours, 2 days", "3 days, 4 hours")] // a trailing term out of order isn't part of it
    [InlineData("  Last input 00:00:01, output 00:00:00, output hang never", "00:00:01", "00:00:00", "never")]
    [InlineData("  Last input never, output never, output hang never", "never", "never", "never")]
    [InlineData("  Last clearing of \"show interface\" counters never", "never")]
    [InlineData("set large-community 1:10:20", "1:10:20")] // a known false match, pinned
    public void Finds(string line, params string[] timers) => Assert.Equal(timers, Found(line));

    [Theory]
    [InlineData("  Last reset never")]
    [InlineData("  Last input nevermore")]
    [InlineData("ipv6 address fe80::1:22:33")]
    [InlineData("Gi0/0  FE80::1:22:33")]
    [InlineData("mac 00:11:22:33:44:55")]
    [InlineData("10.0.0.5  0  aabb.1d00.0100  ARPA")]
    [InlineData("aabb.cc00.0100")]
    [InlineData("00a3.d14f.2c00")]
    [InlineData("set community 65000:100")]
    [InlineData("set large-community 65000:10:20")]
    [InlineData("rt RT:1:10")]
    [InlineData("periodic weekdays 08:00 to 17:00")]
    [InlineData("version 17.09.04a")]
    [InlineData("Version 15.2(4)M3")]
    [InlineData("Gi0/0/1 xe-0/0/0")]
    [InlineData("police 10m")]
    [InlineData("timeout 5s")]
    [InlineData("delay 10ms")]
    [InlineData("x 1d1d")]
    [InlineData("123:45:67")]
    [InlineData("12:60:00")]
    [InlineData("1:2:3")]
    [InlineData("12:34")]
    [InlineData("5 minute input rate 41000 bits/sec, 52 packets/sec")]
    [InlineData("age 1W2D")]
    [InlineData("1d00.")]
    [InlineData("1w2d/24")]
    [InlineData("10:15:32.")]
    [InlineData("id_00:12:44")]
    [InlineData("x.00:12:44")]
    [InlineData("Uptime:00:12:44")] // known gaps, pinned
    [InlineData("10:15:32.123: %LINK-3-UPDOWN")]
    public void DoesNotFind(string line) => Assert.Equal([], Found(line));

    [Theory]
    [InlineData("via 10.0.0.1, 00:12:44, Gi0/0", "via 10.0.0.1, \uE000, Gi0/0")]
    [InlineData("3w2d 04:11:22, 5d", "\uE000, 5d")]
    [InlineData("interface Gi0/1", "interface Gi0/1")]
    [InlineData("", "")]
    [InlineData("Café 00:12:44 📍 1w2d", "Café \uE000 📍 \uE000")]
    [InlineData("Zürich–00:12:44", "Zürich–\uE000")]
    [InlineData("é1w2d", "é\uE000")]
    [InlineData("input\u00A0never", "input\u00A0never")]
    [InlineData("Last input never 🕐", "Last input \uE000 🕐")]
    public void MaskedReplacesEachTimer(string line, string masked) => Assert.Equal(masked, Timers.Masked(line));
}

public class WordsTests
{
    [Theory]
    [InlineData(" ip address 10.1.1.1/24 secondary", 12, 12, 23)]
    [InlineData(" ip address 10.1.1.1/24 secondary", 22, 12, 23)]
    [InlineData("ipv6 2001:db8::1/64", 5, 5, 19)]
    [InlineData("GigabitEthernet0/0/1", 0, 0, 20)]
    [InlineData("neighbor x route-map IN in", 13, 11, 20)]
    [InlineData("vrf_core-1", 3, 0, 10)]
    // Other characters are words of one, including each space.
    [InlineData("a  (b),c", 1, 1, 2)]
    [InlineData("a  (b),c", 2, 2, 3)]
    [InlineData("a  (b),c", 3, 3, 4)]
    [InlineData("a  (b),c", 4, 4, 5)]
    [InlineData("a  (b),c", 5, 5, 6)]
    [InlineData("a  (b),c", 6, 6, 7)]
    [InlineData("x\ty", 1, 1, 2)]
    [InlineData("key=value", 4, 4, 9)]
    [InlineData("key=value", 3, 3, 4)]
    // At or past the end of the line, the last character's word.
    [InlineData("", 0, 0, 0)]
    [InlineData("", 3, 0, 0)]
    [InlineData("mtu 9000", 9, 4, 8)]
    [InlineData("mtu 9000", 8, 4, 8)]
    [InlineData("mtu ", 4, 3, 4)]
    [InlineData("mtu 9000", 0, 0, 3)]
    [InlineData(" x", 0, 0, 1)]
    // Letters beyond ASCII join words; a decomposed é stays with its accent.
    [InlineData("description Zürich-1", 2, 0, 11)]
    [InlineData("description Zürich-1", 14, 12, 20)]
    [InlineData("cafe\u0301 x", 1, 0, 5)]
    [InlineData("cafe\u0301 x", 4, 0, 5)]
    [InlineData("東京 x", 1, 0, 2)]
    // 📍 is a surrogate pair and a word of one; either half selects both.
    [InlineData("a 📍b", 2, 2, 4)]
    [InlineData("a 📍b", 3, 2, 4)]
    [InlineData("a 📍b", 4, 4, 5)]
    [InlineData("a 📍", 5, 2, 4)]
    public void RangeAt(string line, int offset, int start, int end) => Assert.Equal(new(start, end), Words.RangeAt(offset, line));
}

public class InvisiblesTests
{
    [Fact]
    public void PlainLineHasNothingToMark()
    {
        Assert.Null(GetLayout("interface Gi0/0/1"));
        Assert.Null(GetLayout(" description core"));
        Assert.Null(GetLayout(""));
    }

    [Theory]
    [InlineData('\0', "NUL")]
    [InlineData('\u001B', "ESC")]
    [InlineData('\u007F', "DEL")]
    [InlineData('\u0085', "U+0085")]
    [InlineData('\u200B', "U+200B")]
    [InlineData('\u2060', "U+2060")]
    [InlineData('\uFEFF', "U+FEFF")]
    [InlineData('\u00AD', "U+00AD")]
    [InlineData('\t', null)]
    [InlineData(' ', null)]
    [InlineData('a', null)]
    [InlineData('\u00A0', null)]
    [InlineData('é', null)]
    [InlineData('\u0301', null)]
    public void BadgeLabels(char c, string? label) => Assert.Equal(label, BadgeLabel(c));

    [Fact]
    public void UnusualSpaces()
    {
        Assert.All("\u00A0\u1680\u2000\u200A\u202F\u205F\u3000", c => Assert.True(IsUnusualSpace(c)));
        Assert.All(" \u200B", c => Assert.False(IsUnusualSpace(c)));
    }

    [Fact]
    public void BadgeReplacesCharacterWithLabelWidthAndShiftsOffsets()
    {
        var layout = GetLayout("65001:\u200B100")!;
        Assert.Equal("65001:      100", layout.Display);
        Assert.Equal([new(MarkerKind.Badge, new(6, 12), false, "U+200B")], layout.Markers);
        Assert.Null(layout.TrailingStart);
        // Before the badge, after it, and the end of the line.
        Assert.Equal([6, 12, 15], new[] { 6, 7, 10 }.Select(layout.DisplayOffset));
        // Inside the badge, to the nearer edge; halfway goes to the start.
        Assert.Equal([0, 6, 6, 6, 7, 7, 10], new[] { 0, 6, 7, 9, 10, 12, 15 }.Select(layout.SourceOffset));
    }

    [Fact]
    public void OffsetsAfterSeveralBadges()
    {
        var layout = GetLayout("a\0b\ac")!;
        Assert.Equal("a   b   c", layout.Display);
        Assert.Equal([1, 4, 5, 8, 9], new[] { 1, 2, 3, 4, 5 }.Select(layout.DisplayOffset));
        Assert.Equal([0, 1, 1, 2, 2, 3, 3, 4, 4, 5], Enumerable.Range(0, 10).Select(layout.SourceOffset));
    }

    [Fact]
    public void TabsAndUnusualSpacesKeepTheirOffsets()
    {
        var layout = GetLayout("\tHello\u00A0world")!;
        Assert.Equal("\tHello\u00A0world", layout.Display);
        Assert.Equal([new(MarkerKind.Tab, new(0, 1), false), new(MarkerKind.UnusualSpace, new(6, 7), false)], layout.Markers);
        Assert.Equal(12, layout.DisplayOffset(12));
    }

    [Fact]
    public void BadgesAtStartAndEndAndAfterSurrogatePairs()
    {
        var layout = GetLayout("\u200B📍x\a")!;
        Assert.Equal("      📍x   ", layout.Display);
        Assert.Equal([new(0, 6), new(9, 12)], layout.Markers.Select(marker => marker.Range));
        Assert.Equal([0, 6, 8, 9, 12], new[] { 0, 1, 3, 4, 5 }.Select(layout.DisplayOffset));
        // Only badges move offsets, not tabs or wide and combining characters.
        var wide = GetLayout("\t東京\u200Be\u0301📍")!;
        Assert.Equal("\t東京      e\u0301📍", wide.Display);
        Assert.Equal([1, 3, 4, 6, 8], new[] { 1, 3, 9, 11, 13 }.Select(wide.SourceOffset));
    }

    [Theory]
    [InlineData("\u200B📍x\a")]
    [InlineData("a\0b\ac")]
    [InlineData("\tx\uFEFF\uFEFFy  ")]
    [InlineData("e\u0301\u00AD東")]
    public void SourceOffsetRoundTrips(string line)
    {
        var layout = GetLayout(line)!;
        for (int offset = 0; offset <= line.Length; offset++) Assert.Equal(offset, layout.SourceOffset(layout.DisplayOffset(offset)));
    }

    [Fact]
    public void TrailingWhitespaceIsMarked()
    {
        var layout = GetLayout("mtu 9000 \t ")!;
        Assert.Equal(8, layout.TrailingStart);
        Assert.Equal([new(MarkerKind.Space, new(8, 9), true), new(MarkerKind.Tab, new(9, 10), true), new(MarkerKind.Space, new(10, 11), true)],
            layout.Markers);
        var badged = GetLayout("x \u200B ")!;
        Assert.Equal("x        ", badged.Display);
        Assert.Equal(8, badged.TrailingStart);
        Assert.Equal([MarkerKind.Badge, MarkerKind.Space], badged.Markers.Select(marker => marker.Kind));
        Assert.Equal([false, true], badged.Markers.Select(marker => marker.Trailing));
        Assert.Null(GetLayout("abc   ", atLineEnd: false));
        Assert.NotNull(GetLayout("abc   "));
    }

    [Theory]
    [InlineData("Total number of prefixes 11 ", " ")]
    [InlineData("a \t\u00A0", " \t\u00A0")]
    [InlineData("a b", "")]
    [InlineData("   ", "   ")]
    [InlineData("", "")]
    public void TrailingWhitespaceOfALine(string line, string trailing) => Assert.Equal(trailing, TrailingWhitespace(line));
}

public class ViewGeometryTests
{
    [Fact]
    public void AsciiOffsets()
    {
        static int Edge(double x) => HitTest.OffsetAt(x, 8, 10, HitTest.Rounding.NearestEdge);
        static int Under(double x) => HitTest.OffsetAt(x, 8, 10, HitTest.Rounding.CharacterUnder);
        // Halfway goes right; left of the text and past its end are clamped.
        Assert.Equal([0, 0, 1, 2, 3, 0, 10, 10], new[] { 0, 3.9, 4, 19, 21, -30, 79, 500 }.Select(Edge));
        Assert.Equal([0, 0, 1, 2, 0, 10], new[] { 0, 7.9, 8, 21, -1, 500 }.Select(Under));
        Assert.Equal(0, HitTest.OffsetAt(5, 0, 10, HitTest.Rounding.NearestEdge));
    }

    [Fact]
    public void SourceOffsetInsideABadge()
    {
        // U+200B at line offset 6 is drawn as a six-column badge at 6 to 12.
        var layout = GetLayout("65001:\u200B100")!;
        int[] at = [5, 6, 8, 10, 11, 12, 13];
        Assert.Equal([5, 6, 6, 7, 7, 7, 8], at.Select(k => HitTest.SourceOffset(k, layout, HitTest.Rounding.NearestEdge)));
        // Anywhere over the badge is the badged character, and after it the next one.
        Assert.Equal([5, 6, 6, 6, 6, 7, 8], at.Select(k => HitTest.SourceOffset(k, layout, HitTest.Rounding.CharacterUnder)));
        var several = GetLayout("a\0b\ac")!;
        Assert.Equal([0, 1, 1, 1, 2, 3, 3, 3, 4, 5],
            Enumerable.Range(0, 10).Select(k => HitTest.SourceOffset(k, several, HitTest.Rounding.CharacterUnder)));
    }

    [Fact]
    public void HorizontalRevealColumns()
    {
        Assert.Equal([0, 3, 11], HorizontalReveal.Columns([0, 3, 11], "10.0.0.0/24"));
        Assert.Equal([], HorizontalReveal.Columns([], "abc"));
        // The tab runs to column 4; U+200B is drawn as a six-column badge.
        Assert.Equal([1, 4, 5], HorizontalReveal.Columns([1, 2, 3], "a\tb"));
        Assert.Equal([2, 8], HorizontalReveal.Columns([2, 3], "ab\u200Bc"));
    }

    [Fact]
    public void HorizontalRevealScroll()
    {
        Assert.Null(HorizontalReveal.ScrollX(100, 107, 0, 500, 7));
        Assert.Null(HorizontalReveal.ScrollX(1000, 1007, 900, 1400, 7));
        // Sixteen columns of context, unless that is more than a third of the width.
        Assert.Equal(300_000 - 16 * 7, HorizontalReveal.ScrollX(300_000, 300_007, 0, 600, 7));
        Assert.Equal(0, HorizontalReveal.ScrollX(50, 57, 900, 1500, 7));
        Assert.Equal(950, HorizontalReveal.ScrollX(1000, 1007, 0, 150, 7));
        // Partly visible counts as off screen.
        Assert.Equal(495 - 112, HorizontalReveal.ScrollX(495, 502, 0, 500, 7));
    }

    [Fact]
    public void BottomInset()
    {
        // A 16 px corner needs 16 - √87 + 1 ≈ 7.67, rounded up to the pixel.
        Assert.Equal(8, ChangeMapTrack.BottomInset(16, pixel: 0.5));
        Assert.Equal(8, ChangeMapTrack.BottomInset(16));
        Assert.Equal(15, ChangeMapTrack.BottomInset(26, pixel: 0.5));
        Assert.Equal(4, ChangeMapTrack.BottomInset(0));
        Assert.Equal(4, ChangeMapTrack.BottomInset(3));
        Assert.Equal(4, ChangeMapTrack.BottomInset(6, pixel: 0.5));
    }

    [Fact]
    public void ChangeMapMarkersAndKnob()
    {
        var track = new ChangeMapTrack(108, 4, 4);
        Assert.Equal(100, track.Length);
        Assert.Equal((4, 10), track.Marker(new(0, 10), 100));
        Assert.Equal((94, 10), track.Marker(new(90, 100), 100));
        // One row of 10,000 is drawn 2 tall, ending at the track's end.
        Assert.Equal((102, 2), track.Marker(new(9999, 10000), 10000));
        Assert.Equal((4, 2), track.Marker(new(0, 1), 10000));

        var rounded = new ChangeMapTrack(112, 4, 8);
        Assert.Equal((94, 10), rounded.Marker(new(90, 100), 100));
        Assert.Equal((4, 25), rounded.Knob(0, 0.25));
        Assert.Equal((79, 25), rounded.Knob(0.75, 0.25));
        // At least 16, still ending at the track's end.
        var small = rounded.Knob(0.99, 0.01);
        Assert.Equal(88, small.Y, 1e-9);
        Assert.Equal(16, small.Height);
        Assert.Equal([0, 1, 0.5, 0, 1], new[] { 4, 79, 41.5, -50, 500 }.Select(y => rounded.Fraction(y, 25)!.Value));
        Assert.Null(rounded.Fraction(4, 100));
    }
}
