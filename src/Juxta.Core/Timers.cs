using System.Text;

namespace Juxta.Core;

/// <summary>
/// Finds the timers in show output (route and neighbor ages, uptimes, dead times) so Ignore Timers
/// can compare them as equal.
///
/// A timer is one of these, alone between separators (not inside a word, an address or a dotted or
/// colon-separated number):
/// - a clock with seconds: <c>00:12:44</c>, <c>0:04:12</c>, <c>10:15:32.123</c>;
/// - two or more units, largest first: <c>1w2d</c>, <c>3d04h</c>, <c>2y15w</c>, <c>1d02h03m</c>;
/// - Junos years, weeks or days and a clock: <c>3w2d 04:11:22</c>, <c>5d 3:04:11</c>, <c>5w1d 02:03</c>;
/// - two or more spelled-out units: <c>2 weeks, 3 days, 4 hours, 5 minutes</c>,
///   <c>12 day(s), 3 hour(s)</c>, <c>4 hours and 5 minutes</c>;
/// - <c>never</c> after <c>input</c>, <c>output</c>, <c>hang</c> or <c>counters</c>.
///
/// Known gaps: bare-number timers (EIGRP hold, ARP age in minutes, Junos <c>Dead 34</c>, IS-IS
/// holdtime) look like any other number and still show, as do counters; so do timers glued on with a
/// colon (<c>Uptime:00:12:44</c>, syslog's <c>10:15:32.123:</c>), uppercase units (unless Ignore Case
/// is on, which lowercases the line before it's scanned) and three-digit hours or units. Some things
/// that aren't timers match: a large community with AS 1 (<c>1:10:20</c>) and times of day with
/// seconds (<c>show clock</c>). Times without seconds (<c>08:00 to 17:00</c>) don't.
///
/// Non-ASCII is never part of a timer and never blocks one.
/// </summary>
internal static class Timers
{
    /// <summary>
    /// What a timer is replaced with for comparison. A file with this private-use character in it
    /// would compare equal to a timer there, which is harmless.
    /// </summary>
    public const char Sentinel = '\uE000';

    /// <summary>The timers in a line, as sorted, disjoint UTF-16 ranges.</summary>
    public static List<IntRange> Ranges(ReadOnlySpan<char> line) => new TimerScanner(line).Ranges();

    /// <summary>The line with each timer replaced by <see cref="Sentinel"/>; the line itself if it has none.</summary>
    public static string Masked(string line)
    {
        var found = Ranges(line);
        if (found.Count == 0) return line;
        var result = new StringBuilder(line.Length);
        int copied = 0;
        foreach (var range in found)
        {
            result.Append(line, copied, range.Start - copied).Append(Sentinel);
            copied = range.End;
        }
        return result.Append(line, copied, line.Length - copied).ToString();
    }
}

internal readonly ref struct TimerScanner(ReadOnlySpan<char> line)
{
    private static readonly string[] UnitWords = ["year", "week", "day", "hour", "minute", "second"];
    private static readonly string[] Separators = [", and ", ", ", " and "];
    private static readonly List<IntRange> None = [];

    private readonly ReadOnlySpan<char> _line = line;

    public List<IntRange> Ranges()
    {
        List<IntRange>? found = null;
        int k = 0;
        while (k < _line.Length)
        {
            char c = _line[k];
            if ((IsDigit(c) || c == 'n') && Timer(k) is int end)
            {
                (found ??= []).Add(new(k, end));
                k = end;
            }
            else if (IsWord(c))
            {
                // Only the first character of a word can start a timer.
                do k++; while (k < _line.Length && IsWord(_line[k]));
            }
            else k++;
        }
        return found ?? None;
    }

    /// <summary>The character at <paramref name="k"/>, or NUL outside the line.</summary>
    private char At(int k) => (uint)k < (uint)_line.Length ? _line[k] : '\0';

    private static bool IsDigit(char c) => char.IsAsciiDigit(c);
    private static bool IsLetter(char c) => char.IsAsciiLetter(c);
    private static bool IsWord(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    /// <summary>Not inside a word or a dotted or colon-separated number.</summary>
    private bool StartsHere(int k)
    {
        char c = At(k - 1);
        return !(IsWord(c) || c is '.' or ':');
    }

    /// <summary>Not followed by more of a word, a number or a path.</summary>
    private bool EndsHere(int e)
    {
        char c = At(e);
        return !(IsWord(c) || c is '.' or ':' or '/');
    }

    /// <summary>The end of a run of 1 to <paramref name="max"/> digits, if it isn't longer.</summary>
    private int? Digits(int k, int max)
    {
        int j = k;
        while (IsDigit(At(j))) j++;
        return j > k && j - k <= max ? j : null;
    }

    /// <summary>The end of two digits from 00 to 59, alone.</summary>
    private int? Sixty(int k) =>
        IsDigit(At(k)) && At(k) <= '5' && IsDigit(At(k + 1)) && !IsDigit(At(k + 2)) ? k + 2 : null;

    private bool Matches(string word, int k) => k <= _line.Length && _line[k..].StartsWith(word, StringComparison.Ordinal);

    private int? Timer(int k)
    {
        if (At(k) == 'n') return Never(k);
        if (!StartsHere(k) || Digits(k, 4) is not int d) return null;
        // What follows the first number tells the shapes apart.
        switch (At(d))
        {
            case ':': return Hms(k);
            case ' ': return Spelled(k);
            default:
                if (Units(k) is not { } run) return null;
                if (UnitsAndClock(run) is int end) return end;
                return run.Count >= 2 && EndsHere(run.End) ? run.End : null;
        }
    }

    /// <summary><c>h:mm</c> or <c>hh:mm:ss</c>, with a fraction of a second after the seconds.</summary>
    private int? Clock(int k, bool needSeconds)
    {
        if (Digits(k, 2) is not int h || At(h) != ':' || Sixty(h + 1) is not int m) return null;
        if (At(m) != ':' || Sixty(m + 1) is not int s) return needSeconds ? null : m;
        if (At(s) == '.' && Digits(s + 1, 6) is int fraction) return fraction;
        return s;
    }

    private int? Hms(int k) => Clock(k, needSeconds: true) is int e && EndsHere(e) ? e : null;

    /// <summary>
    /// Digits and unit letters, largest unit first (<c>1w2d</c>), with how many units and the rank of
    /// the last: y 0, w 1, d 2, h 3, m 4, s 5.
    /// </summary>
    private (int End, int Count, int Last)? Units(int k)
    {
        int j = k, count = 0, last = -1;
        while (IsDigit(At(j)))
        {
            if (Digits(j, 2) is not int d) return null;
            int rank = "ywdhms".IndexOf(At(d));
            if (rank <= last) return null;
            last = rank;
            count++;
            j = d + 1;
        }
        return count > 0 ? (j, count, last) : null;
    }

    /// <summary>Junos: years, weeks or days, then a clock (<c>3w2d 04:11:22</c>).</summary>
    private int? UnitsAndClock((int End, int Count, int Last) run)
    {
        if (run.Last > 2 || At(run.End) != ' ') return null;
        int j = run.End;
        while (At(j) == ' ') j++;
        return IsDigit(At(j)) && Clock(j, needSeconds: false) is int e && EndsHere(e) ? e : null;
    }

    /// <summary>One spelled-out unit (<c>3 days</c>, <c>3 day(s)</c>), with its rank.</summary>
    private (int End, int Rank)? Term(int k)
    {
        if (Digits(k, 4) is not int d || At(d) != ' ') return null;
        for (int rank = 0; rank < UnitWords.Length; rank++)
        {
            if (!Matches(UnitWords[rank], d + 1)) continue;
            int e = d + 1 + UnitWords[rank].Length;
            if (At(e) == 's') e++;
            else if (Matches("(s)", e)) e += 3;
            return IsLetter(At(e)) ? null : (e, rank);
        }
        return null;
    }

    /// <summary>Two or more spelled-out units, largest first (<c>2 weeks, 3 days and 4 hours</c>).</summary>
    private int? Spelled(int k)
    {
        if (Term(k) is not { } term) return null;
        int count = 1;
        while (true)
        {
            int start = -1;
            foreach (var separator in Separators)
            {
                if (!Matches(separator, term.End) || !IsDigit(At(term.End + separator.Length))) continue;
                start = term.End + separator.Length;
                break;
            }
            if (start < 0 || Term(start) is not { } next || next.Rank <= term.Rank) break;
            term = next;
            count++;
        }
        return count >= 2 && !IsWord(At(term.End)) ? term.End : null;
    }

    /// <summary><c>never</c> in place of a time, after <c>input</c>, <c>output</c>, <c>hang</c> or <c>counters</c>.</summary>
    private int? Never(int k)
    {
        if (At(k - 1) != ' ' || !Matches("never", k) || IsWord(At(k + 5))) return null;
        int w = k - 1;
        while (IsLetter(At(w - 1))) w--;
        if (w >= k - 1 || IsWord(At(w - 1))) return null;
        return _line[w..(k - 1)] is "input" or "output" or "hang" or "counters" ? k + 5 : null;
    }
}
