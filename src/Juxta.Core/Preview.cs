using System.Text;

namespace Juxta.Core;

/// <summary>
/// What a file preview shows for a <c>.juxta</c> file: the HTML export's changes-only page, as
/// <c>juxta-diff --html</c> writes it for the file, cut off after the first 200 changes. Paths are never
/// shown, since a preview is often on screen while sharing it.
///
/// The page is kept to a few megabytes: besides the change limit, at most 5,000 changed rows and about 3 MB
/// of rows are shown. Those only cut off pages where most lines changed, such as two unrelated files, or
/// pages of very long lines.
///
/// A file that can't be read as a comparison gets a short page saying why, rather than an error.
/// </summary>
public static class Preview
{
    public const int Context = 3;
    public const int ChangeLimit = 200;
    public const int RowLimit = 5_000;
    public const int ByteLimit = 3_000_000;
    /// <summary>Shorter than the app's, since the previewer waits for the whole page.</summary>
    public const double TimeLimit = 2;

    /// <summary>The page for a <c>.juxta</c> file's bytes.</summary>
    public static string Page(ReadOnlyMemory<byte> data, double timeLimit = TimeLimit)
    {
        try
        {
            return Report(data, timeLimit).Render();
        }
        catch (Exception error) when (error is SavedComparisonException or BinaryFileException)
        {
            return ErrorPage(error.Message);
        }
    }

    /// <summary>The report the page is rendered from; throws for a file that isn't a comparison.</summary>
    internal static HtmlReport Report(ReadOnlyMemory<byte> data, double timeLimit = TimeLimit)
    {
        var saved = SavedComparison.Decode(data);
        var (left, right) = saved.ToDocuments();
        var report = new HtmlReport(left, right,
            Comparator.Compare(left.Lines, right.Lines, saved.Options, timeLimit), saved.Options);
        report.Describe(saved);
        report.Context = Context;
        report.ChangeLimit = ChangeLimit;
        report.RowLimit = RowLimit;
        report.ByteLimit = ByteLimit;
        return report;
    }

    /// <summary>A page with the reason the file can't be shown, styled like the report's header.</summary>
    private static string ErrorPage(string message)
    {
        var page = new StringBuilder("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\"/>\n");
        page.Append("<meta name=\"color-scheme\" content=\"light dark\"/>\n<meta name=\"generator\" content=\"Juxta\"/>\n");
        page.Append("<title>Can’t show this comparison</title>\n<style>\n").Append(HtmlReport.Css);
        page.Append("</style>\n</head>\n<body>\n<header>\n<h1>Can’t show this comparison</h1>\n<p class=\"notice\">");
        HtmlReport.AppendEscaped(message, page);
        return page.Append("</p>\n</header>\n</body>\n</html>\n").ToString();
    }
}
