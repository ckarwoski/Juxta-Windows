using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Juxta.Core;

public sealed class SavedComparisonException : Exception
{
    private SavedComparisonException(string message) : base(message) { }

    /// <summary>A file side's bytes no longer match what was compared.</summary>
    internal static SavedComparisonException FileChanged(string name) => new($"“{name}” changed since it was loaded.");
    /// <summary>A file side couldn't be read again to save it.</summary>
    internal static SavedComparisonException FileMissing(string name) =>
        new($"“{name}” can’t be found where it was loaded from.");
    internal static SavedComparisonException NewerVersion(int version) =>
        new($"This comparison was saved by a newer version of Juxta (format {version}).");
    internal static SavedComparisonException Malformed(string reason) =>
        new($"This isn’t a valid Juxta comparison: {reason}.");
}

/// <summary>One side of a <see cref="SavedComparison"/>.</summary>
public sealed record SavedSide
{
    public string Name { get; init; }
    /// <summary>
    /// Where the file was loaded from, or null for pasted text. Only for reference, never read again; "-"
    /// is standard input.
    /// </summary>
    public string? Source { get; }
    /// <summary>The file's bytes exactly as compared; UTF-8 for pasted text.</summary>
    public byte[] Bytes { get; }
    /// <summary>The SHA-256 written in the file, as lowercase hex.</summary>
    public string Sha256 { get; }
    /// <summary>False when the bytes were edited after saving, so they no longer match <see cref="Sha256"/>.</summary>
    public bool MatchesDigest { get; }

    public bool IsPasted => Source is null;

    /// <summary>
    /// The path a file side was loaded from; null for pasted text and for standard input, whose source "-"
    /// isn't a path.
    /// </summary>
    public string? Path => Source is null or "" or "-" ? null : Source;

    public SavedSide(string name, string? source, byte[] bytes) : this(name, source, bytes, Hash(bytes)) { }

    internal SavedSide(string name, string? source, byte[] bytes, string sha256)
    {
        Name = name;
        Source = source;
        Bytes = bytes;
        Sha256 = sha256;
        MatchesDigest = Hash(bytes) == sha256;
    }

    /// <summary>
    /// A side to save. Pasted text is saved as UTF-8. A file side needs its bytes read again from disk
    /// (<paramref name="fileData"/>, null if that failed), and they must still match the digest from when it
    /// was loaded, so nothing is saved that wasn't compared.
    ///
    /// A side reopened from a saved comparison has no file to read. <paramref name="previous"/> is the sides
    /// of the comparison it was opened from, and order matters: the side this one was opened as goes first,
    /// then the other, since both sides can hold the same bytes. The first one holding this document's text
    /// is kept: a file side with the same bytes for a document with no path, or a pasted side with the same
    /// lines for pasted text. Its saved SHA-256 is kept too, so a side edited after it was saved still shows
    /// as edited when saved again.
    /// </summary>
    /// <exception cref="SavedComparisonException"/>
    public static SavedSide From(TextDocument document, byte[]? fileData, params ReadOnlySpan<SavedSide?> previous)
    {
        if (document.Digest is null)
        {
            // Pasted text has no digest; its lines tell whether a previous side is the same text.
            foreach (var side in previous)
                if (side is { IsPasted: true } && side.ToDocument().Lines.AsSpan().SequenceEqual(document.Lines))
                    return new(document.Name, null, side.Bytes, side.Sha256);
            return new(document.Name, null, Encoding.UTF8.GetBytes(document.SavedText));
        }
        // A document with a path was loaded from disk since, so it's read again instead.
        if (document.Path is null)
        {
            foreach (var side in previous)
                if (side is { IsPasted: false } && Hash(side.Bytes) == document.Digest)
                    return new(document.Name, side.Source, side.Bytes, side.Sha256);
        }
        if (fileData is null) throw SavedComparisonException.FileMissing(document.Name);
        if (Hash(fileData) != document.Digest) throw SavedComparisonException.FileChanged(document.Name);
        // No path for standard input; its name ("-") stands in for it.
        return new(document.Name, document.Path ?? document.Name, fileData);
    }

    /// <summary>
    /// The side as compared: a file side gets its format and digest back, and pasted text stays pasted.
    /// </summary>
    /// <exception cref="BinaryFileException"/>
    public TextDocument ToDocument() => IsPasted
        ? TextDocument.FromText(Encoding.UTF8.GetString(Bytes), Name)
        : TextDocument.FromFile(Bytes, Name);

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}

/// <summary>
/// A comparison saved to a <c>.juxta</c> file: both sides' original bytes, with the names, note and options
/// they were compared with. See docs/saved-comparisons.md for the format, which every port shares.
/// </summary>
public sealed partial record SavedComparison
{
    private const int Version = 1;

    public string Note { get; init; } = "";
    public DateTimeOffset Saved { get; init; } = DateTimeOffset.Now;
    public required DiffOptions Options { get; init; }
    public required SavedSide Left { get; init; }
    public required SavedSide Right { get; init; }

    /// <summary>
    /// A comparison to save from the two documents compared. The file data is each file side's bytes as read
    /// for saving (null for pasted text, or a side with no file). The previous sides are the saved side each
    /// document was opened as, if any; each document looks in its own first, then the other's (see
    /// <see cref="SavedSide.From"/>). An empty name keeps the document's own.
    /// </summary>
    /// <exception cref="SavedComparisonException"/>
    public static SavedComparison From(TextDocument left, TextDocument right, DiffOptions options,
        byte[]? leftData = null, byte[]? rightData = null, SavedSide? previousLeft = null,
        SavedSide? previousRight = null, string leftName = "", string rightName = "")
    {
        static SavedSide Named(SavedSide side, string name) => name.Length == 0 ? side : side with { Name = name };
        return new()
        {
            Options = options,
            Left = Named(SavedSide.From(left, leftData, previousLeft, previousRight), leftName),
            Right = Named(SavedSide.From(right, rightData, previousRight, previousLeft), rightName),
        };
    }

    /// <exception cref="BinaryFileException"/>
    public (TextDocument Left, TextDocument Right) ToDocuments() => (Left.ToDocument(), Right.ToDocument());

    /// <summary>
    /// The options to compare with: the saved ones, unless any are given (on the command line), which then
    /// replace the saved ones entirely.
    /// </summary>
    public DiffOptions OptionsGiven(DiffOptions given) => given.IgnoresAny ? given : Options;

    /// <summary>The warning for sides whose bytes were edited after they were saved, or null.</summary>
    public string? EditedNotice => (!Left.MatchesDigest, !Right.MatchesDigest) switch
    {
        (false, false) => null,
        (true, true) => "Both sides were edited after they were saved",
        (true, false) => "The left side was edited after it was saved",
        _ => "The right side was edited after it was saved",
    };

    // Writing

    public byte[] Encode()
    {
        var header = new StringBuilder($"juxta-comparison {Version}\n");
        void Line(string key, string value)
        {
            // Values are one line, so a header can't be broken by what's in them.
            var flat = value.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
            header.Append(key).Append(flat.Length == 0 ? ":" : ": ").Append(flat).Append('\n');
        }
        Line("saved", FormatDate(Saved));
        Line("note", Note);
        var options = new List<string>();
        if (Options.IgnoreWhitespace) options.Add("ignore-whitespace");
        if (Options.IgnoreCase) options.Add("ignore-case");
        if (Options.IgnoreTimers) options.Add("ignore-timers");
        Line("options", string.Join(' ', options));
        foreach (var (label, side) in new[] { ("left", Left), ("right", Right) })
        {
            header.Append('\n').Append(label).Append('\n');
            Line("name", side.Name);
            Line("source", side.Source ?? "pasted");
            Line("bytes", side.Bytes.Length.ToString(CultureInfo.InvariantCulture));
            Line("sha256", side.Sha256);
        }
        // The header ends with a blank line before "--- left"; each body is followed by "\n".
        using var data = new MemoryStream();
        data.Write(Encoding.UTF8.GetBytes(header.ToString()));
        data.Write("\n--- left\n"u8);
        data.Write(Left.Bytes);
        data.Write("\n--- right\n"u8);
        data.Write(Right.Bytes);
        data.WriteByte((byte)'\n');
        return data.ToArray();
    }

    /// <summary>ISO 8601 with the local UTC offset, e.g. 2026-10-21T14:03:12-04:00.</summary>
    public static string FormatDate(DateTimeOffset date)
    {
        date = date.ToLocalTime();
        return date.ToString(date.Offset == TimeSpan.Zero ? "yyyy-MM-dd'T'HH:mm:ss'Z'" : "yyyy-MM-dd'T'HH:mm:sszzz",
            CultureInfo.InvariantCulture);
    }

    // Reading

    [GeneratedRegex(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(Z|[+-]\d\d:\d\d)\z", RegexOptions.CultureInvariant)]
    private static partial Regex DatePattern { get; }

    /// <exception cref="SavedComparisonException"/>
    public static SavedComparison Decode(ReadOnlyMemory<byte> memory)
    {
        var data = memory;
        // The next line without its "\n", or null at the end of the data.
        string? NextLine()
        {
            if (data.IsEmpty) return null;
            int end = data.Span.IndexOf((byte)'\n');
            var line = Encoding.UTF8.GetString(end < 0 ? data.Span : data.Span[..end]);
            data = end < 0 ? default : data[(end + 1)..];
            return line;
        }
        static bool Integer(string text, out int value) =>
            int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

        const string magic = "juxta-comparison ";
        if (NextLine() is not { } first || !first.StartsWith(magic, StringComparison.Ordinal)
            || !Integer(first[magic.Length..], out int version) || version < 1)
            throw SavedComparisonException.Malformed("the first line isn’t “juxta-comparison 1”");
        if (version > Version) throw SavedComparisonException.NewerVersion(version);

        // Header fields by section: "" before "left", then "left" and "right". A key is read only in its own
        // section; one anywhere else is ignored like an unknown key.
        var fields = new Dictionary<(string Section, string Key), string>();
        string section = "";
        while (true)
        {
            var line = NextLine() ?? throw SavedComparisonException.Malformed("there is no “--- left” line");
            if (line == "--- left") break;
            int colon = line.IndexOf(':');
            if (line is "left" or "right") section = line;
            else if (colon >= 0)
            {
                var value = line.AsSpan(colon + 1);
                if (value.StartsWith(' ')) value = value[1..];
                // Unknown keys are kept here and never asked for.
                fields[(section, line[..colon])] = value.ToString();
            }
        }

        string Field(string key, string section = "") => fields.TryGetValue((section, key), out var value) ? value
            : throw SavedComparisonException.Malformed(
                $"the “{key}” line{(section.Length == 0 ? "" : $" for the {section} side")} is missing");

        var date = Field("saved");
        if (!DatePattern.IsMatch(date)
            || !DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.None, out var saved))
            throw SavedComparisonException.Malformed("the “saved” date isn’t readable");
        var words = fields.GetValueOrDefault(("", "options"), "").Split(' ');

        SavedSide ReadSide(string label)
        {
            if (!long.TryParse(Field("bytes", label), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture,
                    out long count) || count < 0)
                throw SavedComparisonException.Malformed($"the {label} side’s byte count isn’t a number");
            // Bodies are found by their byte counts, never by searching, since a body can contain anything,
            // including "--- right".
            if (count > data.Length)
                throw SavedComparisonException.Malformed($"the {label} side’s {count} bytes run past the end of the file");
            var body = data[..(int)count].ToArray();
            data = data[(int)count..];
            var source = Field("source", label);
            return new(Field("name", label), source == "pasted" ? null : source, body,
                Field("sha256", label).ToLowerInvariant());
        }
        void Expect(ReadOnlySpan<byte> marker, string label, string missing)
        {
            if (!data.Span.StartsWith(marker))
                throw SavedComparisonException.Malformed($"the {label} side isn’t followed by {missing}");
            data = data[marker.Length..];
        }
        var left = ReadSide("left");
        Expect("\n--- right\n"u8, "left", "a “--- right” line");
        var right = ReadSide("right");
        Expect("\n"u8, "right", "a newline");

        return new()
        {
            Note = fields.GetValueOrDefault(("", "note"), ""),
            Saved = saved,
            Options = new()
            {
                IgnoreWhitespace = words.Contains("ignore-whitespace"),
                IgnoreCase = words.Contains("ignore-case"),
                IgnoreTimers = words.Contains("ignore-timers"),
            },
            Left = left,
            Right = right,
        };
    }
}
