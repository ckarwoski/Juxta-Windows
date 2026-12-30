using System.Security.Cryptography;
using System.Text;
using System.Text.Unicode;

namespace Juxta.Core;

public sealed class BinaryFileException(string name) : Exception($"“{name}” appears to be a binary file.");

public enum TextEncoding
{
    Utf8,
    /// <summary>Mostly UTF-8; lines that aren't valid UTF-8 were read as Windows Latin 1.</summary>
    InvalidUtf8,
    Utf16LittleEndian,
    Utf16BigEndian,
    WindowsLatin1,
}

[Flags]
public enum LineEndings { None = 0, Lf = 1, CrLf = 2, Cr = 4 }

public enum FormatAspect { Encoding, ByteOrderMark, LineEndings, FinalNewline }

/// <summary>
/// How a file's text was stored. Lines are compared after decoding and without their line endings, so
/// these are reported separately to explain files whose bytes differ while their lines don't.
/// </summary>
public sealed record TextFormat
{
    public static readonly FormatAspect[] Aspects = Enum.GetValues<FormatAspect>();

    public TextEncoding Encoding { get; init; } = TextEncoding.Utf8;
    public bool HasBom { get; init; }
    /// <summary>Every kind of line ending in the file; none if it has no line breaks.</summary>
    public LineEndings LineEndings { get; init; }
    /// <summary>False when the last line has no line ending. True for an empty file.</summary>
    public bool EndsWithNewline { get; init; } = true;

    public static string Name(FormatAspect aspect) => aspect switch
    {
        FormatAspect.Encoding => "encoding",
        FormatAspect.ByteOrderMark => "byte order mark",
        FormatAspect.LineEndings => "line endings",
        _ => "final newline",
    };

    /// <summary>How the two differ, in <see cref="Aspects"/> order.</summary>
    public FormatAspect[] DifferencesFrom(TextFormat other) => Array.FindAll(Aspects, aspect => aspect switch
    {
        FormatAspect.Encoding => Encoding != other.Encoding,
        // Part of the encoding difference when the encodings differ.
        FormatAspect.ByteOrderMark => Encoding == other.Encoding && HasBom != other.HasBom,
        // A file without line breaks has nothing to compare.
        FormatAspect.LineEndings => LineEndings != 0 && other.LineEndings != 0 && LineEndings != other.LineEndings,
        _ => EndsWithNewline != other.EndsWithNewline,
    });

    /// <summary>Short text for one aspect, or null when there is nothing worth showing for it.</summary>
    public string? Label(FormatAspect aspect) => aspect switch
    {
        FormatAspect.Encoding => Encoding switch
        {
            TextEncoding.Utf8 => "UTF-8",
            TextEncoding.InvalidUtf8 => "UTF-8 with invalid bytes",
            TextEncoding.Utf16LittleEndian => "UTF-16 LE",
            TextEncoding.Utf16BigEndian => "UTF-16 BE",
            _ => "Windows Latin 1",
        },
        FormatAspect.ByteOrderMark => Encoding is TextEncoding.Utf16LittleEndian or TextEncoding.Utf16BigEndian
            ? HasBom ? null : "no BOM"
            : HasBom ? "BOM" : null,
        FormatAspect.LineEndings => LineEndings switch
        {
            LineEndings.None => null,
            LineEndings.Lf => "LF",
            LineEndings.CrLf => "CRLF",
            LineEndings.Cr => "CR",
            _ => "mixed line endings",
        },
        _ => EndsWithNewline ? null : "no final newline",
    };
}

public sealed record TextDocument
{
    public string[] Lines { get; private init; } = [];
    public required string Name { get; init; }
    /// <summary>The full path of the file this text came from; null for pasted text.</summary>
    public string? Path { get; init; }
    /// <summary>
    /// Widest line in columns (approximate; tabs count as four, and badges for invisible characters as
    /// their label), used to size the view.
    /// </summary>
    public int MaxColumns { get; private init; }
    /// <summary>How the file was stored; null for pasted text, where it isn't meaningful.</summary>
    public TextFormat? Format { get; private init; }
    /// <summary>SHA-256 of the file's bytes as lowercase hex; null for pasted text.</summary>
    public string? Digest { get; private init; }

    private TextDocument() { }

    /// <summary>Pasted text.</summary>
    public static TextDocument FromText(string text, string name) =>
        Split(System.Text.Encoding.UTF8.GetBytes(text), null) with { Name = name };

    /// <summary>
    /// The lines as text to save, for pasted text, which has no file bytes. Each line gets its own "\n"
    /// so a trailing empty line survives.
    /// </summary>
    public string SavedText => string.Concat(Lines.Select(line => line + "\n"));

    public static TextDocument Load(string path)
    {
        path = System.IO.Path.GetFullPath(path);
        return FromFile(File.ReadAllBytes(path), System.IO.Path.GetFileName(path), path);
    }

    /// <summary>Reads file contents: detects the encoding, then splits into lines.</summary>
    /// <exception cref="BinaryFileException"/>
    public static TextDocument FromFile(byte[] data, string name, string? path = null)
    {
        TextDocument document;
        if (Utf16Encoding(data) is { } utf16)
        {
            var text = DecodeUtf16(data.AsSpan(utf16.BomLength), utf16.Encoding == TextEncoding.Utf16BigEndian);
            document = Split(System.Text.Encoding.UTF8.GetBytes(text),
                new TextFormat { Encoding = utf16.Encoding, HasBom = utf16.BomLength > 0 });
        }
        else if (data.AsSpan(0, Math.Min(data.Length, 8192)).Contains((byte)0)) throw new BinaryFileException(name);
        else document = Split(data, new TextFormat());
        return document with { Name = name, Path = path, Digest = Convert.ToHexStringLower(SHA256.HashData(data)) };
    }

    /// <summary>
    /// Ways the two files' bytes differ that their lines don't show. Empty when either side is pasted text.
    /// </summary>
    public FormatAspect[] HiddenDifferencesFrom(TextDocument other) =>
        Format is null || other.Format is null ? [] : Format.DifferencesFrom(other.Format);

    /// <summary>Whether both files have exactly the same bytes; null when either side is pasted text.</summary>
    public bool? IsByteIdenticalTo(TextDocument other) =>
        Digest is null || other.Digest is null ? null : Digest == other.Digest;

    // Decoding

    /// <summary>
    /// Recognizes UTF-16 by its byte order mark, or, without one, by NUL bytes that only appear in every
    /// other position (ASCII text stored as UTF-16).
    /// </summary>
    private static (TextEncoding Encoding, int BomLength)? Utf16Encoding(ReadOnlySpan<byte> data)
    {
        var probe = data[..Math.Min(data.Length, 8192)];
        // UTF-32 LE, whose mark starts with UTF-16's. It isn't read: its NULs make it binary.
        if (probe.StartsWith<byte>([0xFF, 0xFE, 0, 0])) return null;
        if (probe.StartsWith<byte>([0xFF, 0xFE])) return (TextEncoding.Utf16LittleEndian, 2);
        if (probe.StartsWith<byte>([0xFE, 0xFF])) return (TextEncoding.Utf16BigEndian, 2);
        if (probe.Length < 4) return null;
        int even = 0, odd = 0;
        for (int k = 0; k < probe.Length; k++)
        {
            if (probe[k] != 0) continue;
            if ((k & 1) == 0) even++; else odd++;
        }
        int pairs = probe.Length / 2;
        if (even == 0 && odd * 2 >= pairs) return (TextEncoding.Utf16LittleEndian, 0);
        if (odd == 0 && even * 2 >= pairs) return (TextEncoding.Utf16BigEndian, 0);
        return null;
    }

    /// <summary>
    /// An odd last byte, as in a file that was cut short, becomes U+FFFD, as unpaired surrogates do.
    /// </summary>
    private static string DecodeUtf16(ReadOnlySpan<byte> data, bool bigEndian)
    {
        var encoding = bigEndian ? System.Text.Encoding.BigEndianUnicode : System.Text.Encoding.Unicode;
        var text = encoding.GetString(data[..(data.Length & ~1)]);
        return (data.Length & 1) == 0 ? text : text + "\uFFFD";
    }

    /// <summary>What Windows Latin 1 has at 0x80 to 0x9F, where Latin 1 has controls. NUL where undefined.</summary>
    private const string Cp1252 =
        "\u20AC\0\u201A\u0192\u201E\u2026\u2020\u2021\u02C6\u2030\u0160\u2039\u0152\0\u017D\0" +
        "\0\u2018\u2019\u201C\u201D\u2022\u2013\u2014\u02DC\u2122\u0161\u203A\u0153\0\u017E\u0178";

    /// <summary>A line as Windows Latin 1, or as Latin 1 if it has bytes Windows Latin 1 doesn't define.</summary>
    private static string DecodeLatin1(ReadOnlySpan<byte> line)
    {
        var latin1 = System.Text.Encoding.Latin1.GetString(line);
        if (line.IndexOfAny((ReadOnlySpan<byte>)[0x81, 0x8D, 0x8F, 0x90, 0x9D]) >= 0) return latin1;
        return string.Create(latin1.Length, latin1, static (target, source) =>
        {
            for (int k = 0; k < target.Length; k++)
                target[k] = source[k] is >= '\u0080' and <= '\u009F' ? Cp1252[source[k] - 0x80] : source[k];
        });
    }

    /// <summary>
    /// Splits UTF-8 text into lines on LF, CRLF or a lone CR. <paramref name="format"/> is null for
    /// pasted text.
    /// </summary>
    private static TextDocument Split(ReadOnlySpan<byte> bytes, TextFormat? format)
    {
        bool isUtf8 = Utf8.IsValid(bytes);
        bool sawValidNonAscii = false, sawInvalid = false, hasBom = format?.HasBom ?? false, endsWithNewline = true;
        var endings = LineEndings.None;
        var lines = new List<string>();
        int maxColumns = 0;
        // Text decoded from UTF-16 has already lost its byte order mark, so a U+FEFF at its start is part
        // of the text.
        if (format is null or { Encoding: TextEncoding.Utf8 } && bytes.StartsWith<byte>([0xEF, 0xBB, 0xBF]))
        {
            bytes = bytes[3..];
            hasBom = true;
            // The mark says the file is UTF-8, whatever invalid bytes follow.
            sawValidNonAscii = true;
        }
        while (!bytes.IsEmpty)
        {
            int stop = bytes.IndexOfAny((byte)'\n', (byte)'\r'), next;
            if (stop < 0)
            {
                stop = next = bytes.Length;
                endsWithNewline = false;
            }
            else if (bytes[stop] == '\n')
            {
                next = stop + 1;
                endings |= LineEndings.Lf;
            }
            else if (stop + 1 < bytes.Length && bytes[stop + 1] == '\n')
            {
                next = stop + 2;
                endings |= LineEndings.CrLf;
            }
            else
            {
                next = stop + 1;
                endings |= LineEndings.Cr;
            }
            var slice = bytes[..stop];
            bytes = bytes[next..];
            string line;
            if (isUtf8 || Utf8.IsValid(slice))
            {
                line = System.Text.Encoding.UTF8.GetString(slice);
                if (!sawValidNonAscii) sawValidNonAscii = slice.ContainsAnyInRange((byte)0x80, (byte)0xFF);
            }
            else
            {
                sawInvalid = true;
                line = DecodeLatin1(slice);
            }
            int columns = slice.Length + slice.Count((byte)'\t') * 3;
            // Changed lines draw badges for invisible characters, which need room.
            if (slice.ContainsAnyExceptInRange((byte)0x20, (byte)0x7E)) columns += Invisibles.ExtraColumns(line);
            maxColumns = Math.Max(maxColumns, columns);
            lines.Add(line);
        }
        if (format is not null)
        {
            if (format.Encoding == TextEncoding.Utf8 && sawInvalid)
                format = format with { Encoding = sawValidNonAscii ? TextEncoding.InvalidUtf8 : TextEncoding.WindowsLatin1 };
            format = format with { HasBom = hasBom, LineEndings = endings, EndsWithNewline = endsWithNewline };
        }
        return new TextDocument { Name = "", Lines = lines.ToArray(), MaxColumns = maxColumns, Format = format };
    }
}
