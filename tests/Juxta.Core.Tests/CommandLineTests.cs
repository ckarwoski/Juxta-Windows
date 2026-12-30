using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Juxta.Core.Tests;

/// <summary>
/// Runs juxta-diff itself: exit statuses, --save and reading .juxta files back, option replacement, re-saving,
/// and usage errors. The same checks as scripts/test-juxta-diff.sh, without needing a Unix shell.
/// </summary>
public sealed class CommandLineTests : IDisposable
{
    private static readonly string TimersLeft = Fixtures.File("23", "left"), TimersRight = Fixtures.File("23", "right");
    private static readonly string SameLeft = Fixtures.File("14", "left"), SameRight = Fixtures.File("14", "right");
    private readonly string _folder = Directory.CreateTempSubdirectory("juxta-diff-test-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Temp(string name) => Path.Combine(_folder, name);

    private static (int Status, string Output, string Error) Run(byte[]? input, params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "juxta-diff.exe"), arguments)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (input is not null) process.StandardInput.BaseStream.Write(input);
        process.StandardInput.Close();
        process.WaitForExit();
        return (process.ExitCode, output.Result, error.Result);
    }

    private static string Expect(int status, params string[] arguments)
    {
        var result = Run(null, arguments);
        Assert.True(result.Status == status, $"exit {result.Status}, expected {status}: {string.Join(' ', arguments)}\n{result.Error}");
        return status == 2 ? result.Error : result.Output;
    }

    private static string WithoutTime(string stats) => Regex.Replace(stats, " ms=.*", "");

    [Fact]
    public void ExitStatusesFollowDiff()
    {
        Assert.Contains("byte-identical=true", Expect(0, SameLeft, SameRight));
        Expect(1, TimersLeft, TimersRight);
        Assert.Contains("doesn’t exist", Expect(2, TimersLeft, Temp("missing.txt")));
        Assert.Contains("appears to be a binary file", Expect(2, Fixtures.File("11", "left"), TimersRight));
        // Same lines in other bytes still differ, unless told to ignore differences.
        Assert.Contains("hidden=line-endings", Expect(1, Fixtures.File("01", "left"), Fixtures.File("01", "right")));
        Expect(0, "-w", Fixtures.File("01", "left"), Fixtures.File("01", "right"));
        Assert.StartsWith("usage: juxta-diff", Expect(0, "--help"));
    }

    [Fact]
    public void SavesAndReadsBack()
    {
        // --save prints nothing unless a mode is asked for, and keeps the exit status.
        Assert.Equal("", Expect(1, "--save", Temp("t.juxta"), "--note", "-checked by script", "-t", TimersLeft, TimersRight));
        var saved = File.ReadAllText(Temp("t.juxta"));
        Assert.Contains("\nnote: -checked by script\n", saved);
        Assert.Contains("\noptions: ignore-timers\n", saved);
        Assert.Contains($"\nsource: {TimersLeft}\n", saved);
        Assert.Equal("", Expect(0, "--save", Temp("same.juxta"), SameLeft, SameRight));
        Assert.Contains("hunks=", Expect(1, "--save", Temp("s.juxta"), "--stats", TimersLeft, TimersRight));
        Assert.Equal(3, Directory.GetFiles(_folder).Length); // no temporary files left

        // A .juxta file uses its saved options, unless ignore options replace them.
        Assert.Equal(WithoutTime(Expect(1, "-t", TimersLeft, TimersRight)), WithoutTime(Expect(1, Temp("t.juxta"))));
        Assert.Equal(WithoutTime(Expect(1, "-w", TimersLeft, TimersRight)), WithoutTime(Expect(1, "-w", Temp("t.juxta"))));
        Expect(0, Temp("same.juxta"));
        Expect(1, "--rows", Temp("t.juxta"));
        var html = Expect(1, "--html", Temp("t.juxta"));
        Assert.Contains("<p class=\"note\">-checked by script</p>", html);
        Assert.Contains("Saved ", html);
        Assert.DoesNotContain("23-show-output-timers", html);
        Assert.Contains("23-show-output-timers", Expect(1, "--html", "--paths", Temp("t.juxta")));

        using var json = JsonDocument.Parse(Expect(1, "--json", Temp("t.juxta")));
        Assert.Equal("-checked by script", json.RootElement.GetProperty("saved").GetProperty("note").GetString());
        Assert.Equal("left.txt", json.RootElement.GetProperty("left").GetString());
        Assert.Equal(6, json.RootElement.GetProperty("modified").GetInt32());
        var keys = json.RootElement.EnumerateObject().Select(property => property.Name).ToArray();
        Assert.Equal(keys.Order(StringComparer.Ordinal), keys);
        var hunk = json.RootElement.GetProperty("hunks")[0];
        Assert.Equal(hunk.GetProperty("rows").GetString()!.Length, hunk.GetProperty("left").GetProperty("count").GetInt32());
    }

    [Fact]
    public void ResavingKeepsSourcesNotesAndEditedSides()
    {
        // Standard input is saved with "-" as its source.
        Assert.Equal(1, Run(File.ReadAllBytes(TimersLeft), "--save", Temp("stdin.juxta"), "-", TimersRight).Status);
        var text = File.ReadAllText(Temp("stdin.juxta"));
        Assert.Contains("\nsource: -\n", text);
        // The right side is edited to say something else of the same length.
        Assert.Contains("INIT/DROTHER", text);
        File.WriteAllText(Temp("edited.juxta"), text.Replace("INIT/DROTHER", "FULL/DR     "));
        Assert.Contains("The right side was edited after it was saved", Expect(1, "--html", Temp("edited.juxta")));
        Assert.Equal("", Expect(1, "--save", Temp("resaved.juxta"), Temp("edited.juxta")));
        var resaved = File.ReadAllText(Temp("resaved.juxta"));
        Assert.Contains("\nsource: -\n", resaved);
        Assert.Contains($"\nsource: {TimersRight}\n", resaved);
        Assert.Contains(Regex.Matches(text, "\nsha256: .*\n")[^1].Value, resaved);
        Assert.Contains("\"edited\":[\"right\"]", Expect(1, "--json", Temp("resaved.juxta")));

        // --note and ignore options replace the saved ones; without them, they're kept.
        Expect(1, "--save", Temp("t.juxta"), "--note", "first", "-t", TimersLeft, TimersRight);
        Expect(1, "--save", Temp("again.juxta"), Temp("t.juxta"));
        Assert.Contains("\nnote: first\noptions: ignore-timers\n", File.ReadAllText(Temp("again.juxta")));
        Expect(1, "--save", Temp("again.juxta"), "--note", "new note", "-i", Temp("t.juxta"));
        Assert.Contains("\nnote: new note\noptions: ignore-case\n", File.ReadAllText(Temp("again.juxta")));
    }

    /// <summary>A file as the macOS version writes it, and identical pasted sides, which have no bytes to compare.</summary>
    [Fact]
    public void ReadsAMacFile()
    {
        const string body = "interface Gi0/1\n shutdown\n";
        var sha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
        string Side(string name) => $"\n{name}\nname: {name}\nsource: pasted\nbytes: {body.Length}\nsha256: {sha}\n";
        File.WriteAllText(Temp("pasted.JUXTA"), "juxta-comparison 1\nsaved: 2026-10-21T14:03:12-04:00\nnote:\noptions:\n"
            + Side("left") + Side("right") + $"\n--- left\n{body}\n--- right\n{body}\n");
        Assert.Contains("hunks=0", Expect(0, Temp("pasted.JUXTA")));
        var json = Expect(0, "--json", Temp("pasted.JUXTA"));
        Assert.Contains("\"byteIdentical\":null", json);
        Assert.Contains("\"identical\":true", json);
    }

    [Fact]
    public void Trouble()
    {
        File.WriteAllText(Temp("bad.juxta"), "hello\n");
        Assert.Contains("isn’t a valid Juxta comparison", Expect(2, Temp("bad.juxta")));
        Expect(2, "--save", Path.Combine(Temp("missing"), "out.juxta"), TimersLeft, TimersRight);
        string[][] cases =
        [
            ["--note", "x", TimersLeft, TimersRight], ["--save"], ["--save", Temp("x.juxta"), "--note"],
            ["--save", Temp("out.txt"), TimersLeft, TimersRight], ["--save", "-", TimersLeft, TimersRight],
            ["--save", "--json", TimersLeft, TimersRight], [TimersLeft], ["--paths", Temp("bad.juxta")],
            ["--save", Temp("x.juxta"), "-", "-"], ["--html", "--context", "-1", TimersLeft, TimersRight], ["--nope"],
        ];
        foreach (var arguments in cases) Assert.StartsWith("juxta-diff: ", Expect(2, arguments));
        Assert.Equal([Temp("bad.juxta")], Directory.GetFiles(_folder)); // a usage error writes nothing
    }
}
