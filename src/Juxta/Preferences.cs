using System.Text.Json;
using Juxta.Core;

namespace Juxta;

/// <summary>What Juxta remembers, kept in <c>%LOCALAPPDATA%\Juxta\settings.json</c>.</summary>
internal static class Preferences
{
    private sealed class Stored
    {
        public DiffOptions Options { get; set; } = new();
        public TextStyle TextStyle { get; set; } = new();
        public bool ExportAllLines { get; set; }
        public int ExportContext { get; set; } = 3;
        public bool ExportPaths { get; set; }
        public List<string> Recent { get; set; } = [];
        public WindowPlacement? Placement { get; set; }
    }

    internal sealed record WindowPlacement(int X, int Y, int Width, int Height, bool Maximized);

    private const int RecentLimit = 10;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary><c>JUXTA_PROFILE</c> keeps test runs away from the real settings and any open Juxta.</summary>
    private static readonly string? TestFolder = Environment.GetEnvironmentVariable("JUXTA_PROFILE") is { Length: > 0 } folder ? folder : null;
    public static readonly string Folder = TestFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Juxta");
    private static readonly string FilePath = Path.Combine(Folder, "settings.json");
    private static readonly Stored Values = Load();

    /// <summary>Every window follows the text style: setting it tells them all to redraw.</summary>
    public static event Action? TextStyleChanged;

    private static Stored Load()
    {
        try
        {
            var stored = JsonSerializer.Deserialize<Stored>(File.ReadAllText(FilePath)) ?? new();
            // Edited by hand, it can say null or anything else.
            stored.Options ??= new();
            stored.TextStyle = (stored.TextStyle ?? new()).Valid;
            stored.ExportContext = Math.Clamp(stored.ExportContext, 0, 999);
            (stored.Recent ??= []).RemoveAll(string.IsNullOrEmpty);
            if (stored.Placement is { Width: <= 0 } or { Height: <= 0 }) stored.Placement = null;
            return stored;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new(); // the first run, or a damaged file
        }
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            // Each zoom step saves, so this doesn't wait for the disk.
            AtomicFile.WriteAllBytes(FilePath, JsonSerializer.SerializeToUtf8Bytes(Values, Json), flushToDisk: false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Settings that can't be written still apply until Juxta closes.
        }
    }

    public static DiffOptions Options
    {
        get => Values.Options;
        set { Values.Options = value; Save(); }
    }

    public static TextStyle TextStyle
    {
        get => Values.TextStyle;
        set
        {
            if (value == Values.TextStyle) return;
            Values.TextStyle = value;
            Save();
            TextStyleChanged?.Invoke();
        }
    }

    public static (bool AllLines, int Context, bool Paths) Export
    {
        get => (Values.ExportAllLines, Values.ExportContext, Values.ExportPaths);
        set { (Values.ExportAllLines, Values.ExportContext, Values.ExportPaths) = value; Save(); }
    }

    public static WindowPlacement? Placement
    {
        get => Values.Placement;
        set { Values.Placement = value; Save(); }
    }

    /// <summary>Saved comparisons opened or saved, newest first.</summary>
    public static IReadOnlyList<string> Recent => Values.Recent;

    public static void NoteRecent(string path)
    {
        Values.Recent.RemoveAll(other => string.Equals(other, path, StringComparison.OrdinalIgnoreCase));
        Values.Recent.Insert(0, path);
        if (Values.Recent.Count > RecentLimit) Values.Recent.RemoveRange(RecentLimit, Values.Recent.Count - RecentLimit);
        Save();
        if (TestFolder is null) Native.AddToRecentDocuments(path);
    }

    public static void ForgetRecent(string path)
    {
        if (Values.Recent.RemoveAll(other => string.Equals(other, path, StringComparison.OrdinalIgnoreCase)) > 0) Save();
    }

    public static void ClearRecent()
    {
        Values.Recent.Clear();
        Save();
    }
}
