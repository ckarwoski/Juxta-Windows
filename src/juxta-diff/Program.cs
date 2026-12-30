using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Juxta.Core;

// Command-line front end to Juxta.Core, for scripts and debugging.
// Exit status follows diff: 0 identical, 1 different, 2 trouble.
//
// One `.juxta` file can stand in for the two files: its sides are compared with the options saved in it,
// unless ignore options are given, which then replace them. `--save` writes the comparison to a `.juxta`
// file and prints nothing unless an output mode is given too.

const string usage = """
    usage: juxta-diff [--ignore-whitespace] [--ignore-case] [--ignore-timers]
                      [--stats | --json | --rows | --html [--context N | --all] [--paths]]
                      [--save <out.juxta> [--note <text>]] [--] (<left> <right> | <saved.juxta>)
    (either file can be - for standard input)
    """;

try
{
    return Run(args);
}
catch (Failure failure)
{
    Write(error: true, "juxta-diff: " + failure.Message.ReplaceLineEndings("\n") + "\n");
    return 2;
}

static int Run(string[] args)
{
    var options = new DiffOptions();
    Mode? mode = null;
    string? savePath = null, note = null;
    int? context = 3;
    bool htmlOptionGiven = false, includesPaths = false, endOfOptions = false;
    var paths = new List<string>();
    for (int k = 0; k < args.Length; k++)
    {
        var argument = args[k];
        string Value(string message) => ++k < args.Length ? args[k] : throw new Failure(message + "\n" + usage);
        if (endOfOptions)
        {
            paths.Add(argument);
            continue;
        }
        switch (argument)
        {
            case "--": endOfOptions = true; break;
            case "--ignore-whitespace" or "-w": options = options with { IgnoreWhitespace = true }; break;
            case "--ignore-case" or "-i": options = options with { IgnoreCase = true }; break;
            case "--ignore-timers" or "-t": options = options with { IgnoreTimers = true }; break;
            case "--stats": mode = Mode.Stats; break;
            case "--json": mode = Mode.Json; break;
            case "--rows": mode = Mode.Rows; break;
            case "--html": mode = Mode.Html; break;
            case "--save": savePath = Value("--save needs a file"); break;
            case "--note": note = Value("--note needs text"); break;
            case "--context":
                const string needsNumber = "--context needs a number of lines";
                if (!int.TryParse(Value(needsNumber), NumberStyles.None, CultureInfo.InvariantCulture, out int lines))
                    throw new Failure(needsNumber + "\n" + usage);
                context = lines;
                htmlOptionGiven = true;
                break;
            case "--all":
                context = null;
                htmlOptionGiven = true;
                break;
            case "--paths":
                includesPaths = true;
                htmlOptionGiven = true;
                break;
            case "-h" or "--help":
                Print(usage.ReplaceLineEndings("\n") + "\n");
                return 0;
            default:
                if (argument.StartsWith('-') && argument != "-") throw new Failure($"unknown option {argument}\n{usage}");
                paths.Add(argument);
                break;
        }
    }
    // One path is a saved comparison, if it has the extension the app opens as one.
    static bool IsSavedPath(string path) => Path.GetExtension(path).Equals(".juxta", StringComparison.OrdinalIgnoreCase);
    bool opensSaved = paths.Count == 1 && IsSavedPath(paths[0]);
    if (paths.Count != 2 && !opensSaved) throw new Failure("expected two files or one .juxta file\n" + usage);
    if (htmlOptionGiven && mode != Mode.Html) throw new Failure("--context, --all and --paths go with --html\n" + usage);
    if (note is not null && savePath is null) throw new Failure("--note goes with --save\n" + usage);
    // Also keeps --save from taking an input, "-" or an option as the file to write.
    if (savePath is not null && !IsSavedPath(savePath)) throw new Failure("--save needs a file ending in .juxta\n" + usage);
    if (paths is ["-", "-"]) throw new Failure("only one file can be standard input");

    // The comparison read from the `.juxta` file, or written by --save. --html and --json describe it as the
    // app's export does: its note, when it was saved and which sides were edited since.
    SavedComparison? saved = null;
    TextDocument left, right;
    // Kept for --save so the files aren't read twice.
    byte[]? leftData = null, rightData = null;
    if (opensSaved)
    {
        saved = Try(paths[0], () => SavedComparison.Decode(File.ReadAllBytes(paths[0])));
        (left, right) = Try(paths[0], saved.ToDocuments);
        options = saved.OptionsGiven(options);
    }
    else
    {
        (left, leftData) = Load(paths[0]);
        (right, rightData) = Load(paths[1]);
    }

    if (savePath is not null)
    {
        saved = Try(savePath, () =>
        {
            // A saved comparison's sides keep their sources, and their saved digests, so a side edited after
            // it was saved still shows as edited.
            var comparison = SavedComparison.From(left, right, options, leftData, rightData, saved?.Left, saved?.Right)
                with { Note = note ?? saved?.Note ?? "" };
            AtomicFile.WriteAllBytes(savePath, comparison.Encode());
            return comparison;
        });
    }

    long start = Stopwatch.GetTimestamp();
    var result = Comparator.Compare(left.Lines, right.Lines, options);
    var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds.ToString("F2", CultureInfo.InvariantCulture);
    var hidden = left.HiddenDifferencesFrom(right);
    // Null when either side is pasted text (from a .juxta file), which has no bytes of its own.
    var byteIdentical = left.IsByteIdenticalTo(right);
    // With an ignore option, differences it hides don't count, as with `diff -w`.
    bool identical = result.IsIdentical && (options.IgnoresAny || (hidden.Length == 0 && byteIdentical != false));

    // With --save, nothing is printed unless an output mode was asked for.
    if (mode is null && savePath is null) mode = Mode.Stats;
    switch (mode)
    {
        case Mode.Stats:
            static string Flag(bool value) => value ? "true" : "false";
            Print($"hunks={result.Hunks.Length} modified={result.ChangedLines} deleted={result.DeletedLines} "
                + $"inserted={result.InsertedLines} approximate={Flag(result.IsApproximate)} hidden="
                + (hidden.Length == 0 ? "none" : string.Join(',', hidden.Select(aspect => TextFormat.Name(aspect).Replace(' ', '-'))))
                + (byteIdentical is bool same ? $" byte-identical={Flag(same)}" : "") + $" ms={elapsed}\n");
            break;
        case Mode.Rows:
            Print(FormatRows(result, left, right, options));
            break;
        case Mode.Html:
            var report = new HtmlReport(left, right, result, options) { Context = context };
            // Names only unless asked: the page is meant to be shared. Standard input has no path. A saved side
            // has no path of its own; the one it was saved from is shown instead.
            if (includesPaths)
            {
                static string? Shown(string? path) => path is null ? null : HtmlReport.DisplayPath(path);
                report.LeftPath = Shown(left.Path ?? saved?.Left.Path);
                report.RightPath = Shown(right.Path ?? saved?.Right.Path);
            }
            if (saved is not null) report.Describe(saved);
            Print(report.Render());
            break;
        case Mode.Json:
            // For a .juxta file, the sides' saved names stand in for the paths.
            Print(FormatJson(result, left, right, opensSaved ? left.Name : paths[0], opensSaved ? right.Name : paths[1],
                identical, hidden, byteIdentical, elapsed, saved));
            break;
    }
    return identical ? 0 : 1;
}

/// A file and its bytes.
static (TextDocument, byte[]) Load(string path) => Try(path, () =>
{
    if (path == "-")
    {
        using var input = new MemoryStream();
        Console.OpenStandardInput().CopyTo(input);
        var bytes = input.ToArray();
        return (TextDocument.FromFile(bytes, "-"), bytes);
    }
    var full = Path.GetFullPath(path);
    var data = File.ReadAllBytes(full);
    return (TextDocument.FromFile(data, Path.GetFileName(full), full), data);
});

static T Try<T>(string path, Func<T> action)
{
    try
    {
        return action();
    }
    catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
    {
        throw new Failure($"{path}: The file or folder doesn’t exist.");
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
        or NotSupportedException or BinaryFileException or SavedComparisonException)
    {
        throw new Failure($"{path}: {error.Message}");
    }
}

static string FormatRows(DiffResult result, TextDocument left, TextDocument right, DiffOptions options)
{
    // The line with each highlighted range wrapped in brackets.
    static string Marked(string line, IntRange[]? highlights)
    {
        var marked = new StringBuilder();
        int position = 0;
        foreach (var range in highlights ?? [])
        {
            marked.Append(line, position, range.Start - position).Append('[').Append(line, range.Start, range.Length).Append(']');
            position = range.End;
        }
        return marked.Append(line, position, line.Length - position).ToString();
    }
    var output = new StringBuilder();
    foreach (var row in result.Rows)
    {
        var a = row.Left >= 0 ? left.Lines[row.Left] : "";
        var b = row.Right >= 0 ? right.Lines[row.Right] : "";
        switch (row.Kind)
        {
            case RowKind.Same: output.Append("  ").Append(a); break;
            case RowKind.Deleted: output.Append("- ").Append(a); break;
            case RowKind.Inserted: output.Append("+ ").Append(b); break;
            case RowKind.Changed:
                var inline = Comparator.GetInlineChanges(a, b, options);
                output.Append("~ ").Append(Marked(a, inline?.Left)).Append(" => ").Append(Marked(b, inline?.Right));
                break;
        }
        output.Append('\n');
    }
    return output.ToString();
}

/// One line of JSON with its keys sorted, as the macOS version writes it.
static string FormatJson(DiffResult result, TextDocument left, TextDocument right, string leftName, string rightName,
    bool identical, FormatAspect[] hidden, bool? byteIdentical, string elapsed, SavedComparison? saved)
{
    using var stream = new MemoryStream();
    using (var json = new Utf8JsonWriter(stream, new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
    {
        json.WriteStartObject();
        json.WriteBoolean("approximate", result.IsApproximate);
        if (byteIdentical is bool same) json.WriteBoolean("byteIdentical", same); else json.WriteNull("byteIdentical");
        json.WriteNumber("deleted", result.DeletedLines);
        json.WriteStartArray("hiddenDifferences");
        foreach (var aspect in hidden) json.WriteStringValue(TextFormat.Name(aspect));
        json.WriteEndArray();
        json.WriteStartArray("hunks");
        foreach (var hunk in result.Hunks)
        {
            var rows = result.Rows[hunk.Start..hunk.End];
            // The row before a hunk is always the same on both sides, with lines on both.
            var previous = hunk.Start > 0 ? result.Rows[hunk.Start - 1] : new DiffRow(-1, -1, RowKind.Same);
            json.WriteStartObject();
            foreach (var side in new[] { Side.Left, Side.Right })
            {
                // 1-based first line of the side's part of the hunk (for an empty part, the line it comes
                // before), and how many lines it has.
                json.WriteStartObject(side == Side.Left ? "left" : "right");
                json.WriteNumber("count", rows.Count(row => row.Line(side) >= 0));
                json.WriteNumber("start", previous.Line(side) + 2);
                json.WriteEndObject();
            }
            json.WriteString("rows", string.Concat(rows.Select(row => " ~-+"[(int)row.Kind])));
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteBoolean("identical", identical);
        json.WriteNumber("inserted", result.InsertedLines);
        json.WriteString("left", leftName);
        json.WriteNumber("leftLines", left.Lines.Length);
        json.WriteNumber("modified", result.ChangedLines);
        json.WritePropertyName("ms");
        json.WriteRawValue(elapsed);
        json.WriteString("right", rightName);
        json.WriteNumber("rightLines", right.Lines.Length);
        if (saved is not null)
        {
            json.WriteStartObject("saved");
            json.WriteString("date", SavedComparison.FormatDate(saved.Saved));
            json.WriteStartArray("edited");
            if (!saved.Left.MatchesDigest) json.WriteStringValue("left");
            if (!saved.Right.MatchesDigest) json.WriteStringValue("right");
            json.WriteEndArray();
            json.WriteString("note", saved.Note);
            json.WriteEndObject();
        }
        json.WriteEndObject();
    }
    return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
}

static void Print(string text) => Write(error: false, text);

/// UTF-8 to files and pipes, whatever the console's code page; through the console when there is one.
static void Write(bool error, string text)
{
    if (error ? Console.IsErrorRedirected : Console.IsOutputRedirected)
    {
        using var stream = error ? Console.OpenStandardError() : Console.OpenStandardOutput();
        stream.Write(Encoding.UTF8.GetBytes(text));
        return;
    }
    // The usual code pages have no curly quotes, for one. It's the console's own setting, so it's put back.
    var before = Console.OutputEncoding;
    Console.OutputEncoding = Encoding.UTF8;
    try { (error ? Console.Error : Console.Out).Write(text); }
    finally { Console.OutputEncoding = before; }
}

enum Mode { Stats, Json, Rows, Html }

sealed class Failure(string message) : Exception(message);
