using System.Globalization;
using System.Text;

namespace Juxta.Core;

/// <summary>
/// What a double-click selects. Words are shaped for configs and show output: a run of letters, digits
/// and <c>. : / - _</c> is one word, so <c>10.1.1.1/24</c>, <c>2001:db8::1</c>,
/// <c>GigabitEthernet0/0/1</c> and <c>route-map</c> each select whole. Any other character, including a
/// space, is a word of its own.
/// </summary>
public static class Words
{
    /// <summary>
    /// The UTF-16 range of the word containing the character at <paramref name="offset"/>. An offset at
    /// the end of the line picks the last character, as a click past the end does; an empty line gives an
    /// empty range. Characters (grapheme clusters) are never split, so a surrogate pair or a combining
    /// sequence stays whole.
    /// </summary>
    public static IntRange RangeAt(int offset, string line)
    {
        // A click past the end picks the last character.
        offset = Math.Min(offset, line.Length - 1);
        int runStart = 0, position = 0;
        bool found = false;
        while (position < line.Length)
        {
            int width = Text.CharacterLength(line, position);
            bool inWord = IsWordCharacter(line.AsSpan(position, width));
            if (found)
            {
                // Past the clicked character: its word ends at the first other character.
                if (!inWord) break;
            }
            else if (offset < position + width)
            {
                if (!inWord) return new(position, position + width);
                found = true;
            }
            else if (!inWord) runStart = position + width;
            position += width;
        }
        return found ? new(runStart, position) : new(position, position);
    }

    private static bool IsWordCharacter(ReadOnlySpan<char> character)
    {
        if (character.Length == 1 && character[0] is '.' or ':' or '/' or '-' or '_') return true;
        Rune.DecodeFromUtf16(character, out var first, out _);
        return Rune.IsLetter(first) || Rune.IsNumber(first);
    }
}
