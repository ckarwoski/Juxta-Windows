using System.Text;
using System.Text.RegularExpressions;
using Juxta.Core;

namespace Juxta.Core.Tests;

public class SavedComparisonTests
{
    /// <summary>2026-10-21T18:03:12Z, whole seconds as the file stores them.</summary>
    private static readonly DateTimeOffset Date = DateTimeOffset.FromUnixTimeSeconds(1_792_605_792);
    private static readonly DiffOptions NoOptions = new();

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);
    private static SavedSide Pasted(string text, string name) => SavedSide.From(TextDocument.FromText(text, name), null);
    private static SavedComparison Sample(string left = "a\nb\n", string right = "a\nc\n") => new()
    {
        Note = "CHG0012345", Saved = Date, Options = NoOptions, Left = Pasted(left, "pre"), Right = Pasted(right, "post"),
    };
    private static SavedComparison Reopen(SavedComparison saved) => SavedComparison.Decode(saved.Encode());
    private static string Encoded(SavedComparison saved) => Encoding.UTF8.GetString(saved.Encode());
    private static byte[] Edited(SavedComparison saved, params (string Old, string New)[] changes)
    {
        var text = Encoded(saved);
        foreach (var (old, replacement) in changes)
        {
            Assert.Contains(old, text);
            text = text.Replace(old, replacement);
        }
        return Utf8(text);
    }

    [Fact]
    public void SavedTextKeepsPastedLines()
    {
        Assert.Equal("a\nb\n", TextDocument.FromText("a\r\nb", "p").SavedText);
        foreach (var text in new[] { "a", "a\n\n", "\n", "  a\t\n\nb", "a\nb\n" })
        {
            var document = TextDocument.FromText(text, "p");
            Assert.Equal(document.Lines, TextDocument.FromText(document.SavedText, "p").Lines);
        }
    }

    [Fact]
    public void FixturePairsRoundTrip()
    {
        foreach (var pair in Fixtures.Numbers.Where(number => number != "11"))
        {
            var (left, right) = Fixtures.Load(pair);
            var reopened = Reopen(SavedComparison.From(left, right, NoOptions, File.ReadAllBytes(left.Path!), File.ReadAllBytes(right.Path!)));
            var (newLeft, newRight) = reopened.ToDocuments();
            foreach (var (side, document, original) in new[] { (reopened.Left, newLeft, left), (reopened.Right, newRight, right) })
            {
                Assert.Equal(File.ReadAllBytes(original.Path!), side.Bytes);
                Assert.True(side.MatchesDigest);
                Assert.Equal(original.Path, side.Source);
                Assert.Equal(original.Lines, document.Lines);
                Assert.Equal(original.Format, document.Format);
                Assert.Equal(original.Digest, document.Digest);
                Assert.Equal(original.Name, document.Name);
                Assert.Null(document.Path);
            }
        }
    }

    [Fact]
    public void PastedSideStaysPasted()
    {
        // A trailing empty line and CRLF input: pasted text keeps its lines, not its bytes.
        var reopened = Reopen(Sample("one\r\ntwo\r\n\r\n", ""));
        Assert.Equal(Utf8("one\ntwo\n\n"), reopened.Left.Bytes);
        Assert.True(reopened.Left.IsPasted);
        var (left, right) = reopened.ToDocuments();
        Assert.Equal(["one", "two", ""], left.Lines);
        Assert.Equal("pre", left.Name);
        Assert.Null(left.Format);
        Assert.Null(left.Digest);
        Assert.Equal([], right.Lines);
        Assert.Null(left.IsByteIdenticalTo(right));
    }

    [Fact]
    public void NewlinesInValuesAreSavedAsSpaces()
    {
        var sample = Sample();
        var saved = sample with { Note = "CHG0012345\npost-change\r\ncore1\rdone", Left = sample.Left with { Name = "show ip bgp\nsummary" } };
        Assert.Contains("\nnote: CHG0012345 post-change core1 done\n", Encoded(saved));
        Assert.Contains("\nname: show ip bgp summary\n", Encoded(saved));
        Assert.Equal("CHG0012345 post-change core1 done", Reopen(saved).Note);
        Assert.Equal("show ip bgp summary", Reopen(saved).Left.Name);
    }

    [Fact]
    public void OptionsAndDateRoundTrip()
    {
        // The offset depends on the time zone the test runs in.
        Assert.Matches(@"^juxta-comparison 1\nsaved: \d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(Z|[+-]\d\d:\d\d)\n", Encoded(Sample()));
        Assert.Contains("\noptions:\n", Encoded(Sample()));
        foreach (var options in new DiffOptions[] { new(), new() { IgnoreTimers = true }, new() { IgnoreWhitespace = true, IgnoreCase = true, IgnoreTimers = true } })
        {
            var reopened = Reopen(Sample() with { Options = options });
            Assert.Equal(options, reopened.Options);
            Assert.Equal(Date, reopened.Saved);
            Assert.Equal("CHG0012345", reopened.Note);
        }
        Assert.Contains("\noptions: ignore-whitespace ignore-case ignore-timers\n", Encoded(Sample() with
        {
            Options = new() { IgnoreWhitespace = true, IgnoreCase = true, IgnoreTimers = true },
        }));
    }

    [Fact]
    public void FormatMatchesTheSpec()
    {
        var saved = Sample("x\n", "y");
        Assert.EndsWith($"\n\nleft\nname: pre\nsource: pasted\nbytes: 2\nsha256: {saved.Left.Sha256}\n"
            + $"\nright\nname: post\nsource: pasted\nbytes: 2\nsha256: {saved.Right.Sha256}\n"
            + "\n--- left\nx\n\n--- right\ny\n\n", Encoded(saved));
        Assert.Equal("73cb3858a687a8494ca3323053016282f3dad39d42cf62ca4e79dda2aac7d9ac", saved.Left.Sha256); // printf 'x\n' | sha256sum
    }

    [Fact]
    public void OddBodiesRoundTrip()
    {
        const string tricky = "a\n--- right\nb\n--- left\nbytes: 3\n";
        var reopened = Reopen(Sample(tricky, tricky));
        Assert.Equal(Utf8(tricky), reopened.Left.Bytes);
        Assert.Equal(Utf8(tricky), reopened.Right.Bytes);
        // CR only, no final newline; UTF-16 whose bytes include 0x0A; and an empty file.
        foreach (var body in new[] { Utf8("x\ry\r\n--- right"), [0xFF, 0xFE, 0x0A, 0x00, 0x41, 0x00], [] })
        {
            var document = TextDocument.FromFile(body, "f");
            var side = SavedSide.From(document, body);
            var file = Reopen(new() { Options = NoOptions, Left = side, Right = side });
            Assert.Equal(body, file.Left.Bytes);
            Assert.Equal(body, file.Right.Bytes);
            Assert.True(file.Right.MatchesDigest);
            Assert.Equal(document.Lines, file.ToDocuments().Left.Lines);
            Assert.Equal(document.Format, file.ToDocuments().Left.Format);
        }
    }

    [Fact]
    public void SavingChangedFileThrows()
    {
        var document = TextDocument.FromFile(Utf8("a\n"), "post.txt");
        Assert.Equal("“post.txt” changed since it was loaded.",
            Assert.Throws<SavedComparisonException>(() => SavedSide.From(document, Utf8("b\n"))).Message);
        Assert.Equal("“post.txt” can’t be found where it was loaded from.",
            Assert.Throws<SavedComparisonException>(() => SavedSide.From(document, null)).Message);
        SavedSide.From(document, Utf8("a\n"));
        // Without a path, the name is the source: "-" for standard input, which isn't a path.
        var input = SavedSide.From(TextDocument.FromFile(Utf8("a\n"), "-"), Utf8("a\n"));
        Assert.Equal("-", input.Source);
        Assert.Null(input.Path);
        Assert.Null(Pasted("a\n", "p").Path);
        Assert.Equal(@"C:\a\x", new SavedSide("x", @"C:\a\x", []).Path);
    }

    [Fact]
    public void ParsesASlice()
    {
        byte[] data = [0xAA, 0xBB, .. Sample().Encode()];
        var reopened = SavedComparison.Decode(data.AsMemory(2));
        Assert.Equal(Utf8("a\nc\n"), reopened.Right.Bytes);
        Assert.True(reopened.Right.MatchesDigest);
    }

    // Saving again

    /// <summary>A comparison of two files, as saved from disk.</summary>
    private static SavedComparison Files(string left, string right) => SavedComparison.From(
        TextDocument.FromFile(Utf8(left), "pre.txt", @"C:\l\pre.txt"), TextDocument.FromFile(Utf8(right), "post.txt", "/r/post.txt"),
        NoOptions, Utf8(left), Utf8(right)) with { Saved = Date };

    /// <summary>Reopens the data and saves it again, as the app and <c>juxta-diff --save</c> do.</summary>
    private static SavedComparison Resave(byte[] data, bool swapped = false)
    {
        var opened = SavedComparison.Decode(data);
        var (left, right) = opened.ToDocuments();
        return Reopen(swapped
            ? SavedComparison.From(right, left, opened.Options, previousLeft: opened.Right, previousRight: opened.Left)
            : SavedComparison.From(left, right, opened.Options, previousLeft: opened.Left, previousRight: opened.Right));
    }

    [Theory]
    [InlineData("one\r\ntwo\r\n", "one\nthree")]
    [InlineData("same\n", "same\n")] // each side's own source is kept though the bytes match
    public void ResavingKeepsSourcesAndBytes(string left, string right)
    {
        var saved = Files(left, right);
        var again = Resave(saved.Encode());
        Assert.Equal((@"C:\l\pre.txt", "/r/post.txt"), (again.Left.Source, again.Right.Source));
        Assert.Equal(("pre.txt", "post.txt"), (again.Left.Name, again.Right.Name));
        Assert.Equal(saved.Left.Bytes, again.Left.Bytes);
        // Swapped panes pass their own sides first, so the sources swap with them.
        var swapped = Resave(saved.Encode(), swapped: true);
        Assert.Equal(("/r/post.txt", @"C:\l\pre.txt"), (swapped.Left.Source, swapped.Right.Source));
        Assert.Equal(saved.Right.Bytes, swapped.Left.Bytes);
        // A document matching neither side still needs its file.
        Assert.Throws<SavedComparisonException>(() =>
            SavedSide.From(TextDocument.FromFile(Utf8("other\n"), "other.txt"), null, saved.Left, saved.Right));
    }

    [Fact]
    public void ResavingAnEditedSideKeepsItEdited()
    {
        var saved = Files("aaa\n", "bbb\n");
        // Edited to something new, and to the left side's bytes.
        foreach (var body in new[] { "BBB\n", "aaa\n" })
        {
            var again = Resave(Edited(saved, ("--- right\nbbb\n", "--- right\n" + body)));
            Assert.True(again.Left.MatchesDigest);
            Assert.False(again.Right.MatchesDigest);
            Assert.Equal("/r/post.txt", again.Right.Source);
            Assert.Equal(saved.Right.Sha256, again.Right.Sha256);
            Assert.Equal(Utf8(body), again.Right.Bytes);
            Assert.Equal("The right side was edited after it was saved", again.EditedNotice);
        }
        var pasted = Resave(Edited(Sample(), ("a\nc\n", "a\nC\n")));
        Assert.True(pasted.Left.MatchesDigest);
        Assert.False(pasted.Right.MatchesDigest);
        Assert.True(pasted.Right.IsPasted);
        Assert.Equal(Sample().Right.Sha256, pasted.Right.Sha256);
        Assert.Equal(["a", "C"], pasted.ToDocuments().Right.Lines);
    }

    [Fact]
    public void PreviousSidesThatDoNotMatchAreIgnored()
    {
        // Pasted text offered an edited side with other lines: a fresh, intact side.
        var edited = SavedComparison.Decode(Edited(Sample(), ("a\nc\n", "a\nC\n")));
        var side = SavedSide.From(edited.ToDocuments().Left, null, edited.Right);
        Assert.Equal(Utf8("a\nb\n"), side.Bytes);
        Assert.True(side.MatchesDigest);
        // A file opened over pasted text, or over a snapshot side, with the same bytes is read again.
        var fresh = TextDocument.FromFile(edited.Right.Bytes, "f.txt", @"C:\new\f.txt");
        var read = SavedSide.From(fresh, edited.Right.Bytes, edited.Left, edited.Right);
        Assert.Equal(@"C:\new\f.txt", read.Source);
        Assert.True(read.MatchesDigest);
        Assert.Throws<SavedComparisonException>(() => SavedSide.From(fresh, null, edited.Right));
    }

    [Fact]
    public void SavingNames()
    {
        var saved = Sample("x\n", "x\n");
        var (left, right) = saved.ToDocuments();
        var again = SavedComparison.From(left, right, NoOptions, previousLeft: saved.Left, previousRight: saved.Right, rightName: "renamed");
        Assert.Equal(("pre", "renamed"), (again.Left.Name, again.Right.Name));
        Assert.True(again.Left.IsPasted && again.Right.IsPasted);
        Assert.Equal(saved.Left.Bytes, again.Left.Bytes);
    }

    // Reading

    [Fact]
    public void ReadsLeniently()
    {
        var data = Edited(Sample(), ("options:\n", "options: ignore-colour  ignore-case\n"), ("note: ", "colour: blue\nnote: "),
            ("source: pasted\n", "source: pasted\nencoding-hint: utf-8\n"));
        var reopened = SavedComparison.Decode(data);
        Assert.Equal(new() { IgnoreCase = true }, reopened.Options);
        Assert.Equal("CHG0012345", reopened.Note);
        Assert.Equal(Utf8("a\nc\n"), reopened.Right.Bytes);
        // Keys out of place are ignored.
        var misplaced = SavedComparison.Decode(Edited(Sample(), ("\nright\n", "\nright\nnote: misplaced\noptions: ignore-case\n"),
            ("note: CHG0012345\n", "note: CHG0012345\nname: misplaced\n")));
        Assert.Equal(("CHG0012345", "pre", "post"), (misplaced.Note, misplaced.Left.Name, misplaced.Right.Name));
        Assert.Equal(NoOptions, misplaced.Options);
    }

    [Theory]
    [InlineData("2026-10-21T18:03:12Z")]
    [InlineData("2026-10-21T14:03:12-04:00")]
    [InlineData("2026-10-22T03:03:12+09:00")]
    public void ReadsDatesInAnyOffset(string written) =>
        Assert.Equal(Date, SavedComparison.Decode(Utf8(Regex.Replace(Encoded(Sample()), "saved: [^\n]*", "saved: " + written))).Saved);

    [Fact]
    public void BadFilesThrow()
    {
        static void Rejects(ReadOnlyMemory<byte> data, string message) =>
            Assert.Contains(message, Assert.Throws<SavedComparisonException>(() => SavedComparison.Decode(data)).Message);
        var saved = Sample("left body\n", "right body\n");
        var data = saved.Encode();
        Rejects(data.AsMemory(0, data.Length - 5), "right side’s 11 bytes run past the end");
        Rejects(data.AsMemory(0, data.Length - 1), "right side isn’t followed by a newline");
        Rejects(Edited(saved, ("bytes: 10", "bytes: 9999")), "left side’s 9999 bytes run past the end");
        Rejects(Edited(saved, ("bytes: 10", "bytes: 99999999999")), "left side’s 99999999999 bytes run past the end");
        Rejects(Edited(saved, ("bytes: 10", "bytes: 9")), "left side isn’t followed by a “--- right” line");
        Rejects(Edited(saved, ("bytes: 10", "bytes: ten")), "left side’s byte count isn’t a number");
        Rejects(Edited(saved, ("bytes: 11\n", "")), "“bytes” line for the right side is missing");
        Rejects(Edited(saved, ("\nname: pre", "")), "“name” line for the left side is missing");
        Rejects(Edited(saved, ($"sha256: {saved.Left.Sha256}\n", "")), "“sha256” line for the left side is missing");
        Rejects(Edited(saved, ("name: post\nsource: pasted\n", "name: post\n")), "“source” line for the right side is missing");
        Rejects(Edited(saved, ("--- left\n", "")), "no “--- left” line");
        Rejects(Edited(saved, ("saved: 2026", "saved: soon")), "“saved” date isn’t readable");
        Rejects(Edited(saved, ("juxta-comparison 1", "juxta-comparison 2")), "newer version of Juxta (format 2)");
        Rejects(Edited(saved, ("juxta-comparison 1", "hello")), "first line");
        Rejects(default, "first line");
        // A side that isn't text opens, but not as a document.
        var binary = new SavedSide("left.bin", "/tmp/left.bin", [0, 1, 2, 3, 0, 0, 5]);
        var reopened = Reopen(saved with { Left = binary });
        Assert.Equal("“left.bin” appears to be a binary file.",
            Assert.Throws<BinaryFileException>(() => reopened.ToDocuments()).Message);
    }

    [Fact]
    public void EditedNotice()
    {
        var saved = Sample("left body\n", "right body\n");
        string? Notice(params (string, string)[] edits) => SavedComparison.Decode(Edited(saved, edits)).EditedNotice;
        Assert.Null(Notice());
        Assert.Equal("The left side was edited after it was saved", Notice(("left body", "LEFT body")));
        Assert.Equal("The right side was edited after it was saved", Notice(("right body", "RIGHT body")));
        Assert.Equal("Both sides were edited after they were saved", Notice(("left body", "LEFT body"), ("right body", "RIGHT body")));
    }

    [Fact]
    public void GivenOptionsReplaceSavedOnes()
    {
        var saved = Sample() with { Options = new() { IgnoreWhitespace = true, IgnoreTimers = true } };
        Assert.Equal(saved.Options, saved.OptionsGiven(NoOptions));
        // Any option given replaces the saved set, not just the options named.
        Assert.Equal(new() { IgnoreCase = true }, saved.OptionsGiven(new() { IgnoreCase = true }));
    }
}
