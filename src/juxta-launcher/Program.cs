using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

[assembly: SupportedOSPlatform("windows")]

// Opens two files, or a saved comparison, in Juxta and returns right away.
//   juxta left.cfg right.cfg
//   juxta -c "$LOCAL" "$REMOTE"   copies first (git difftool deletes its temporary files)
//   juxta saved.juxta
// Exit statuses follow the macOS script: 64 usage, 66 no such file, 69 Juxta is missing or blocked, 74 can't copy.

const string Prefix = "juxta-";
const string Usage = """
    usage: juxta [-c] <left> <right>
           juxta [-c] <saved.juxta>
      -c  copy the files to a temporary folder first
    """;

static int Fail(int status, string message)
{
    // The usual code pages don't have every character a file name can. It's the console's own setting, so it's put back.
    if (Console.IsErrorRedirected)
    {
        using var stream = Console.OpenStandardError();
        stream.Write(Encoding.UTF8.GetBytes(message + "\n"));
        return status;
    }
    var before = Console.OutputEncoding;
    Console.OutputEncoding = Encoding.UTF8;
    try { Console.Error.WriteLine(message); }
    finally { Console.OutputEncoding = before; }
    return status;
}

// Git passes /dev/null for the missing side of an added or deleted file; its shell turns that into nul.
static bool IsNull(string path) => path is "/dev/null" || path.Equals("nul", StringComparison.OrdinalIgnoreCase)
    || path.Equals(@"\\.\nul", StringComparison.OrdinalIgnoreCase);

if (args is ["-h" or "--help"])
{
    Console.WriteLine(Usage);
    return 0;
}
bool copies = args is ["-c", ..];
var files = copies ? args[1..] : args;
bool isSaved = files is [var only] && Path.GetExtension(only).Equals(".juxta", StringComparison.OrdinalIgnoreCase);
if (files.Length != 2 && !isSaved) return Fail(64, Usage);
foreach (var file in files)
    if (!IsNull(file) && !File.Exists(file)) return Fail(66, $"juxta: {file}: No such file");

var app = Environment.GetEnvironmentVariable("JUXTA_APP") is { Length: > 0 } other ? other
    : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Juxta.exe"));
if (!File.Exists(app)) return Fail(69, $"juxta: {app}: Juxta isn't there");

var paths = files.Select(file => IsNull(file) ? file : Path.GetFullPath(file)).ToArray();
DeleteOldCopies();
// A saved comparison holds both sides, so there's nothing to copy.
if (!isSaved && (copies || paths.Any(IsNull)))
{
    try
    {
        // Juxta reads the files after this returns, and again to reload or save, so they stay.
        var folder = CreatePrivateFolder();
        paths = [Prepare(paths[0], Path.Combine(folder, "L"), paths[1]), Prepare(paths[1], Path.Combine(folder, "R"), paths[0])];
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
    {
        return Fail(74, $"juxta: {error.Message}");
    }
}

// Through the shell, so Juxta doesn't inherit this console's output and keep a waiting script from going on.
var start = new ProcessStartInfo(app) { UseShellExecute = true };
foreach (var path in paths) start.ArgumentList.Add(path);
try
{
    Process.Start(start)?.Dispose();
    return 0;
}
catch (Win32Exception error)
{
    return Fail(69, $"juxta: Juxta couldn't be started: {error.Message}");
}

// A copy, an empty file standing in for a missing side, or the file itself.
string Prepare(string path, string folder, string other)
{
    if (!IsNull(path) && !copies) return path;
    Directory.CreateDirectory(folder);
    var target = Path.Combine(folder, IsNull(path) ? (IsNull(other) ? "nothing" : Path.GetFileName(other)) + " (absent)" : Path.GetFileName(path));
    if (IsNull(path)) File.WriteAllBytes(target, []);
    else
    {
        File.Copy(path, target);
        // A read-only copy couldn't be cleaned up later.
        File.SetAttributes(target, FileAttributes.Normal);
    }
    return target;
}

// The files can hold passwords and keys, so only this user can open the folder, even if the temporary one is shared.
static string CreatePrivateFolder()
{
    var security = new DirectorySecurity();
    security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
    foreach (var identity in new[] { WindowsIdentity.GetCurrent().User!, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
        security.AddAccessRule(new(identity, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));
    var folder = new DirectoryInfo(Path.Combine(Path.GetTempPath(), Prefix + Guid.NewGuid().ToString("N")));
    folder.Create(security);
    return folder.FullName;
}

// Only folders named the way they are here, and never through a link to somewhere else.
static void DeleteOldCopies()
{
    try
    {
        foreach (var folder in new DirectoryInfo(Path.GetTempPath()).EnumerateDirectories(Prefix + "*"))
        {
            if (!Guid.TryParseExact(folder.Name[Prefix.Length..], "N", out _) || folder.Attributes.HasFlag(FileAttributes.ReparsePoint)
                || folder.CreationTimeUtc > DateTime.UtcNow.AddDays(-7)) continue;
            try { folder.Delete(recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // still in use, or another user's
        }
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } // another time
}
