using System.Runtime.CompilerServices;
using System.Xml;
using Juxta.Core;

namespace Juxta.Core.Tests;

/// <summary>
/// Tests that measure time, run alone after the others so a busy machine doesn't fail them.
/// </summary>
[CollectionDefinition("Timing", DisableParallelization = true)]
public sealed class TimingCollection;

internal static class Fixtures
{
    public static readonly string Root = FindRoot();
    public static readonly string Pairs = Path.Combine(Root, "pairs");

    private static string FindRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "Fixtures"));

    /// <summary>The "left" or "right" file of the fixture whose folder starts with the number.</summary>
    public static string File(string number, string side, string folder = "pairs") =>
        Directory.GetFiles(Directory.GetDirectories(Path.Combine(Root, folder), number + "-*").Single(), side + ".*").Single();

    public static (TextDocument Left, TextDocument Right) Load(string number, string folder = "pairs") =>
        (TextDocument.Load(File(number, "left", folder)), TextDocument.Load(File(number, "right", folder)));

    public static IEnumerable<string> Numbers => Directory.GetDirectories(Pairs).Select(dir => Path.GetFileName(dir)[..2]);
}

internal static class Check
{
    /// <summary>Every line of both files appears exactly once, in order.</summary>
    public static void RebuildsBothFiles(DiffResult result, int leftCount, int rightCount)
    {
        Assert.Equal(Enumerable.Range(0, leftCount), result.Rows.Where(row => row.Left >= 0).Select(row => row.Left));
        Assert.Equal(Enumerable.Range(0, rightCount), result.Rows.Where(row => row.Right >= 0).Select(row => row.Right));
    }

    public static void WellFormed(string html)
    {
        using var reader = XmlReader.Create(new StringReader(html), new() { DtdProcessing = DtdProcessing.Ignore });
        while (reader.Read()) { }
    }

    /// <summary>"-old", "+new", "~old => new" or "=same", for readable comparisons.</summary>
    public static string Describe(DiffRow row, string[] left, string[] right) => row.Kind switch
    {
        RowKind.Same => "=" + left[row.Left],
        RowKind.Changed => "~" + left[row.Left] + " => " + right[row.Right],
        RowKind.Deleted => "-" + left[row.Left],
        _ => "+" + right[row.Right],
    };

    public static string[][] Hunks(DiffResult result, string[] left, string[] right) =>
        [.. result.Hunks.Select(hunk => result.Rows[hunk.Start..hunk.End].Select(row => Describe(row, left, right)).ToArray())];

    /// <summary>The highlighted text, for readable assertions.</summary>
    public static (string[] Left, string[] Right)? Lit(string a, string b, DiffOptions? options = null) =>
        Comparator.GetInlineChanges(a, b, options) is not { } inline ? null
            : ([.. inline.Left.Select(range => a[range.Start..range.End])], [.. inline.Right.Select(range => b[range.Start..range.End])]);
}

internal static class RandomExtensions
{
    public static T Pick<T>(this Random random, T[] items) => items[random.Next(items.Length)];
    public static T[] Many<T>(this Random random, int min, int max, Func<T> make) =>
        [.. Enumerable.Range(0, random.Next(min, max + 1)).Select(_ => make())];
}
