using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Juxta.Core;

namespace Juxta.Core.Tests;

public class HtmlReportTests
{
    private static readonly DateTimeOffset Date = DateTimeOffset.FromUnixTimeSeconds(1_792_605_792);
    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static HtmlReport Report(TextDocument left, TextDocument right, DiffOptions? options = null, int? context = 3)
    {
        options ??= new();
        return new(left, right, Comparator.Compare(left.Lines, right.Lines, options), options)
        {
            Date = Date, TimeZone = TimeZoneInfo.Utc, Culture = CultureInfo.GetCultureInfo("en-US"), Context = context,
        };
    }

    private static TextDocument Pasted(IEnumerable<string> lines, string name) =>
        TextDocument.FromText(string.Concat(lines.Select(line => line + "\n")), name);

    /// <summary>Lines "line 1" to "line N", with the numbered lines replaced.</summary>
    private static string[] Numbered(int count, Func<int, string?>? change = null) =>
        [.. Enumerable.Range(1, count).Select(k => change?.Invoke(k) ?? $"line {k}")];

    private static string Body(string html) => html.Split("<body>\n")[1].Split("</body>")[0];
    private static int Count(string text, string html) => html.Split(text).Length - 1;

    // Goldens: Fixtures/html/<name>.html holds the expected body, written by the Swift version's tests.

    private static string Fixture44(int? context, bool paths)
    {
        var (left, right) = Fixtures.Load("44");
        var page = Report(left, right, context: context);
        page.Note = "CHG0012345";
        if (paths)
        {
            // Under the home folder, so the golden is the same on every machine.
            page.LeftPath = HtmlReport.DisplayPath(Home + "/captures/left.c");
            page.RightPath = HtmlReport.DisplayPath(Home + "/captures/right.c");
        }
        return page.Render();
    }

    [Theory]
    [InlineData("44-context-2", 2, true)]
    [InlineData("44-all", null, false)]
    public void Golden(string name, int? context, bool paths)
    {
        // Date formatting puts a narrow no-break space before "PM" on some systems.
        static string Normalized(string text) => text.Replace('\u202F', ' ');
        Assert.Equal(Normalized(File.ReadAllText(Path.Combine(Fixtures.Root, "html", name + ".html"))),
            Normalized(Body(Fixture44(context, paths))));
    }

    [Fact]
    public void PathsOnlyWhenGiven()
    {
        var left = Fixtures.Load("44").Left;
        var html = Report(left, left).Render();
        Assert.DoesNotContain(Fixtures.Root, html);
        Assert.Contains("<td class=\"where\">File · 17 lines</td>", html);
        Assert.Equal(@"~\a b\c.cfg", HtmlReport.DisplayPath(Home + @"\a b\c.cfg"));
        Assert.Equal(@"~\c.cfg", HtmlReport.DisplayPath(Home.ToUpperInvariant() + @"\c.cfg"));
        Assert.Equal(Home + "2\\c.cfg", HtmlReport.DisplayPath(Home + "2\\c.cfg"));
        Assert.Equal(@"D:\etc\hosts", HtmlReport.DisplayPath(@"D:\etc\hosts"));
    }

    [Fact]
    public void CountsAndDatesFollowTheCulture()
    {
        var lines = Numbered(1_200);
        var page = Report(Pasted(lines, "a"), Pasted(lines.Select(line => line + " x"), "b"));
        page.Culture = CultureInfo.GetCultureInfo("de-DE");
        var html = page.Render();
        Assert.Contains("1 change · 1.200 modified", html);
        Assert.Contains("Pasted text · 1.200 lines", html);
        Assert.Contains("Exported 21. Okt", html);
        Assert.Contains("⋯ 1,200 unchanged lines", Report(Pasted(lines, "a"), Pasted(lines, "b")).Render());
        // Every culture's date pattern can be used, whatever its calendar.
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
        {
            var small = Report(Pasted(["a"], "a"), Pasted(["b"], "b"));
            small.Culture = culture;
            Check.WellFormed(small.Render());
        }
    }

    [Fact]
    public void EverythingIsEscaped()
    {
        const string banner = "banner motd ^C <b>\"Authorized\" & monitored</b> ^C";
        var page = Report(Pasted(["hostname r1", banner, "end"], "pre <\"r1\"> & co"),
            Pasted(["hostname r1", banner.Replace("monitored", "logged"), "end"], "post"));
        page.Note = "CHG <1> & \"2\"";
        page.LeftPath = "/tmp/a&b/<c>.txt";
        var html = page.Render();
        Check.WellFormed(html);
        Assert.Contains("<title>CHG &lt;1&gt; &amp; &quot;2&quot;</title>", html);
        Assert.Contains("pre &lt;&quot;r1&quot;&gt; &amp; co", html);
        Assert.Contains("/tmp/a&amp;b/&lt;c&gt;.txt", html);
        Assert.Contains("banner motd ^C &lt;b&gt;&quot;Authorized&quot; &amp; ", html);
        Assert.DoesNotContain("<b>", Body(html));
    }

    [Fact]
    public void CloseChangesShareContext()
    {
        var left = Pasted(Numbered(30), "a");
        string Render(int other) => Report(left, Pasted(Numbered(30, k => k == 5 ? "five" : k == other ? "other" : null), "b")).Render();
        // Changes at lines 5 and 10: four lines apart, under 2 × 3.
        Assert.Equal(1, Count("class=\"skip\"", Render(10)));
        Assert.Contains("⋯ 17 unchanged lines", Render(10));
        // Changes at lines 5 and 20: their context doesn't meet, so a separator goes between.
        var apart = Render(20);
        Assert.Equal(["⋯ 8 unchanged lines", "⋯ 7 unchanged lines"],
            apart.Split('\n').Where(line => line.Contains("class=\"skip\"")).Select(line => Regex.Replace(line, "<[^>]+>", "")));
        // Line 1 alone before the first change is shown, not replaced by a separator.
        Assert.Contains("<td class=\"n\">1</td>", apart);
    }

    [Fact]
    public void FillerRows()
    {
        var lines = Numbered(10).ToList();
        lines.InsertRange(4, ["new 1", "new 2"]);
        lines.RemoveAt(8);
        var left = Pasted(Numbered(10), "a");
        var html = Report(left, Pasted(lines, "b"), context: null).Render();
        var result = Comparator.Compare(left.Lines, [.. lines]);
        Assert.Equal(result.InsertedLines + result.DeletedLines, Count("<td class=\"t f\"></td>", html));
        Assert.Equal(result.InsertedLines, Count("<td class=\"s i\">+</td>", html));
        Assert.Equal(result.DeletedLines, Count("<td class=\"s d\">−</td>", html));
    }

    [Fact]
    public void Identical()
    {
        var (left, right) = Fixtures.Load("14");
        var html = Report(left, right).Render();
        Assert.Contains("<p class=\"summary same\">Files are identical</p>", html);
        Assert.Equal(1, Count("<tr", Body(html).Split("<table class=\"diff\">")[1]));
        Assert.Contains($"⋯ {left.Lines.Length} unchanged lines", html);
        Assert.Equal(left.Lines.Length, Count("<tr><td class=\"n\">", Report(left, right, context: null).Render()));
        // Same text in another encoding says so.
        (left, right) = Fixtures.Load("06");
        html = Report(left, right).Render();
        Assert.Contains("<p class=\"summary same\">Same text · differs in encoding</p>", html);
        Assert.Contains("<strong>UTF-16 LE</strong>", html);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(null)]
    public void ChangeLimit(int? context)
    {
        var page = Report(Pasted(Numbered(100), "a"), Pasted(Numbered(100, k => k % 20 == 10 ? $"line {k} changed" : null), "b"), context: context);
        page.ChangeLimit = 2;
        var html = page.Render();
        Check.WellFormed(html);
        Assert.Contains("<p class=\"more\">3 more changes not shown</p>", html);
        Assert.Contains("<td class=\"n c\">30</td>", html);
        Assert.DoesNotContain("<td class=\"n c\">50</td>", html);
        // Nothing after the last change shown is counted as unchanged.
        Assert.DoesNotContain("⋯ 67 unchanged lines", html);
        Assert.Contains("5 changes · 5 modified", html);
        page.ChangeLimit = 5;
        Assert.DoesNotContain("class=\"more\"", page.Render());
    }

    [Theory]
    [InlineData(3)]
    [InlineData(null)]
    public void RowLimit(int? context)
    {
        // Changes of 1, 2 and 30 rows at lines 10, 30-31 and 50-79.
        var page = Report(Pasted(Numbered(100), "a"),
            Pasted(Numbered(100, k => k is 10 or 30 or 31 or >= 50 and <= 79 ? $"line {k} x" : null), "b"), context: context);
        page.RowLimit = 13;
        var html = page.Render();
        Check.WellFormed(html);
        Assert.Contains("<p class=\"more\">20 more rows of this change not shown</p>", html);
        Assert.Contains("<td class=\"n c\">59</td>", html);
        Assert.DoesNotContain("<td class=\"n c\">60</td>", html);
        // No context after a change that was cut off.
        Assert.DoesNotContain("<td class=\"n\">60</td>", html);
        Assert.DoesNotContain("unchanged lines</td></tr>\n</tbody>", html);

        page.ChangeLimit = 2;
        page.RowLimit = 2;
        html = page.Render();
        Assert.Contains("<p class=\"more\">1 more row of this change and 1 more change not shown</p>", html);
        Assert.Contains("<td class=\"n c\">30</td>", html);
        Assert.DoesNotContain("<td class=\"n c\">31</td>", html);

        // A change with no room left is left out whole.
        page.RowLimit = 1;
        html = page.Render();
        Assert.Contains("<p class=\"more\">2 more changes not shown</p>", html);
        Assert.DoesNotContain("<td class=\"n c\">30</td>", html);
        Assert.Contains("3 changes · 33 modified", html);

        page.ChangeLimit = null;
        page.RowLimit = 33;
        Assert.DoesNotContain("class=\"more\"", page.Render());
    }

    [Fact]
    public void ByteLimit()
    {
        var filler = new string('x', 2_000);
        var left = Pasted(Numbered(100).Select(line => $"{line} {filler}"), "a");
        // Every line changed: one change of 100 rows.
        var page = Report(left, Pasted(Numbered(100).Select(line => $"{line} changed {filler}"), "b"));
        page.ByteLimit = 40_000;
        var html = page.Render();
        Check.WellFormed(html);
        int shown = Count("<td class=\"n c\">", html) / 2;
        Assert.InRange(shown, 1, 19);
        Assert.Contains($"<p class=\"more\">{100 - shown} more rows of this change not shown</p>", html);
        Assert.DoesNotContain("unchanged line", html);

        // Stopping before a change has started counts it as a change not shown; stopping in the context after the
        // last change counts the rest as unchanged lines.
        page = Report(left, Pasted(Numbered(100, k => k == 10 ? $"line 10 changed {filler}" : null).Select(line => $"{line} {filler}"), "b"));
        int full = Encoding.UTF8.GetByteCount(page.Render());
        bool sawBefore = false, sawAfter = false;
        for (int limit = 1; limit < full; limit += 1_000)
        {
            page.ByteLimit = limit;
            html = page.Render();
            Check.WellFormed(html);
            Assert.DoesNotContain("rows of this change", html);
            if (html.Contains("<td class=\"n c\">10</td>"))
            {
                sawAfter = true;
                Assert.DoesNotContain("class=\"more\"", html);
                Assert.Contains("unchanged lines</td></tr>\n</tbody>", html);
            }
            else
            {
                sawBefore = true;
                Assert.Contains("<p class=\"more\">1 more change not shown</p>", html);
            }
        }
        Assert.True(sawBefore && sawAfter);
    }

    [Theory]
    [InlineData("description Café Zürich – uplink", "description Cafe Zürich – uplink")]
    [InlineData("name 😀 and Zoë here", "name 😀 and Zoe here")]
    [InlineData("a <b> & c", "a <b> & d")]
    public void InlineHighlightsAtTheirOffsets(string a, string b)
    {
        var html = Report(Pasted([a], "a"), Pasted([b], "b")).Render();
        Check.WellFormed(html);
        var lit = Check.Lit(a, b)!.Value;
        foreach (var text in lit.Left.Concat(lit.Right))
        {
            var expected = new StringBuilder();
            HtmlReport.AppendEscaped(text, expected);
            Assert.Contains($"<span class=\"h\">{expected}</span>", html);
        }
    }

    [Fact]
    public void InvisiblesAndTrailingWhitespace()
    {
        static string Line(string line, IntRange[] highlights, bool marks = true)
        {
            var page = new StringBuilder();
            HtmlReport.AppendLine(line, highlights, marks, marks, page);
            return page.ToString();
        }
        Assert.Equal("a<span class=\"h\"><span class=\"b\">U+200B</span></span>b<span class=\"u\" title=\"U+00A0\">\u00A0</span>c<span class=\"w\">  </span>",
            Line("a\u200Bb\u00A0c  ", [new(1, 2)]));
        // On unchanged rows only characters that can't be in the page get badges.
        Assert.Equal("x<span class=\"b\">SOH</span>y\u200Bz\t<span class=\"b\">U+FFFF</span><span class=\"b\">U+1FFFE</span>",
            Line("x\u0001y\u200Bz\t\uFFFF\U0001FFFE", [], marks: false));
        // A highlight crossing into trailing whitespace is closed and reopened, so they nest.
        Assert.Equal("a<span class=\"h\">b</span><span class=\"w\"><span class=\"h\"> </span></span><span class=\"w\"> </span>",
            Line("ab  ", [new(1, 3)]));
        // A highlight that ends with the line leaves no empty span behind.
        Assert.Equal("ab<span class=\"w\"> </span><span class=\"w\"><span class=\"h\"> </span></span>", Line("ab  ", [new(3, 4)]));
    }

    [Fact]
    public void EveryFixtureIsWellFormed()
    {
        foreach (var pair in Fixtures.Numbers.Where(number => number != "11"))
        {
            var (left, right) = Fixtures.Load(pair);
            Check.WellFormed(Report(left, right, new() { IgnoreTimers = true }).Render());
            Check.WellFormed(Report(left, right, new() { IgnoreTimers = true }, context: null).Render());
        }
    }

    [Fact]
    public void Header()
    {
        var page = Report(Pasted(["a"], "pre"), Pasted(["b"], "post"), new() { IgnoreTimers = true });
        page.DateLabel = "Saved";
        page.Notices = ["The right side was edited after it was saved"];
        var html = page.Render();
        Assert.Contains("<p class=\"meta\">Saved Oct 21, 2026 at 6:03 PM · Ignore Timers</p>", html.Replace('\u202F', ' '));
        Assert.Contains("<p class=\"notice\">The right side was edited after it was saved</p>", html);
        Assert.Contains("Pasted text · 1 line<", html);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("http", html);
        Assert.DoesNotContain("\r", html);
    }
}

public class PreviewTests
{
    private static SavedComparison Saved(IEnumerable<string> left, IEnumerable<string> right, DiffOptions? options = null)
    {
        static SavedSide Side(IEnumerable<string> lines, string name) =>
            SavedSide.From(TextDocument.FromText(string.Concat(lines.Select(line => line + "\n")), name), null);
        return new() { Note = "CHG0012345", Options = options ?? new(), Left = Side(left, "pre"), Right = Side(right, "post") };
    }

    private static string[] Numbered(int count, Func<int, bool>? changed = null, string suffix = "") =>
        [.. Enumerable.Range(1, count).Select(k => $"line {k}" + (changed?.Invoke(k) == true ? " changed" : "") + suffix)];

    private static string Page(ReadOnlyMemory<byte> data)
    {
        var html = Preview.Page(data);
        Check.WellFormed(html);
        return html;
    }

    [Fact]
    public void ShowsASavedComparison()
    {
        var file = Saved(Numbered(40), Numbered(40, k => k == 20), new() { IgnoreCase = true });
        var html = Page(file.Encode());
        Assert.Contains("<title>CHG0012345</title>", html);
        Assert.Contains("<p class=\"note\">CHG0012345</p>", html);
        Assert.DoesNotContain("class=\"notice\"", html);
        Assert.Contains("<p class=\"meta\">Saved ", html);
        Assert.Contains(" · Ignore Case</p>", html);
        // Changes only, with 3 lines of context.
        Assert.Contains("⋯ 16 unchanged lines", html);
        Assert.Contains("<td class=\"n\">17</td>", html);
        Assert.DoesNotContain("<td class=\"n\">16</td>", html);
        // The same page the export makes for the file.
        var (left, right) = file.ToDocuments();
        var report = new HtmlReport(left, right, Comparator.Compare(left.Lines, right.Lines, file.Options), file.Options);
        report.Describe(SavedComparison.Decode(file.Encode()));
        Assert.Equal(report.Render(), html);
    }

    [Fact]
    public void Limits()
    {
        int count = (Preview.ChangeLimit + 50) * 10 + 5;
        var html = Page(Saved(Numbered(count), Numbered(count, k => k % 10 == 0)).Encode());
        Assert.Contains("<p class=\"more\">50 more changes not shown</p>", html);
        Assert.Contains("<td class=\"n c\">2000</td>", html);
        Assert.DoesNotContain("<td class=\"n c\">2010</td>", html);

        count = Preview.RowLimit + 100;
        html = Page(Saved(Numbered(count), Numbered(count, _ => true)).Encode());
        Assert.Contains("<p class=\"more\">100 more rows of this change not shown</p>", html);
        Assert.Contains("<td class=\"n c\">5000</td>", html);
        Assert.DoesNotContain("<td class=\"n c\">5001</td>", html);

        var filler = " " + new string('x', 2_000);
        html = Page(Saved(Numbered(2_000, null, filler), Numbered(2_000, _ => true, filler)).Encode());
        Assert.InRange(Encoding.UTF8.GetByteCount(html), 0, Preview.ByteLimit + 100_000);
        int shown = (html.Split("<td class=\"n c\">").Length - 1) / 2;
        Assert.Contains($"<p class=\"more\">{2_000 - shown:N0} more rows of this change not shown</p>", html);
    }

    [Fact]
    public void NoPathsEvenWithFileSources()
    {
        var (left, right) = Fixtures.Load("44");
        var file = SavedComparison.From(left, right, new(), File.ReadAllBytes(left.Path!), File.ReadAllBytes(right.Path!));
        var html = Page(file.Encode());
        Assert.DoesNotContain("44-c-function-inserted", html);
        Assert.Contains("<td class=\"where\">File · 17 lines</td>", html);
    }

    [Fact]
    public void BadFileGetsAnErrorPage()
    {
        var saved = Saved(["a"], ["b"]);
        var data = saved.Encode();
        var text = Encoding.UTF8.GetString(data);
        Assert.Contains("<p class=\"notice\">This comparison was saved by a newer version of Juxta (format 2).</p>",
            Page(Encoding.UTF8.GetBytes(text.Replace("juxta-comparison 1", "juxta-comparison 2"))));
        Assert.Contains("<p class=\"notice\">The right side was edited after it was saved</p>",
            Page(Encoding.UTF8.GetBytes(text.Replace("\nb\n", "\nB\n"))));
        Assert.Contains("run past the end of the file", Page(data.AsMemory(0, data.Length - 3)));
        Assert.Contains("<h1>Can’t show this comparison</h1>", Page(default));
        // The reason is escaped: a binary side's name comes from the file.
        Assert.Contains("“&lt;b&gt;&amp;” appears to be a binary file.",
            Page((saved with { Left = new("<b>&", "/x", [0, 1, 2, 0]) }).Encode()));
    }
}
