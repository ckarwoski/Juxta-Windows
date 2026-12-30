using System.Text;

namespace Juxta.Core;

/// <summary>
/// Finds characters on a line that render as nothing, or look like something they aren't, so changed
/// lines can show why they differ.
///
/// Characters that would otherwise draw nothing (controls, zero-width characters) are shown as a badge
/// naming them. The badge needs room, so the line is laid out from a display string in which each such
/// character is replaced by spaces as wide as its label; the badge is then drawn over those spaces.
/// </summary>
public static class Invisibles
{
    public enum MarkerKind
    {
        Tab,
        /// <summary>A plain space; only marked when trailing.</summary>
        Space,
        /// <summary>A no-break or other unusual space, which looks like a plain space.</summary>
        UnusualSpace,
        /// <summary>A character that draws nothing, shown as a badge with its label.</summary>
        Badge,
    }

    /// <param name="Range">UTF-16 range in the display string.</param>
    /// <param name="Trailing">Part of the whitespace at the end of the line.</param>
    public readonly record struct Marker(MarkerKind Kind, IntRange Range, bool Trailing, string? Label = null);

    /// <summary>Line offset and growth for a badge. Badged characters are all one UTF-16 unit.</summary>
    internal readonly record struct Shift(int Offset, int Growth);

    public sealed class Layout
    {
        /// <summary>The line with badge characters replaced by spaces as wide as their labels.</summary>
        public required string Display { get; init; }
        public required IReadOnlyList<Marker> Markers { get; init; }
        /// <summary>Start of the trailing whitespace in <see cref="Display"/>, if any.</summary>
        public int? TrailingStart { get; init; }
        internal List<Shift> Shifts { get; init; } = [];

        /// <summary>Maps a UTF-16 offset in the line to one in <see cref="Display"/>.</summary>
        public int DisplayOffset(int offset)
        {
            int result = offset;
            foreach (var shift in Shifts)
            {
                if (shift.Offset >= offset) break;
                result += shift.Growth;
            }
            return result;
        }

        /// <summary>
        /// Maps a UTF-16 offset in <see cref="Display"/> back to one in the line, the inverse of
        /// <see cref="DisplayOffset"/>. An offset inside a badge goes to the nearer edge of the character
        /// it stands for (the start, when halfway).
        /// </summary>
        public int SourceOffset(int displayOffset)
        {
            int growth = 0;
            foreach (var shift in Shifts)
            {
                int start = shift.Offset + growth;
                if (start >= displayOffset) break;
                int length = 1 + shift.Growth;
                if (displayOffset < start + length)
                    return (displayOffset - start) * 2 <= length ? shift.Offset : shift.Offset + 1;
                growth += shift.Growth;
            }
            return displayOffset - growth;
        }
    }

    private static readonly string[] C0Names =
    [
        "NUL", "SOH", "STX", "ETX", "EOT", "ENQ", "ACK", "BEL", "BS", "HT", "LF", "VT", "FF", "CR", "SO", "SI",
        "DLE", "DC1", "DC2", "DC3", "DC4", "NAK", "SYN", "ETB", "CAN", "EM", "SUB", "ESC", "FS", "GS", "RS", "US",
    ];

    /// <summary>
    /// Whether a character draws nothing (other than a tab), and so gets a badge. They are all in the
    /// Basic Multilingual Plane, so one UTF-16 unit is enough to tell.
    /// </summary>
    public static bool IsBadged(char c) => c switch
    {
        '\t' => false,
        < '\u0020' or >= '\u007F' and <= '\u009F' => true,
        '\u00AD' => true, // soft hyphen
        >= '\u200B' and <= '\u200F' => true, // zero-width space, joiners, direction marks
        '\u2028' or '\u2029' => true, // line and paragraph separators
        >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069' => true, // bidi embeddings and isolates
        >= '\u2060' and <= '\u2064' or '\uFEFF' => true, // word joiner, invisible operators, zero-width no-break space
        _ => false,
    };

    /// <summary>The badge label for a character that draws nothing, or null for other characters.</summary>
    public static string? BadgeLabel(char c) =>
        !IsBadged(c) ? null : c < 0x20 ? C0Names[c] : c == 0x7F ? "DEL" : $"U+{(int)c:X4}";

    public static bool IsUnusualSpace(char c) =>
        c is '\u00A0' or '\u1680' or >= '\u2000' and <= '\u200A' or '\u202F' or '\u205F' or '\u3000';

    /// <summary>Extra columns a line needs for its badges; zero for most lines.</summary>
    public static int ExtraColumns(string line)
    {
        int columns = 0;
        foreach (char c in line) columns += BadgeLabel(c)?.Length ?? 0;
        return columns;
    }

    /// <summary>
    /// The markers for a line, or null when it has nothing worth marking. Trailing whitespace is only
    /// marked when <paramref name="atLineEnd"/>, so a slice from the middle of a long line doesn't mark
    /// its last spaces.
    /// </summary>
    public static Layout? GetLayout(string line, bool atLineEnd = true)
    {
        var markers = new List<Marker>();
        var shifts = new List<Shift>();
        var display = new StringBuilder();
        int copiedUpTo = 0, growth = 0;
        for (int offset = 0; offset < line.Length; offset++)
        {
            char c = line[offset];
            int at = offset + growth;
            if (c == '\t') markers.Add(new(MarkerKind.Tab, new(at, at + 1), false));
            else if (IsUnusualSpace(c)) markers.Add(new(MarkerKind.UnusualSpace, new(at, at + 1), false));
            else if (BadgeLabel(c) is { } label)
            {
                display.Append(line, copiedUpTo, offset - copiedUpTo).Append(' ', label.Length);
                copiedUpTo = offset + 1;
                markers.Add(new(MarkerKind.Badge, new(at, at + label.Length), false, label));
                shifts.Add(new(offset, label.Length - 1));
                growth += label.Length - 1;
            }
        }

        // Badges end the trailing run, so it is the same in the line and the display.
        int? trailingStart = null;
        if (atLineEnd)
        {
            int start = TrailingStart(line);
            if (start < line.Length)
            {
                trailingStart = start + growth;
                for (int k = start; k < line.Length; k++)
                    if (line[k] == ' ') markers.Add(new(MarkerKind.Space, new(k + growth, k + growth + 1), true));
                for (int k = 0; k < markers.Count; k++)
                    if (markers[k].Range.Start >= trailingStart) markers[k] = markers[k] with { Trailing = true };
                markers.Sort((x, y) => x.Range.Start.CompareTo(y.Range.Start));
            }
        }
        if (markers.Count == 0) return null;
        return new Layout
        {
            Display = shifts.Count == 0 ? line : display.Append(line, copiedUpTo, line.Length - copiedUpTo).ToString(),
            Markers = markers,
            TrailingStart = trailingStart,
            Shifts = shifts,
        };
    }

    /// <summary>The whitespace at the end of <paramref name="line"/>, as <see cref="GetLayout"/> marks it.</summary>
    public static string TrailingWhitespace(string line) => line[TrailingStart(line)..];

    private static int TrailingStart(string line)
    {
        int start = line.Length;
        while (start > 0 && (line[start - 1] is ' ' or '\t' || IsUnusualSpace(line[start - 1]))) start--;
        return start;
    }
}
