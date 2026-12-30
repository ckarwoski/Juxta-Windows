using System.Globalization;

namespace Juxta.Core;

/// <summary>
/// The words that sum up a comparison, shared by the window and exported pages so both say the same thing.
/// </summary>
public static class ComparisonSummary
{
    /// <summary>
    /// The outcome, then hidden differences, ignored options and whether the result is approximate:
    /// "3 changes", "11 modified", "differs in encoding", "ignoring timers". Counts are formatted for
    /// <paramref name="culture"/>. <paramref name="currentHunk"/> says "Change 2 of 3" in place of the count;
    /// <paramref name="listsIgnored"/> leaves out the ignored options when they are shown elsewhere.
    /// </summary>
    public static List<string> Parts(DiffResult result, TextDocument left, TextDocument right, DiffOptions options,
        CultureInfo culture, int? currentHunk = null, bool listsIgnored = true)
    {
        string Number(int value) => value.ToString("N0", culture);
        var parts = new List<string>();
        // Lines are compared without encoding and line endings, so those differences are reported here; the
        // files must never look identical when they aren't.
        var hidden = left.HiddenDifferencesFrom(right);
        var bytesSame = left.IsByteIdenticalTo(right);
        if (result.IsIdentical)
        {
            if (hidden.Length > 0) parts.Add("Same text");
            else if (bytesSame == false && !options.IgnoresAny)
                parts.Add("Same text, but the files aren't byte-for-byte identical");
            // Only when the bytes match; for pasted text, or same text with ignore options on, "no
            // differences" is all that was checked.
            else if (bytesSame == true) parts.Add(result.Rows.Length == 0 ? "Both files are empty" : "Files are identical");
            else parts.Add("No differences");
        }
        else
        {
            int count = result.Hunks.Length;
            if (currentHunk is int current) parts.Add($"Change {Number(current + 1)} of {Number(count)}");
            else parts.Add(count == 1 ? "1 change" : $"{Number(count)} changes");
            if (result.ChangedLines > 0) parts.Add($"{Number(result.ChangedLines)} modified");
            if (result.DeletedLines > 0) parts.Add($"{Number(result.DeletedLines)} removed");
            if (result.InsertedLines > 0) parts.Add($"{Number(result.InsertedLines)} added");
        }
        if (hidden.Length > 0) parts.Add("differs in " + Listed([.. hidden.Select(TextFormat.Name)]));
        if (options.IgnoresAny && listsIgnored)
        {
            var ignoring = new List<string>();
            if (options.IgnoreWhitespace) ignoring.Add("whitespace");
            if (options.IgnoreCase) ignoring.Add("case");
            if (options.IgnoreTimers) ignoring.Add("timers");
            parts.Add("ignoring " + Listed(ignoring));
        }
        if (result.IsApproximate) parts.Add("approximate (comparison timed out)");
        return parts;
    }

    /// <summary>The options that are on, as the menu names them.</summary>
    public static List<string> OptionTitles(DiffOptions options)
    {
        var titles = new List<string>();
        if (options.IgnoreWhitespace) titles.Add("Ignore Whitespace");
        if (options.IgnoreCase) titles.Add("Ignore Case");
        if (options.IgnoreTimers) titles.Add("Ignore Timers");
        return titles;
    }

    /// <summary>"a", "a &amp; b", "a, b &amp; c".</summary>
    public static string Listed(List<string> items) =>
        items.Count < 2 ? string.Concat(items) : string.Join(", ", items[..^1]) + " & " + items[^1];
}
