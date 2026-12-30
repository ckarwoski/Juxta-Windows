using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Juxta.Core.Tests;

/// <summary>Runs the juxta command with a stand-in for the app that writes down the arguments it was given.</summary>
public sealed class LauncherTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("juxta launcher ").FullName;
    private readonly string _left, _right;

    public LauncherTests()
    {
        _left = Temp("left side.cfg");
        _right = Temp("right.cfg");
        File.WriteAllText(_left, "mtu 9000\n");
        File.WriteAllText(_right, "mtu 1500\n");
        Directory.CreateDirectory(Temp("tmp"));
        // Renamed when complete, so a test never reads half of it.
        File.WriteAllText(Temp("app.cmd"), """
            @echo off
            (for %%a in (%*) do @echo %%~a) > "%~dp0args.part"
            ren "%~dp0args.part" args.txt
            """.ReplaceLineEndings("\r\n"));
    }

    public void Dispose()
    {
        // The stand-in may still be closing.
        for (int attempt = 0; ; attempt++)
        {
            try { Directory.Delete(_folder, recursive: true); return; }
            catch (Exception error) when (attempt < 20 && error is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }
        }
    }

    private string Temp(string name) => Path.Combine(_folder, name);

    private (int Status, string Error) Run(string? app, params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "juxta.exe"), arguments)
        {
            RedirectStandardError = true, CreateNoWindow = true, WorkingDirectory = _folder,
        };
        start.Environment["JUXTA_APP"] = app ?? Temp("app.cmd");
        start.Environment["TEMP"] = start.Environment["TMP"] = Temp("tmp");
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, error);
    }

    private string[] Opened(params string[] arguments)
    {
        var (status, error) = Run(null, arguments);
        Assert.True(status == 0, $"exit {status}: {error}");
        var wait = Stopwatch.StartNew();
        while (!File.Exists(Temp("args.txt")))
        {
            Assert.True(wait.Elapsed < TimeSpan.FromSeconds(15), "the app wasn't started");
            Thread.Sleep(20);
        }
        return File.ReadAllLines(Temp("args.txt"));
    }

    [Fact]
    public void PassesFullPaths() => Assert.Equal([_left, _right], Opened("left side.cfg", "right.cfg"));

    [Fact]
    public void CopiesFirstWhenAsked()
    {
        var opened = Opened("-c", _left, _right);
        Assert.Equal(["left side.cfg", "right.cfg"], opened.Select(Path.GetFileName));
        Assert.All(opened, path => Assert.StartsWith(Temp("tmp"), path));
        Assert.Equal("mtu 9000\n", File.ReadAllText(opened[0]));
        Assert.Equal("mtu 1500\n", File.ReadAllText(opened[1]));
    }

    [Theory]
    [InlineData("/dev/null")]
    [InlineData("nul")]
    public void ShowsAMissingSideAsAnEmptyFile(string missing)
    {
        var opened = Opened(missing, _right);
        Assert.Equal("right.cfg (absent)", Path.GetFileName(opened[0]));
        Assert.Empty(File.ReadAllBytes(opened[0]));
        Assert.Equal(_right, opened[1]);
    }

    [Fact]
    public void OpensASavedComparison()
    {
        File.WriteAllText(Temp("a.juxta"), "");
        Assert.Equal([Temp("a.juxta")], Opened("-c", "a.juxta"));
    }

    [Fact]
    public void CopiesOfReadOnlyFilesCanBeDeleted()
    {
        File.SetAttributes(_left, FileAttributes.ReadOnly);
        var opened = Opened("-c", _left, _right);
        File.SetAttributes(_left, FileAttributes.Normal);
        Assert.False(File.GetAttributes(opened[0]).HasFlag(FileAttributes.ReadOnly));
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void OnlyThisUserCanOpenTheCopies()
    {
        var opened = Opened("-c", _left, _right);
        var allowed = new FileInfo(opened[0]).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>().Select(rule => rule.IdentityReference.Value).Distinct().Order();
        // And Windows itself.
        Assert.Equal(new[] { "S-1-5-18", WindowsIdentity.GetCurrent().User!.Value }.Order(), allowed);
    }

    [Fact]
    public void DeletesOnlyItsOwnOldCopies()
    {
        static string Id() => Guid.NewGuid().ToString("N");
        string Folder(string name, int days)
        {
            var path = Directory.CreateDirectory(Path.Combine(Temp("tmp"), name)).FullName;
            File.WriteAllText(Path.Combine(path, "a.cfg"), "x");
            Directory.SetCreationTimeUtc(path, DateTime.UtcNow.AddDays(-days));
            return path;
        }
        var old = Folder("juxta-" + Id(), 8);
        string[] kept = [Folder("juxta-" + Id(), 6), Folder("juxta-notes", 8), Folder(Id(), 8), Folder("other", 8)];
        Opened(_left, _right);
        Assert.False(Directory.Exists(old));
        Assert.All(kept, path => Assert.True(File.Exists(Path.Combine(path, "a.cfg")), path));
    }

    [Fact]
    public void SaysWhenTheAppCannotStart()
    {
        File.WriteAllText(Temp("broken.exe"), "not a program");
        var (status, error) = Run(Temp("broken.exe"), _left, _right);
        Assert.Equal(69, status);
        Assert.StartsWith("juxta: Juxta couldn't be started: ", error);
        Assert.Single(error.Trim().Split('\n'));
    }

    [Theory]
    [InlineData("-h")]
    [InlineData("--help")]
    public void HelpIsNotAnError(string option) => Assert.Equal((0, ""), Run(null, option));

    [Fact]
    public void ReportsErrors()
    {
        Assert.StartsWith("usage: juxta", Run(null).Error);
        Assert.Equal(64, Run(null, _left).Status);
        Assert.Equal(64, Run(null, _left, _right, _left).Status);
        Assert.Equal((66, "juxta: nope.cfg: No such file"), (Run(null, "nope.cfg", _right).Status, Run(null, "nope.cfg", _right).Error.Trim()));
        Assert.Equal(69, Run(Temp("missing.exe"), _left, _right).Status);
        Assert.False(File.Exists(Temp("args.txt")));
    }
}
