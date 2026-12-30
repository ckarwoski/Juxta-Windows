using System.Globalization;
using System.Text;

namespace Juxta.Core;

/// <summary>
/// A comparison as one self-contained HTML page, to share with people who don't have Juxta: a header with
/// the names, note, date, options and counts, then both sides next to each other with the app's row colors
/// and changed characters highlighted.
///
/// The page has inline CSS and nothing else: no scripts and no external resources. It is also well-formed
/// XML, so it can be checked with a parser. Everything from the documents is escaped; banners and
/// descriptions contain <c>&lt;</c> and <c>&amp;</c>.
/// </summary>
public sealed class HtmlReport(TextDocument left, TextDocument right, DiffResult result, DiffOptions options)
{
    /// <summary>
    /// Where each side came from, shown after its name. Null (the default) shows names only, since the page
    /// is meant to be shared; see <see cref="DisplayPath"/>.
    /// </summary>
    public string? LeftPath { get; set; }
    public string? RightPath { get; set; }
    public string Note { get; set; } = "";
    /// <summary>Shown under the note, as warnings: "The right side was edited after it was saved".</summary>
    public List<string> Notices { get; set; } = [];
    public DateTimeOffset Date { get; set; } = DateTimeOffset.Now;
    /// <summary>What <see cref="Date"/> is, shown before it: "Saved" or "Exported".</summary>
    public string DateLabel { get; set; } = "Exported";
    /// <summary>
    /// The changes, each with this many unchanged lines around it; null shows every line.
    /// </summary>
    public int? Context { get; set; } = 3;
    /// <summary>Shows at most this many changes, then a line saying how many more there are.</summary>
    public int? ChangeLimit { get; set; }
    /// <summary>
    /// Shows at most this many rows of changes, not counting context. The change that runs past it is cut
    /// off, for pages of unrelated files that are one change all through.
    /// </summary>
    public int? RowLimit { get; set; }
    /// <summary>
    /// Stops adding rows once the rows shown take this many bytes of HTML, for pages of long lines. Checked
    /// before each row, so the last row can go past it.
    /// </summary>
    public int? ByteLimit { get; set; }
    public TimeZoneInfo TimeZone { get; set; } = TimeZoneInfo.Local;
    public CultureInfo Culture { get; set; } = CultureInfo.CurrentCulture;

    /// <summary>
    /// Describes the page as the saved comparison: its note, when it was saved and which sides were edited
    /// since. Paths are left as they are.
    /// </summary>
    public void Describe(SavedComparison saved)
    {
        Note = saved.Note;
        Date = saved.Saved;
        DateLabel = "Saved";
        Notices = saved.EditedNotice is { } notice ? [notice] : [];
    }

    /// <summary>A path as the page shows it, with the user's profile folder as <c>~</c>.</summary>
    public static string DisplayPath(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\', '/');
        return home.Length > 0 && path.StartsWith(home, StringComparison.OrdinalIgnoreCase)
            && (path.Length == home.Length || path[home.Length] is '\\' or '/') ? "~" + path[home.Length..] : path;
    }

    public string Render()
    {
        var (ranges, omitted, cut) = ShownRows();
        var page = new StringBuilder(8_000 + ranges.Sum(range => range.Length) * 160);
        page.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\"/>\n");
        page.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"/>\n");
        page.Append("<meta name=\"color-scheme\" content=\"light dark\"/>\n<meta name=\"generator\" content=\"Juxta\"/>\n<title>");
        AppendEscaped(Note.Length == 0 ? $"{left.Name} vs {right.Name}" : Note, page);
        page.Append("</title>\n<style>\n").Append(Css);
        int digits = Math.Max(Math.Max(left.Lines.Length, right.Lines.Length), 1).ToString(CultureInfo.InvariantCulture).Length;
        page.Append(CultureInfo.InvariantCulture, $"col.n {{ width: calc({digits}ch + 14px); }}\n</style>\n</head>\n<body>\n");
        AppendHeader(page);
        var (rowsLeft, changesLeft) = (cut, omitted);
        if (AppendBody(ranges, omitted > 0 || cut > 0, page) is int stop) (rowsLeft, changesLeft) = Remainder(stop);
        if (rowsLeft > 0 || changesLeft > 0)
        {
            var more = new List<string>();
            if (rowsLeft > 0) more.Add($"{Number(rowsLeft)} more {(rowsLeft == 1 ? "row" : "rows")} of this change");
            if (changesLeft > 0) more.Add($"{Number(changesLeft)} more {(changesLeft == 1 ? "change" : "changes")}");
            page.Append("<p class=\"more\">").Append(string.Join(" and ", more)).Append(" not shown</p>\n");
        }
        return page.Append("</body>\n</html>\n").ToString();
    }

    // Rows

    /// <summary>
    /// The runs of rows to show, in order, how many changes were left out, and how many rows of the last
    /// change shown were cut off by <see cref="RowLimit"/>.
    /// </summary>
    private (List<IntRange> Ranges, int Omitted, int Cut) ShownRows()
    {
        int count = result.Rows.Length, cut = 0;
        var hunks = result.Hunks.Take(Math.Max(0, ChangeLimit ?? int.MaxValue)).ToList();
        if (RowLimit is int limit)
        {
            int remaining = Math.Max(0, limit);
            for (int k = 0; k < hunks.Count; k++)
            {
                var hunk = hunks[k];
                if (hunk.Length <= remaining)
                {
                    remaining -= hunk.Length;
                    continue;
                }
                hunks.RemoveRange(k, hunks.Count - k);
                // A change with no room left is left out whole.
                if (remaining > 0)
                {
                    hunks.Add(new(hunk.Start, hunk.Start + remaining));
                    cut = hunk.Length - remaining;
                }
                break;
            }
        }
        int omitted = result.Hunks.Length - hunks.Count;
        bool truncated = omitted > 0 || cut > 0;
        var ranges = new List<IntRange>();
        if (Context is not int context)
        {
            int end = truncated ? hunks.Count > 0 ? hunks[^1].End : 0 : count;
            if (end > 0) ranges.Add(new(0, end));
            return (ranges, omitted, cut);
        }
        context = Math.Clamp(context, 0, count);
        for (int k = 0; k < hunks.Count; k++)
        {
            // A change that was cut off has no context after it.
            int after = cut > 0 && k == hunks.Count - 1 ? 0 : context;
            int start = Math.Max(0, hunks[k].Start - context), end = Math.Min(count, hunks[k].End + after);
            // A single hidden line is shown instead: its separator would be as tall.
            if (start == 1) start = 0;
            if (end == count - 1 && !truncated) end = count;
            // Changes closer than twice the context share it.
            if (ranges.Count > 0 && start <= ranges[^1].End + 1) ranges[^1] = new(ranges[^1].Start, end);
            else ranges.Add(new(start, end));
        }
        return (ranges, omitted, cut);
    }

    /// <summary>
    /// Adds the table of rows. Returns the first row left out when <see cref="ByteLimit"/> stopped it, or null
    /// when every row in <paramref name="ranges"/> was added.
    /// </summary>
    private int? AppendBody(List<IntRange> ranges, bool truncated, StringBuilder page)
    {
        var rows = result.Rows;
        if (rows.Length == 0) return null;
        // When changes were left out or cut off, the line saying so follows the last one shown instead of a
        // count of the lines after it.
        bool trailingSkip = !truncated || ranges.Count == 0;
        page.Append("<table class=\"diff\">\n<colgroup><col class=\"n\"/><col class=\"s\"/><col class=\"t\"/>");
        page.Append("<col class=\"n\"/><col class=\"s\"/><col class=\"t\"/></colgroup>\n<tbody>\n");
        int position = 0;
        int? stop = null;
        long bytes = 0;
        var row = new StringBuilder();
        void Flush()
        {
            if (ByteLimit is not null)
                foreach (var chunk in row.GetChunks()) bytes += Encoding.UTF8.GetByteCount(chunk.Span);
            page.Append(row);
            row.Clear();
        }
        foreach (var range in ranges)
        {
            if (range.Start > position) AppendSkip(range.Start - position, row);
            Flush();
            for (int index = range.Start; index < range.End; index++)
            {
                if (bytes >= ByteLimit)
                {
                    stop = index;
                    break;
                }
                AppendRow(rows[index], row);
                Flush();
            }
            if (stop is not null) break;
            position = range.End;
        }
        if (stop is int at)
        {
            // With no changes after it, the rest is counted as unchanged lines as usual.
            position = at;
            trailingSkip = Remainder(at) == (0, 0);
        }
        if (trailingSkip && position < rows.Length) AppendSkip(rows.Length - position, page);
        page.Append("</tbody>\n</table>\n");
        return stop;
    }

    /// <summary>
    /// What isn't shown when the page stops before <paramref name="row"/>: the rest of the change it stops in,
    /// if some of that change was shown, and the changes after it.
    /// </summary>
    private (int Rows, int Changes) Remainder(int row)
    {
        if (result.HunkContaining(row) is int index && result.Hunks[index].Start < row)
            return (result.Hunks[index].End - row, result.Hunks.Length - index - 1);
        return (0, result.Hunks.Length - result.FirstHunkAtOrAfter(row));
    }

    private void AppendSkip(int count, StringBuilder page) =>
        page.Append("<tr class=\"skip\"><td colspan=\"6\">⋯ ").Append(Number(count))
            .Append(count == 1 ? " unchanged line" : " unchanged lines").Append("</td></tr>\n");

    private void AppendRow(DiffRow row, StringBuilder page)
    {
        var a = row.Left >= 0 ? left.Lines[row.Left] : null;
        var b = row.Right >= 0 ? right.Lines[row.Right] : null;
        InlineChanges? inline = null;
        bool trailingDiffers = true;
        if (row.Kind == RowKind.Changed && a is not null && b is not null)
        {
            inline = Comparator.GetInlineChanges(a, b, options);
            trailingDiffers = Invisibles.TrailingWhitespace(a) != Invisibles.TrailingWhitespace(b);
        }
        var (kind, sign) = row.Kind switch
        {
            RowKind.Same => ("", ""),
            RowKind.Changed => (" c", "~"),
            RowKind.Deleted => (" d", "−"),
            _ => (" i", "+"),
        };
        // Invisibles are marked only on rows that differ, as in the app.
        bool marks = row.Kind != RowKind.Same;
        void Cell(string? line, int index, IntRange[]? highlights)
        {
            if (line is null)
            {
                page.Append("<td class=\"n\"></td><td class=\"s\"></td><td class=\"t f\"></td>");
                return;
            }
            page.Append("<td class=\"n").Append(kind).Append("\">").Append(index + 1);
            page.Append("</td><td class=\"s").Append(kind).Append("\">").Append(sign);
            page.Append("</td><td class=\"t").Append(kind).Append("\">");
            AppendLine(line, highlights ?? [], marks, marks && trailingDiffers, page);
            page.Append("</td>");
        }
        page.Append("<tr>");
        Cell(a, row.Left, inline?.Left);
        Cell(b, row.Right, inline?.Right);
        page.Append("</tr>\n");
    }

    // Header

    private void AppendHeader(StringBuilder page)
    {
        page.Append("<header>\n<h1>");
        AppendEscaped(left.Name, page);
        page.Append(" <span class=\"vs\">vs</span> ");
        AppendEscaped(right.Name, page);
        page.Append("</h1>\n");
        if (Note.Length > 0)
        {
            page.Append("<p class=\"note\">");
            AppendEscaped(Note, page);
            page.Append("</p>\n");
        }
        foreach (var notice in Notices)
        {
            page.Append("<p class=\"notice\">");
            AppendEscaped(notice, page);
            page.Append("</p>\n");
        }
        page.Append("<table class=\"sides\"><tbody>\n");
        AppendSide("Left", left, LeftPath, right, page);
        AppendSide("Right", right, RightPath, left, page);
        page.Append("</tbody></table>\n<p class=\"meta\">");
        var meta = DateLabel + " " + FormatDate(TimeZoneInfo.ConvertTime(Date, TimeZone), Culture);
        var titles = ComparisonSummary.OptionTitles(options);
        if (titles.Count > 0) meta += " · " + ComparisonSummary.Listed(titles);
        AppendEscaped(meta, page);
        page.Append("</p>\n<p class=\"summary").Append(result.IsIdentical ? " same" : "").Append("\">");
        AppendEscaped(string.Join(" · ",
            ComparisonSummary.Parts(result, left, right, options, Culture, listsIgnored: false)), page);
        page.Append("</p>\n</header>\n");
    }

    /// <summary>The culture's long date with a short month and no weekday, then its short time.</summary>
    private static string FormatDate(DateTimeOffset date, CultureInfo culture)
    {
        culture = (CultureInfo)culture.Clone();
        var gregorian = culture.OptionalCalendars.OfType<GregorianCalendar>().FirstOrDefault();
        if (gregorian is not null) culture.DateTimeFormat.Calendar = gregorian;
        var pattern = culture.DateTimeFormat.LongDatePattern
            .Replace("dddd", "").Replace("MMMM", "MMM").Trim(' ', ',', '،', '.');
        return date.ToString(pattern, culture) + (culture.TwoLetterISOLanguageName == "en" ? " at " : ", ")
            + date.ToString("t", culture);
    }

    private void AppendSide(string label, TextDocument document, string? path, TextDocument other, StringBuilder page)
    {
        page.Append("<tr><th>").Append(label).Append("</th><td class=\"name\">");
        AppendEscaped(document.Name, page);
        page.Append("</td><td class=\"where\">");
        int lines = document.Lines.Length;
        AppendEscaped((path ?? (document.Format is null ? "Pasted text" : "File"))
            + " · " + Number(lines) + (lines == 1 ? " line" : " lines"), page);
        page.Append("</td><td class=\"format\">");
        // The same labels as the pane headers, with the ones that differ stressed.
        if (document.Format is { } format)
        {
            var differing = document.HiddenDifferencesFrom(other);
            bool first = true;
            foreach (var aspect in TextFormat.Aspects)
            {
                if (format.Label(aspect) is not { } text) continue;
                if (!first) page.Append(" · ");
                first = false;
                bool differs = differing.Contains(aspect);
                if (differs) page.Append("<strong>");
                AppendEscaped(text, page);
                if (differs) page.Append("</strong>");
            }
        }
        page.Append("</td></tr>\n");
    }

    private string Number(int value) => value.ToString("N0", Culture);

    // Text

    /// <summary>What a character is written as when it can't be copied as it is, or null.</summary>
    private static string? Entity(char c) => c switch
    {
        '&' => "&amp;",
        '<' => "&lt;",
        '>' => "&gt;",
        '"' => "&quot;",
        _ => null,
    };

    /// <summary>Escapes text for an element or attribute.</summary>
    internal static void AppendEscaped(string text, StringBuilder page)
    {
        foreach (char c in text)
        {
            if (Entity(c) is { } entity) page.Append(entity);
            else page.Append(c < 0x20 && c != '\t' ? ' ' : c);
        }
    }

    /// <summary>
    /// Whether a line can be copied into the page as it is: printable ASCII, tabs, and nothing that needs
    /// escaping.
    /// </summary>
    private static bool IsPlain(string line)
    {
        foreach (char c in line)
            if (c is (< ' ' or >= '\u007F') and not '\t' || Entity(c) is not null) return false;
        return true;
    }

    /// <summary>
    /// Characters that can't be in the page as they are: controls, and code points that aren't characters.
    /// They always get a badge, even on unchanged rows.
    /// </summary>
    private static bool MustBadge(int scalar) =>
        scalar is < 0x20 and not '\t' or >= 0x7F and <= 0x9F or >= 0xFDD0 and <= 0xFDEF || (scalar & 0xFFFE) == 0xFFFE;

    /// <summary>
    /// One line's text: highlights as <c>&lt;span class="h"&gt;</c>, trailing whitespace as
    /// <c>&lt;span class="w"&gt;</c>, and characters that draw nothing as badges with the app's labels. Spans
    /// are closed and reopened where they cross, so they nest.
    /// </summary>
    internal static void AppendLine(string line, IntRange[] highlights, bool marksInvisibles, bool marksTrailing,
        StringBuilder page)
    {
        if (highlights.Length == 0 && !marksInvisibles && IsPlain(line))
        {
            page.Append(line);
            return;
        }
        int trailingStart = marksTrailing ? line.Length - Invisibles.TrailingWhitespace(line).Length : line.Length;
        int offset = 0, next = 0; // next: the first highlight not wholly before the offset
        bool inHighlight = false, inTrailing = false;
        void Close()
        {
            if (inHighlight) page.Append("</span>");
            if (inTrailing) page.Append("</span>");
        }
        foreach (var rune in line.EnumerateRunes())
        {
            while (next < highlights.Length && highlights[next].End <= offset) next++;
            bool highlight = next < highlights.Length && highlights[next].Start <= offset;
            bool trailing = offset >= trailingStart;
            if ((highlight, trailing) != (inHighlight, inTrailing))
            {
                Close();
                if (trailing) page.Append("<span class=\"w\">");
                if (highlight) page.Append("<span class=\"h\">");
                (inHighlight, inTrailing) = (highlight, trailing);
            }
            offset += rune.Utf16SequenceLength;
            char c = rune.IsBmp ? (char)rune.Value : '\0';
            if (rune.IsBmp && Entity(c) is { } entity) page.Append(entity);
            else if (rune.IsBmp && (marksInvisibles || MustBadge(c)) && Invisibles.BadgeLabel(c) is { } label)
                page.Append("<span class=\"b\">").Append(label).Append("</span>");
            else if (MustBadge(rune.Value))
                page.Append(CultureInfo.InvariantCulture, $"<span class=\"b\">U+{rune.Value:X4}</span>");
            else if (rune.IsBmp && marksInvisibles && Invisibles.IsUnusualSpace(c))
                page.Append(CultureInfo.InvariantCulture, $"<span class=\"u\" title=\"U+{rune.Value:X4}\">").Append(c).Append("</span>");
            else page.Append(rune.ToString());
        }
        Close();
    }

    // Style

    /// <summary>
    /// Colors from the app's theme, for light, dark and high contrast. Printing uses the light colors and
    /// keeps the row backgrounds.
    /// </summary>
    internal static readonly string Css = LoadCss();

    private static string LoadCss()
    {
        using var reader = new StreamReader(typeof(HtmlReport).Assembly.GetManifestResourceStream("report.css")!);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }
}
