using Juxta.Core;

namespace Juxta.Core.Tests;

/// <summary>Loader and "never claim identical" checks driven by Fixtures/pairs.</summary>
public class FixtureTests
{
    private static readonly DiffOptions TimersOnly = new() { IgnoreTimers = true };

    /// <summary>Same lines on both sides; the only differences are the given format aspects.</summary>
    [Theory]
    [InlineData("01", FormatAspect.LineEndings)]
    [InlineData("02", FormatAspect.LineEndings)]
    [InlineData("03", FormatAspect.LineEndings)]
    [InlineData("04", FormatAspect.FinalNewline)]
    [InlineData("05", FormatAspect.ByteOrderMark)]
    [InlineData("06", FormatAspect.Encoding)]
    [InlineData("07", FormatAspect.Encoding)]
    [InlineData("08", FormatAspect.Encoding)]
    public void HiddenOnly(string pair, FormatAspect aspect)
    {
        var (left, right) = Fixtures.Load(pair);
        Assert.Equal(left.Lines, right.Lines);
        Assert.True(Comparator.Compare(left.Lines, right.Lines).IsIdentical);
        Assert.Equal([aspect], left.HiddenDifferencesFrom(right));
        Assert.False(left.IsByteIdenticalTo(right));
    }

    [Fact]
    public void Labels()
    {
        var (lf, cr) = Fixtures.Load("02");
        Assert.Equal(11, cr.Lines.Length);
        Assert.Equal(LineEndings.Cr, cr.Format!.LineEndings);
        Assert.Equal("LF", lf.Format!.Label(FormatAspect.LineEndings));
        Assert.Equal("mixed line endings", Fixtures.Load("03").Left.Format!.Label(FormatAspect.LineEndings));
        Assert.Equal("no final newline", Fixtures.Load("04").Right.Format!.Label(FormatAspect.FinalNewline));
        Assert.Equal(TextEncoding.Utf16LittleEndian, Fixtures.Load("06").Left.Format!.Encoding);
        Assert.Equal(TextEncoding.Utf16BigEndian, Fixtures.Load("07").Left.Format!.Encoding);
        Assert.Equal(TextEncoding.WindowsLatin1, Fixtures.Load("08").Left.Format!.Encoding);
        Assert.Contains(" description Café Zürich - uplink", Fixtures.Load("08").Left.Lines);
    }

    [Fact]
    public void InvalidUtf8OnlyAffectsItsOwnLine()
    {
        var (left, right) = Fixtures.Load("09");
        Assert.Equal(TextEncoding.InvalidUtf8, right.Format!.Encoding);
        Assert.Single(left.Lines.Zip(right.Lines), pair => pair.First != pair.Second);
        Assert.Contains(" description Café Zürich – uplink", right.Lines);
    }

    [Fact]
    public void BinaryDetection()
    {
        var (left, right) = Fixtures.Load("10");
        Assert.Equal((200, 200), (left.Lines.Length, right.Lines.Length));
        var error = Assert.Throws<BinaryFileException>(() => TextDocument.Load(Fixtures.File("11", "left")));
        Assert.Equal("“left.bin” appears to be a binary file.", error.Message);
    }

    [Theory]
    [InlineData("12")]
    [InlineData("14")]
    public void IdenticalFiles(string pair)
    {
        var (left, right) = Fixtures.Load(pair);
        Assert.True(Comparator.Compare(left.Lines, right.Lines).IsIdentical);
        Assert.Equal([], left.HiddenDifferencesFrom(right));
        Assert.True(left.IsByteIdenticalTo(right));
    }

    [Fact]
    public void UnicodeNormalizationIsADifference()
    {
        var (left, right) = Fixtures.Load("19");
        Assert.Equal(4, Comparator.Compare(left.Lines, right.Lines).ChangedLines);
        Assert.Single(Comparator.Compare(["Caf\u00E9"], ["Cafe\u0301"]).Hunks);
    }

    [Fact]
    public void IgnoreTimersLeavesOnlyRealChanges()
    {
        static DiffResult Compare(string pair, DiffOptions? options = null)
        {
            var (left, right) = Fixtures.Load(pair);
            var result = Comparator.Compare(left.Lines, right.Lines, options);
            Check.RebuildsBothFiles(result, left.Lines.Length, right.Lines.Length);
            return result;
        }
        static (int, int, int) Counts(DiffResult result) => (result.ChangedLines, result.DeletedLines, result.InsertedLines);

        // Route ages: only the adds and deletes are left.
        Assert.Equal((0, 1, 3), Counts(Compare("40", TimersOnly)));
        Assert.Equal(2, Compare("40", TimersOnly).Hunks.Length);
        Assert.Equal((0, 0, 1), Counts(Compare("22", TimersOnly)));
        Assert.Single(Compare("22", TimersOnly).Hunks);
        Assert.True(Compare("22").ChangedLines > 30);

        // Show output: the real changes among look-alikes stay, highlighted without the timers.
        Assert.Equal((6, 0, 0), Counts(Compare("23", TimersOnly)));
        Assert.Equal(11, Compare("23").ChangedLines);
        var (left, right) = Fixtures.Load("23");
        string[] Lit(string prefix) => Check.Lit(left.Lines.First(line => line.StartsWith(prefix, StringComparison.Ordinal)),
            right.Lines.First(line => line.StartsWith(prefix, StringComparison.Ordinal)), TimersOnly)!.Value.Right;
        Assert.Equal(["INIT/DROTHER"], Lit("10.255.0.3        1"));
        Assert.Equal(["Idle"], Lit("10.255.0.3      4"));

        // show interfaces: the four Last input lines drop out; counters still show.
        Assert.Equal(Compare("39").ChangedLines - 4, Compare("39", TimersOnly).ChangedLines);
    }

    /// <summary>
    /// The rule behind all of the above: if two files' bytes differ, Juxta must show it, either as changed lines
    /// or as a hidden (format) difference.
    /// </summary>
    [Fact]
    public void DifferentBytesAreNeverReportedIdentical()
    {
        Assert.True(Fixtures.Numbers.Count() > 40);
        foreach (var pair in Fixtures.Numbers.Where(number => number != "11"))
        {
            var (left, right) = Fixtures.Load(pair);
            bool bytesDiffer = !File.ReadAllBytes(left.Path!).AsSpan().SequenceEqual(File.ReadAllBytes(right.Path!));
            var result = Comparator.Compare(left.Lines, right.Lines);
            bool shown = !result.IsIdentical || left.HiddenDifferencesFrom(right).Length > 0 || left.IsByteIdenticalTo(right) == false;
            Assert.True(bytesDiffer == shown, pair);
            Assert.True(left.IsByteIdenticalTo(right) == !bytesDiffer, pair);
            Check.RebuildsBothFiles(result, left.Lines.Length, right.Lines.Length);
        }
    }
}
