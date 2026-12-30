using System.Text;
using Juxta.Core;

namespace Juxta.Core.Tests;

public class TextDocumentTests
{
    private static TextFormat Format(params byte[] bytes) => TextDocument.FromFile(bytes, "t").Format!;
    private static TextFormat Format(string text) => Format(Encoding.UTF8.GetBytes(text));
    private static string[] Lines(params byte[] bytes) => TextDocument.FromFile(bytes, "t").Lines;

    [Fact]
    public void LineSplitting()
    {
        static string[] Split(string text) => TextDocument.FromText(text, "t").Lines;
        Assert.Equal(["a", "b", "", "c"], Split("\uFEFFa\r\nb\n\nc"));
        Assert.Equal(["a"], Split("a\n"));
        Assert.Equal([], Split(""));
        Assert.Equal(["a", "b", "c"], Split("a\rb\rc"));
        Assert.Equal(["a", "", "b", "", "c"], Split("a\r\r\nb\n\rc\r"));
    }

    [Fact]
    public void FormatOfLoadedFiles()
    {
        Assert.Equal(LineEndings.Lf, Format("a\nb\n").LineEndings);
        Assert.False(Format("a\r\nb").EndsWithNewline);
        Assert.Equal(LineEndings.Lf | LineEndings.CrLf, Format("a\r\nb\n").LineEndings);
        Assert.True(Format("").EndsWithNewline);
        Assert.True(Format(0xEF, 0xBB, 0xBF, 0x61).HasBom);
        Assert.Equal(TextEncoding.WindowsLatin1, Format(0x61, 0xE9, 0x0A).Encoding);
        // A byte order mark says the file is UTF-8, even if every other byte above ASCII is invalid.
        var marked = Format(0xEF, 0xBB, 0xBF, 0x63, 0x61, 0x66, 0xE9, 0x0A);
        Assert.Equal(TextEncoding.InvalidUtf8, marked.Encoding);
        Assert.True(marked.HasBom);
        // One line without a line break has no line endings to disagree about.
        Assert.Equal([FormatAspect.FinalNewline], Format("a").DifferencesFrom(Format("a\r\n")));
        Assert.Throws<BinaryFileException>(() => Format(0x61, 0x00, 0x62, 0x63, 0x00, 0x00));
    }

    [Fact]
    public void WindowsLatin1()
    {
        Assert.Equal(["\u201Cquoted\u201D \u20AC5 \u2013 é"], Lines([0x93, .. "quoted"u8, 0x94, 0x20, 0x80, .. "5 "u8, 0x96, 0x20, 0xE9]));
        // Bytes Windows Latin 1 doesn't define: the line is read as Latin 1.
        Assert.Equal(["\u0081\u0093"], Lines(0x81, 0x93));
    }

    /// <summary>A U+FEFF after a UTF-16 byte order mark is text; only the mark itself is dropped.</summary>
    [Fact]
    public void Utf16KeepsLiteralFeff()
    {
        var little = TextDocument.FromFile([0xFF, 0xFE, 0xFF, 0xFE, 0x61, 0, 0x0A, 0], "le");
        Assert.Equal(["\uFEFFa"], little.Lines);
        Assert.True(little.Format!.HasBom);
        Assert.Equal(["\uFEFFa"], Lines(0xFE, 0xFF, 0xFE, 0xFF, 0, 0x61, 0, 0x0A));
        var plain = Lines(0xFF, 0xFE, 0x61, 0, 0x0A, 0);
        Assert.Equal(["a"], plain);
        Assert.Single(Comparator.Compare(little.Lines, plain).Hunks);
    }

    [Fact]
    public void Utf32IsBinary()
    {
        Assert.Throws<BinaryFileException>(() => Lines(0xFF, 0xFE, 0, 0, 0x61, 0, 0, 0, 0x0A, 0, 0, 0));
        Assert.Throws<BinaryFileException>(() => Lines(0, 0, 0xFE, 0xFF, 0, 0, 0, 0x61, 0, 0, 0, 0x0A));
    }

    /// <summary>A UTF-16 file cut short in the middle of a character still shows that it differs.</summary>
    [Fact]
    public void OddLastByteInUtf16()
    {
        byte[] whole = [0xFF, 0xFE, 0x61, 0, 0x62, 0, 0x0A, 0];
        Assert.Equal(["ab", "\uFFFD"], Lines([.. whole, 0x5A]));
        Assert.Equal(["ab"], Lines(whole));
        Assert.Equal(["a\uFFFD"], Lines(0xFE, 0xFF, 0, 0x61, 0));
        // An unpaired surrogate can't be written back as text either.
        Assert.Equal(["\uFFFDa"], Lines(0xFF, 0xFE, 0x00, 0xD8, 0x61, 0));
    }

    [Fact]
    public void Utf16WithoutBom()
    {
        const string text = "interface Gi0/1\n description uplink\n";
        var little = TextDocument.FromFile(Encoding.Unicode.GetBytes(text), "le");
        Assert.Equal(["interface Gi0/1", " description uplink"], little.Lines);
        Assert.Equal(TextEncoding.Utf16LittleEndian, little.Format!.Encoding);
        Assert.Equal("no BOM", little.Format.Label(FormatAspect.ByteOrderMark));
        var big = TextDocument.FromFile(Encoding.BigEndianUnicode.GetBytes(text), "be");
        Assert.Equal(little.Lines, big.Lines);
        Assert.Equal(TextEncoding.Utf16BigEndian, big.Format!.Encoding);
    }

    [Fact]
    public void PastedTextHasNoFormat()
    {
        var pasted = TextDocument.FromText("a\r\nb\r\n", "Pasted Text");
        Assert.Equal(["a", "b"], pasted.Lines);
        Assert.Null(pasted.Format);
        Assert.Null(pasted.Digest);
    }

    [Fact]
    public void MaxColumnsMakesRoomForBadges()
    {
        Assert.Equal(6, TextDocument.FromText("abcdef", "a").MaxColumns);
        // Three bytes for U+200B, plus six columns for its badge.
        Assert.Equal(15, TextDocument.FromText("abc\u200Bdef", "b").MaxColumns);
        Assert.Equal(5, TextDocument.FromText("a\n\tb", "c").MaxColumns);
        Assert.Equal(3, Invisibles.ExtraColumns("a\0b"));
    }
}
