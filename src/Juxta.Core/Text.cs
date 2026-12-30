using System.Globalization;
using System.Text;

namespace Juxta.Core;

/// <summary>
/// Unicode details that have to match the Swift engine, which works in grapheme clusters where
/// .NET works in UTF-16 units.
/// </summary>
internal static class Text
{
    /// <summary>
    /// Whether every UTF-16 unit is a character of its own: nothing below U+0300 combines (lines
    /// never hold a CR LF pair).
    /// </summary>
    public static bool IsSimple(ReadOnlySpan<char> text) => !text.ContainsAnyInRange('\u0300', '\uFFFF');

    /// <summary>The UTF-16 length of the character (grapheme cluster) at <paramref name="index"/>.</summary>
    public static int CharacterLength(string text, int index) =>
        StringInfo.GetNextTextElementLength(text.AsSpan(index));

    /// <summary>
    /// Lowercases as Swift does. .NET's invariant casing leaves U+0130 (İ) alone; its full mapping
    /// is the only one that isn't one character to one.
    /// </summary>
    public static string Lowercased(string text)
    {
        var lower = text.ToLowerInvariant();
        return lower.Contains('\u0130') ? lower.Replace("\u0130", "i\u0307", StringComparison.Ordinal) : lower;
    }

    /// <summary>Runs of whitespace as single spaces, with none at either end.</summary>
    public static string CollapseWhitespace(string line)
    {
        var result = new StringBuilder(line.Length);
        bool simple = IsSimple(line), pending = false;
        for (int k = 0; k < line.Length;)
        {
            int length = simple ? 1 : CharacterLength(line, k);
            // A character is whitespace if its first scalar is, whatever combines with it.
            if (char.IsWhiteSpace(line[k])) pending = true;
            else
            {
                if (pending && result.Length > 0) result.Append(' ');
                pending = false;
                result.Append(line, k, length);
            }
            k += length;
        }
        return result.ToString();
    }

    /// <summary>Without the spaces (Unicode Zs) and tabs at either end.</summary>
    public static string TrimSpaces(string line)
    {
        static bool IsTrimmed(char c) => c == '\t' || char.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;
        int start = 0, end = line.Length;
        while (start < end && IsTrimmed(line[start])) start++;
        while (end > start && IsTrimmed(line[end - 1])) end--;
        return line[start..end];
    }
}
