using System.Diagnostics;

// Opens two files, or a saved comparison, in Juxta and returns right away.
//   juxta left.cfg right.cfg
//   juxta -c "$LOCAL" "$REMOTE"   copies first (git difftool deletes its temporary files)
//   juxta saved.juxta
// Exit statuses follow the macOS script: 64 usage, 66 no such file, 69 Juxta is missing, 74 can't copy.

const string Usage = """
    usage: juxta [-c] <left> <right>
           juxta [-c] <saved.juxta>
      -c  copy the files to a temporary folder first
    """;

static int Fail(int status, string message)
{
    Console.Error.WriteLine(message);
    return status;
}

// Git passes /dev/null for the missing side of an added or deleted file; its shell turns that into nul.
static bool IsNull(string path) => path is "/dev/null" || path.Equals("nul", StringComparison.OrdinalIgnoreCase)
    || path.Equals(@"\\.\nul", StringComparison.OrdinalIgnoreCase);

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
// A saved comparison holds both sides, so there's nothing to copy.
if (!isSaved && (copies || paths.Any(IsNull)))
{
    try
    {
        var root = Path.Combine(Path.GetTempPath(), "juxta");
        DeleteOldCopies(root);
        // Juxta reads the files after this returns, and again to reload or save, so they stay.
        var folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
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
Process.Start(start)?.Dispose();
return 0;

// A copy, an empty file standing in for a missing side, or the file itself.
string Prepare(string path, string folder, string other)
{
    if (!IsNull(path) && !copies) return path;
    Directory.CreateDirectory(folder);
    var target = Path.Combine(folder, IsNull(path) ? (IsNull(other) ? "nothing" : Path.GetFileName(other)) + " (absent)" : Path.GetFileName(path));
    if (IsNull(path)) File.WriteAllBytes(target, []);
    else File.Copy(path, target);
    return target;
}

static void DeleteOldCopies(string root)
{
    if (!Directory.Exists(root)) return;
    foreach (var folder in Directory.GetDirectories(root))
    {
        try
        {
            if (Directory.GetCreationTimeUtc(folder) < DateTime.UtcNow.AddDays(-7)) Directory.Delete(folder, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Still in use, or read-only; another time.
        }
    }
}
