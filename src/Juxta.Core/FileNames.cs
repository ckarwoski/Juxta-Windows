namespace Juxta.Core;

public static class FileNames
{
    private const string Invalid = "\\/:*?\"<>|";

    /// <summary>
    /// The name suggested for a saved or exported comparison, without an extension: the note, else
    /// "&lt;left&gt; vs &lt;right&gt;", made fit for a Windows file name.
    /// </summary>
    public static string Suggest(string note, string left, string right)
    {
        var name = string.IsNullOrWhiteSpace(note) ? $"{left} vs {right}" : note.Trim();
        name = string.Concat(name.Select(c => Invalid.Contains(c) || char.IsControl(c) ? '-' : c)).TrimStart('.', ' ');
        if (name.Length > 80)
        {
            // At the last space, unless that leaves too little; never through a surrogate pair.
            int space = name.LastIndexOf(' ', 79);
            name = name[..(space >= 40 ? space : char.IsHighSurrogate(name[79]) ? 79 : 80)];
        }
        // Windows drops trailing dots and spaces, and names like "con" or "com1.txt" are devices.
        name = name.TrimEnd('.', ' ');
        if (name.Length == 0) return "Comparison";
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        bool reserved = stem is "CON" or "PRN" or "AUX" or "NUL"
            || stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsAsciiDigit(stem[3]);
        return reserved ? "_" + name : name;
    }
}
