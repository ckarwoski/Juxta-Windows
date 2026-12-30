using System.Diagnostics;
using System.Text;

namespace Juxta.Core;

public static class Comparator
{
    public static DiffResult Compare(string[] left, string[] right, DiffOptions? options = null, double timeLimit = 5) =>
        Compare(left, right, options, timeLimit, CancellationToken.None)!;

    /// <summary>
    /// Like the other overload, but returns null, soon after <paramref name="cancellation"/> is cancelled,
    /// instead of a result: what was found by then is incomplete and must not be shown.
    /// </summary>
    public static DiffResult? Compare(
        string[] left, string[] right, DiffOptions? options, double timeLimit, CancellationToken cancellation)
    {
        options ??= DiffOptions.Default;
        var budget = new PairingBudget(Deadline.After(timeLimit), cancellation);
        var (a, b) = Intern(left, right, options);
        if (cancellation.IsCancellationRequested) return null;
        var (aligned, timedOut) = SequenceDiff.Align(a, b, patience: true, timeLimit, cancellation);
        if (cancellation.IsCancellationRequested) return null;
        var matches = Slider.Slide(aligned, a, b, left, right);

        var rows = new List<DiffRow>(Math.Max(left.Length, right.Length));
        int i = 0, j = 0;
        for (int k = 0; k <= matches.Count; k++)
        {
            var match = k < matches.Count ? matches[k] : new Match(left.Length, right.Length);
            if (match.A > i || match.B > j)
                AppendHunk(rows, left, right, new(i, match.A), new(j, match.B), options, budget);
            if (match.A < left.Length) rows.Add(new(match.A, match.B, RowKind.Same));
            i = match.A + 1;
            j = match.B + 1;
        }
        return cancellation.IsCancellationRequested ? null : Finish(rows, timedOut || budget.CutShort);
    }

    /// <summary>Rows for showing a single document before the other side has been loaded.</summary>
    public static DiffResult Passthrough(int leftCount, int rightCount)
    {
        var rows = new DiffRow[Math.Max(leftCount, rightCount)];
        for (int k = 0; k < rows.Length; k++)
            rows[k] = new(k < leftCount ? k : -1, k < rightCount ? k : -1, RowKind.Same);
        return new(rows, []);
    }

    /// <summary>
    /// Highlights whole tokens: runs between whitespace and <c>. / : , - [ ] ( )</c>, which are tokens of
    /// their own. Lines of the same shape (show output) are compared token by token; others are matched by
    /// content with a token-level LCS. <paramref name="options"/> hides the differences the comparison
    /// ignores.
    /// </summary>
    public static InlineChanges? GetInlineChanges(string left, string right, DiffOptions? options = null)
    {
        options ??= DiffOptions.Default;
        if (left.Length == 0 || right.Length == 0) return null;
        var ta = Tokens(left, options);
        var tb = Tokens(right, options);
        var litA = new bool[ta.Count];
        var litB = new bool[tb.Count];
        Array.Fill(litA, true);
        Array.Fill(litB, true);
        string Key(string line, Token token)
        {
            var text = line[token.Start..token.End];
            return options.IgnoreCase ? Text.Lowercased(text) : text;
        }
        bool SameText(Token x, Token y) =>
            left.AsSpan(x.Start, x.End - x.Start).SequenceEqual(right.AsSpan(y.Start, y.End - y.Start))
            || (options.IgnoreCase && Key(left, x) == Key(right, y));

        if (SameShape(ta, tb))
        {
            for (int k = 0; k < ta.Count; k++)
                litA[k] = litB[k] = !(ta[k].IsTimer && tb[k].IsTimer) && !SameText(ta[k], tb[k]);
        }
        else
        {
            // Positional comparison is linear; only the LCS needs a size cap.
            if (ta.Count + tb.Count > 20_000) return null;
            var table = new Dictionary<string, int>(ta.Count + tb.Count, StringComparer.Ordinal);
            int[] Ids(string line, List<Token> tokens)
            {
                var ids = new int[tokens.Count];
                for (int k = 0; k < ids.Length; k++)
                {
                    var token = tokens[k];
                    // Timers all match each other, as runs of plain spaces do.
                    if (token.IsTimer) { ids[k] = -2; continue; }
                    // Runs of plain spaces all match, whatever their width: realigned columns could
                    // otherwise outbid an unchanged word (`connected  10` vs `notconnect 10   `) and get
                    // it highlighted. Other runs match by the characters in them, so a tab or no-break
                    // space still shows.
                    if (token.IsSpace && !line.AsSpan(token.Start, token.End - token.Start).ContainsAnyExcept(' '))
                    {
                        ids[k] = -1;
                        continue;
                    }
                    var key = token.IsSpace ? CollapseRepeats(line, token) : Key(line, token);
                    if (!table.TryGetValue(key, out ids[k])) table[key] = ids[k] = table.Count;
                }
                return ids;
            }
            foreach (var match in SequenceDiff.Matches(Ids(left, ta), Ids(right, tb), patience: false, timeLimit: 0.05))
            {
                litA[match.A] = false;
                litB[match.B] = false;
            }
        }
        if (options.IgnoreWhitespace)
        {
            for (int k = 0; k < ta.Count; k++) if (ta[k].IsSpace) litA[k] = false;
            for (int k = 0; k < tb.Count; k++) if (tb[k].IsSpace) litB[k] = false;
        }
        var rangesA = HighlightRanges(ta, litA);
        var rangesB = HighlightRanges(tb, litB);
        int changed = Math.Max(rangesA.Sum(range => range.Length), rangesB.Sum(range => range.Length));
        // Lines that are mostly different read better with just the block color.
        if (changed == 0 || changed > 0.7 * Math.Max(left.Length, right.Length)) return null;
        return new(rangesA, rangesB);
    }

    // Tokens

    /// <param name="Punctuation">The character, for a punctuation token; NUL otherwise.</param>
    /// <param name="IsTimer">A whole timer, as one word, when ignoring timers.</param>
    private readonly record struct Token(
        int Start, int End, bool IsWord = false, bool IsSpace = false, char Punctuation = '\0', bool IsTimer = false);

    /// <summary>Tabs and spaces, including the no-break and other unusual spaces that look like one.</summary>
    private static bool IsSpace(char c) => c is ' ' or '\t' || (c >= 0xA0 && Invisibles.IsUnusualSpace(c));

    /// <summary>
    /// Which UTF-16 units of a line are whitespace between tokens. Ignoring whitespace, that is everything
    /// <see cref="Normalize"/> collapses: by character, as it splits, and including form feeds and line
    /// separators, which <see cref="IsSpace"/> doesn't.
    /// </summary>
    private static bool[] Whitespace(string line, DiffOptions options)
    {
        var result = new bool[line.Length];
        if (!options.IgnoreWhitespace)
        {
            for (int k = 0; k < result.Length; k++) result[k] = IsSpace(line[k]);
            return result;
        }
        bool simple = Text.IsSimple(line);
        for (int k = 0; k < line.Length;)
        {
            int length = simple ? 1 : Text.CharacterLength(line, k);
            Array.Fill(result, char.IsWhiteSpace(line[k]), k, length);
            k += length;
        }
        return result;
    }

    private static bool IsPunctuation(char c) => c is '.' or '/' or ':' or ',' or '-' or '[' or ']' or '(' or ')';

    /// <summary>
    /// A character that draws nothing (a control or zero-width character). Each is a one-character word,
    /// so a stray one is highlighted alone rather than with the word it's in, and never trimmed off a
    /// highlight as a separator would be.
    /// </summary>
    private static bool IsInvisible(char c) => (c < 0x20 || c >= 0x7F) && Invisibles.IsBadged(c);

    /// <summary>A whitespace run with repeats dropped: runs that differ only in width compare equal.</summary>
    private static string CollapseRepeats(string line, Token run)
    {
        var result = new StringBuilder();
        for (int k = run.Start; k < run.End; k++)
            if (result.Length == 0 || result[^1] != line[k]) result.Append(line[k]);
        return result.ToString();
    }

    /// <summary>
    /// Words and whitespace runs, with each punctuation or invisible character a token of its own, and each
    /// timer a single word.
    /// </summary>
    private static List<Token> Tokens(string line, DiffOptions options)
    {
        var spaces = Whitespace(line, options);
        var timers = FindTimers(line, options);
        var list = new List<Token>();
        int k = 0, next = 0;
        while (k < line.Length)
        {
            int start = k;
            if (next < timers.Count && k == timers[next].Start)
            {
                k = timers[next++].End;
                list.Add(new(start, k, IsWord: true, IsTimer: true));
            }
            else if (IsPunctuation(line[k]))
            {
                k++;
                list.Add(new(start, k, Punctuation: line[start]));
            }
            else if (spaces[k])
            {
                while (k < line.Length && spaces[k]) k++;
                list.Add(new(start, k, IsSpace: true));
            }
            else if (IsInvisible(line[k]))
            {
                k++;
                list.Add(new(start, k, IsWord: true));
            }
            else
            {
                // Timers start at a digit or the `n` of `never`, so only a word can run into one.
                int stop = next < timers.Count ? timers[next].Start : line.Length;
                while (k < line.Length && k != stop && !spaces[k] && !IsPunctuation(line[k]) && !IsInvisible(line[k])) k++;
                list.Add(new(start, k, IsWord: true));
            }
        }
        return list;
    }

    /// <summary>
    /// Same token count with the same punctuation in the same places. Whitespace runs may differ in width,
    /// since show output realigns its columns.
    /// </summary>
    private static bool SameShape(List<Token> ta, List<Token> tb)
    {
        if (ta.Count != tb.Count) return false;
        for (int k = 0; k < ta.Count; k++)
        {
            if (ta[k].IsWord != tb[k].IsWord || ta[k].IsSpace != tb[k].IsSpace || ta[k].Punctuation != tb[k].Punctuation)
                return false;
        }
        return true;
    }

    /// <summary>
    /// Runs of highlighted tokens, without the separators at their ends unless the run is only separators.
    /// Runs with nothing but separators between them are joined so a changed phrase or address reads as one
    /// highlight, then split at any bracket left unpaired so a highlight never opens a bracket it doesn't
    /// close.
    /// </summary>
    private static IntRange[] HighlightRanges(List<Token> list, bool[] lit)
    {
        IntRange? Trimmed(int start, int end)
        {
            while (start < end && !list[start].IsWord) start++;
            while (end > start && !list[end - 1].IsWord) end--;
            return start < end ? new IntRange(start, end) : null;
        }
        var runs = new List<(IntRange Range, bool HasWord)>();
        for (int k = 0; k < list.Count;)
        {
            if (!lit[k]) { k++; continue; }
            int start = k;
            while (k < list.Count && lit[k]) k++;
            // A run of separators alone is a change of its own, never joined.
            if (Trimmed(start, k) is not { } run) runs.Add((new(start, k), false));
            else if (runs.Count > 0 && runs[^1].HasWord && Trimmed(runs[^1].Range.End, run.Start) is null)
                runs[^1] = (new(runs[^1].Range.Start, run.End), true);
            else runs.Add((run, true));
        }
        var result = new List<IntRange>(runs.Count);
        void Add(IntRange tokens) => result.Add(new(list[tokens.Start].Start, list[tokens.End - 1].End));
        foreach (var (run, hasWord) in runs)
        {
            var unpaired = hasWord ? UnpairedBrackets(list, run) : [];
            if (unpaired.Count == 0) { Add(run); continue; }
            unpaired.Add(run.End);
            int lo = run.Start;
            foreach (int cut in unpaired)
            {
                if (Trimmed(lo, cut) is { } piece) Add(piece);
                lo = cut + 1;
            }
        }
        return result.ToArray();
    }

    /// <summary>Token indices of the brackets in <paramref name="run"/> that have no partner inside it.</summary>
    private static List<int> UnpairedBrackets(List<Token> list, IntRange run)
    {
        var opened = new List<int>();
        var unpaired = new List<int>();
        for (int k = run.Start; k < run.End; k++)
        {
            char c = list[k].Punctuation;
            if (c is '(' or '[') opened.Add(k);
            else if (c is ')' or ']')
            {
                if (opened.Count > 0 && list[opened[^1]].Punctuation == (c == ')' ? '(' : '[')) opened.RemoveAt(opened.Count - 1);
                else unpaired.Add(k);
            }
        }
        unpaired.AddRange(opened);
        unpaired.Sort();
        return unpaired;
    }

    // Normalizing

    /// <summary>
    /// The text lines are compared by. Timers are masked last, so lines the other options make equal stay
    /// equal: the scanner only knows lowercase units and single spaces.
    /// </summary>
    private static string Normalize(string line, DiffOptions options)
    {
        if (options.IgnoreWhitespace) line = Text.CollapseWhitespace(line);
        if (options.IgnoreCase) line = Text.Lowercased(line);
        return options.IgnoreTimers ? Timers.Masked(line) : line;
    }

    /// <summary>
    /// The timers <see cref="Normalize"/> masks, as UTF-16 ranges of the line itself. They are found in the
    /// text with whitespace collapsed and case folded, as the options say, and mapped back, so a highlight
    /// agrees with whether the lines compare equal.
    /// </summary>
    private static List<IntRange> FindTimers(string line, DiffOptions options)
    {
        if (!options.IgnoreTimers) return [];
        if (!options.IgnoreWhitespace && !options.IgnoreCase) return Timers.Ranges(line);
        var units = new StringBuilder(line.Length);
        // Where in the line each unit came from.
        var sources = new List<IntRange>(line.Length);
        bool simple = Text.IsSimple(line);
        IntRange? space = null;
        for (int offset = 0; offset < line.Length;)
        {
            // By character, as `Normalize` splits.
            int end = offset + (simple ? 1 : Text.CharacterLength(line, offset));
            if (options.IgnoreWhitespace && char.IsWhiteSpace(line[offset]))
            {
                space = new(space?.Start ?? offset, end);
                offset = end;
                continue;
            }
            if (space is { } run && units.Length > 0)
            {
                units.Append(' ');
                sources.Add(run);
            }
            space = null;
            while (offset < end)
            {
                int width = char.IsHighSurrogate(line[offset]) && offset + 1 < end ? 2 : 1;
                var source = new IntRange(offset, offset + width);
                // Lowercasing can change a character's length.
                var scalar = line.Substring(offset, width);
                if (options.IgnoreCase) scalar = Text.Lowercased(scalar);
                units.Append(scalar);
                for (int k = 0; k < scalar.Length; k++) sources.Add(source);
                offset = source.End;
            }
        }
        return Timers.Ranges(units.ToString())
            .ConvertAll(range => new IntRange(sources[range.Start].Start, sources[range.End - 1].End));
    }

    /// <summary>
    /// Numbers the lines so that equal ones get equal numbers. Ordinal, so canonically equivalent text
    /// (precomposed é, and e with a combining accent) still differs, as it does in the files.
    /// </summary>
    private static (int[] Left, int[] Right) Intern(string[] left, string[] right, DiffOptions options)
    {
        var table = new Dictionary<string, int>(left.Length + right.Length, StringComparer.Ordinal);
        int[] Ids(string[] lines)
        {
            var ids = new int[lines.Length];
            for (int k = 0; k < ids.Length; k++)
            {
                var key = options.IgnoresAny ? Normalize(lines[k], options) : lines[k];
                if (!table.TryGetValue(key, out ids[k])) table[key] = ids[k] = table.Count;
            }
            return ids;
        }
        return (Ids(left), Ids(right));
    }

    // Pairing

    /// <summary>
    /// Pairing shares the comparison's time limit, and gives up on regions too big to pair in reasonable
    /// time and memory.
    /// </summary>
    private sealed class PairingBudget(long deadline, CancellationToken cancellation)
    {
        /// <summary>Some region was left unpaired, or only partly paired, for lack of budget.</summary>
        public bool CutShort { get; set; }

        public bool IsCancelled => cancellation.IsCancellationRequested;

        /// <summary>
        /// Not true just because <see cref="CutShort"/> is: one region too big to pair says nothing about
        /// the time left for the others.
        /// </summary>
        public bool Expired()
        {
            if (Stopwatch.GetTimestamp() <= deadline && !IsCancelled) return false;
            CutShort = true;
            return true;
        }
    }

    /// <summary>
    /// Lays out one region of differing lines. Similar lines are paired up so they sit side by side (and get
    /// inline highlights); the rest become pure deletions and insertions, since a changed row claims the two
    /// lines are versions of each other.
    /// </summary>
    private static void AppendHunk(List<DiffRow> rows, string[] left, string[] right, IntRange a, IntRange b,
        DiffOptions options, PairingBudget budget)
    {
        int i = a.Start, j = b.Start;
        var pairs = SimilarPairs(left, right, a, b, options, budget);
        pairs.Add(new(a.End, b.End));
        foreach (var (pi, pj) in pairs)
        {
            for (; i < pi; i++) rows.Add(new(i, -1, RowKind.Deleted));
            for (; j < pj; j++) rows.Add(new(-1, j, RowKind.Inserted));
            if (pi < a.End) rows.Add(new(pi, pj, RowKind.Changed));
            i = pi + 1;
            j = pj + 1;
        }
    }

    /// <summary>
    /// Lines are similar enough to pair when the Dice coefficient of their character bigrams reaches this...
    /// </summary>
    private const float SimilarityThreshold = 0.5f;
    /// <summary>...or this, when they start with the same word.</summary>
    private const float SameWordThreshold = 0.35f;

    /// <summary>Regions (or gaps between anchors) up to this many line pairs are aligned exactly.</summary>
    private const int ExactPairingLimit = 40_000;
    /// <summary>Most line pairs the banded alignment of one gap may compare (about 5 bytes each).</summary>
    private const int PairingCellLimit = 4_000_000;
    /// <summary>
    /// The band is never narrower than 32 columns, so a very long gap can go over
    /// <see cref="PairingCellLimit"/>; one that would go over this (about 160 MB) isn't paired.
    /// </summary>
    private const int PairingMemoryLimit = 32_000_000;
    /// <summary>
    /// Regions with more text than this (both sides, in UTF-8) aren't paired: bigrams take 4 bytes per
    /// character, and comparing long lines is slow.
    /// </summary>
    private const long PairingByteLimit = 16 << 20;

    /// <summary>What pairing compares: a line's sorted character bigrams and its first word.</summary>
    private readonly record struct Signature(uint[] Grams, ulong Head);

    private static Signature Sign(string line, DiffOptions options) =>
        new(Bigrams(line, options), LeadingWords(line, 1, options));

    /// <summary>
    /// How alike two lines are (Dice over bigrams), or 0 if too different to pair. A short edit to a
    /// keyword's value (<c> mtu 9000</c> to <c> mtu 1514</c>) changes most of the line's bigrams, so lines
    /// that start with the same word need a lower score. The word alone isn't enough: <c>ip</c>, <c>set</c>
    /// and <c>interface</c> start unrelated lines.
    /// </summary>
    private static float Similarity(in Signature x, in Signature y)
    {
        float s = Dice(x.Grams, y.Grams);
        return s >= SimilarityThreshold || (s >= SameWordThreshold && x.Head == y.Head) ? s : 0;
    }

    /// <summary>
    /// Similar lines to pair, increasing on both sides. Small regions get a DP that maximizes total
    /// similarity. That's O(n·m), so in bigger ones lines whose key (first two words) occurs once on each
    /// side are paired first, patience-style, and only the gaps between them get the DP, banded if still
    /// big. The two sides of a changed block are nearly always in the same order (route tables, show
    /// output), so this finds the same pairs without positional drift.
    /// </summary>
    private static List<Match> SimilarPairs(string[] left, string[] right, IntRange a, IntRange b,
        DiffOptions options, PairingBudget budget)
    {
        if (a.IsEmpty || b.IsEmpty) return [];
        long bytes = 0;
        for (int k = a.Start; k < a.End; k++) bytes += Encoding.UTF8.GetByteCount(left[k]);
        for (int k = b.Start; k < b.End; k++) bytes += Encoding.UTF8.GetByteCount(right[k]);
        if (bytes > PairingByteLimit || budget.IsCancelled)
        {
            budget.CutShort = true;
            return [];
        }
        // The common case (one line edited) is cheap, so it's paired even past the deadline, without the
        // DP's setup.
        if (a.Length == 1 && b.Length == 1)
            return Similarity(Sign(left[a.Start], options), Sign(right[b.Start], options)) > 0 ? [new(a.Start, b.Start)] : [];
        if (budget.Expired()) return [];
        var sigA = new Signature[a.Length];
        var sigB = new Signature[b.Length];
        for (int k = 0; k < sigA.Length; k++) sigA[k] = Sign(left[a.Start + k], options);
        for (int k = 0; k < sigB.Length; k++) sigB[k] = Sign(right[b.Start + k], options);
        var anchors = (long)a.Length * b.Length <= ExactPairingLimit
            ? [] : KeyAnchors(left.AsSpan(a.Start, a.Length), right.AsSpan(b.Start, b.Length), sigA, sigB, options);
        // Indices are relative to the region until the end.
        anchors.Add(new(a.Length, b.Length));
        var pairs = new List<Match>();
        int i = 0, j = 0;
        foreach (var anchor in anchors)
        {
            AlignPairs(pairs, sigA, sigB, new(i, anchor.A), new(j, anchor.B), budget);
            if (anchor.A < a.Length) pairs.Add(anchor);
            i = anchor.A + 1;
            j = anchor.B + 1;
        }
        return pairs.ConvertAll(pair => new Match(a.Start + pair.A, b.Start + pair.B));
    }

    /// <summary>
    /// Similar pairs whose key is unique on both sides, as the longest run increasing on both sides (like
    /// patience diff's unique-line anchors).
    /// </summary>
    private static List<Match> KeyAnchors(ReadOnlySpan<string> left, ReadOnlySpan<string> right,
        Signature[] sigA, Signature[] sigB, DiffOptions options)
    {
        var keysA = new ulong[left.Length];
        var table = new Dictionary<ulong, (int CountA, int CountB, int IndexB)>(left.Length);
        for (int i = 0; i < left.Length; i++)
        {
            keysA[i] = LeadingWords(left[i], 2, options);
            var seen = table.GetValueOrDefault(keysA[i]);
            table[keysA[i]] = seen with { CountA = seen.CountA + 1 };
        }
        for (int j = 0; j < right.Length; j++)
        {
            ulong key = LeadingWords(right[j], 2, options);
            if (table.TryGetValue(key, out var seen)) table[key] = (seen.CountA, seen.CountB + 1, j);
        }
        var candidates = new List<Match>();
        for (int i = 0; i < keysA.Length; i++)
        {
            var seen = table[keysA[i]];
            if (seen.CountA == 1 && seen.CountB == 1 && Similarity(sigA[i], sigB[seen.IndexB]) > 0)
                candidates.Add(new(i, seen.IndexB));
        }
        return SequenceDiff.LongestIncreasingRun(candidates);
    }

    /// <summary>
    /// A hash (64-bit FNV-1a) of a line's first <paramref name="count"/> words, skipping a leading sequence
    /// number. They usually name what the line describes (a route's prefix, an ACL entry's action), so they
    /// survive edits to the rest of the line and to ACL sequence numbers.
    /// </summary>
    private static ulong LeadingWords(string line, int count, DiffOptions options)
    {
        var text = Normalize(line, options);
        ulong hash = 14_695_981_039_346_656_037;
        void Mix(char c) => hash = (hash ^ c) * 1_099_511_628_211;
        int words = 0, k = 0;
        bool first = true;
        while (words < count)
        {
            while (k < text.Length && text[k] is ' ' or '\t') k++;
            int start = k;
            while (k < text.Length && text[k] is not (' ' or '\t')) k++;
            if (start == k) break;
            var word = text.AsSpan(start, k - start);
            bool sequenceNumber = first && !word.ContainsAnyExceptInRange('0', '9');
            first = false;
            if (sequenceNumber) continue;
            foreach (char c in word) Mix(c);
            Mix(' ');
            words++;
        }
        return hash;
    }

    /// <summary>
    /// Adds the similar pairs maximizing total similarity within <paramref name="ra"/> ×
    /// <paramref name="rb"/>. A big gap is only searched within a band around its diagonal, so lines far out
    /// of step stay unpaired rather than the cost growing as n·m. Past the deadline, the gap is left unpaired.
    /// </summary>
    private static void AlignPairs(List<Match> pairs, Signature[] sigA, Signature[] sigB, IntRange ra, IntRange rb,
        PairingBudget budget)
    {
        int n = ra.Length, m = rb.Length;
        if (n == 0 || m == 0) return;
        // Wide enough for the gap's imbalance (lines inserted at one end of a block whose keys repeat) plus
        // some drift, within PairingCellLimit.
        int reach = (long)n * m <= ExactPairingLimit ? m
            : Math.Max(16, Math.Min(Math.Max(Math.Abs(n - m) + 16, ExactPairingLimit / n), PairingCellLimit / (2 * n)));
        if ((long)n * Math.Min(m, 2L * reach + 1) > PairingMemoryLimit)
        {
            budget.CutShort = true;
            return;
        }
        // Row i (1...n) holds columns lo[i]...hi[i] around the diagonal. Both bounds never decrease, and the
        // last row ends at m.
        var lo = new int[n + 1];
        var hi = new int[n + 1];
        var offset = new int[n + 2];
        for (int i = 1; i <= n; i++)
        {
            int center = (int)((long)i * m / n);
            lo[i] = Math.Max(1, center - reach);
            hi[i] = Math.Min(m, center + reach);
            offset[i + 1] = offset[i] + hi[i] - lo[i] + 1;
        }
        const byte moveLeft = 1, movePair = 2; // 0 is up
        var score = new float[offset[n + 1]];
        var move = new byte[offset[n + 1]];
        float Value(int i, int j)
        {
            if (i == 0 || j == 0) return 0;
            // Columns past the band can only be left unpaired.
            if (j > hi[i]) return score[offset[i] + hi[i] - lo[i]];
            if (j < lo[i]) return float.NegativeInfinity;
            return score[offset[i] + j - lo[i]];
        }
        for (int i = 1; i <= n; i++)
        {
            if ((i & 63) == 0 && budget.Expired()) return;
            ref readonly var signature = ref sigA[ra.Start + i - 1];
            for (int j = lo[i]; j <= hi[i]; j++)
            {
                int cell = offset[i] + j - lo[i];
                float best = Value(i - 1, j), leftValue = Value(i, j - 1);
                if (leftValue > best)
                {
                    best = leftValue;
                    move[cell] = moveLeft;
                }
                float s = Similarity(signature, sigB[rb.Start + j - 1]);
                if (s > 0)
                {
                    float paired = Value(i - 1, j - 1) + s;
                    if (paired > best)
                    {
                        best = paired;
                        move[cell] = movePair;
                    }
                }
                score[cell] = best;
            }
        }
        int first = pairs.Count;
        for (int i = n, j = m; i > 0 && j > 0;)
        {
            j = Math.Min(j, hi[i]);
            switch (move[offset[i] + j - lo[i]])
            {
                case movePair:
                    pairs.Add(new(ra.Start + --i, rb.Start + --j));
                    break;
                case moveLeft: j--; break;
                default: i--; break;
            }
        }
        pairs.Reverse(first, pairs.Count - first);
    }

    private static uint[] Bigrams(string line, DiffOptions options)
    {
        var bytes = Encoding.UTF8.GetBytes(Normalize(Text.TrimSpaces(line), options));
        if (bytes.Length < 2) return Array.ConvertAll(bytes, value => (uint)value << 16);
        var grams = new uint[bytes.Length - 1];
        for (int k = 0; k < grams.Length; k++) grams[k] = (uint)bytes[k] << 8 | bytes[k + 1];
        Array.Sort(grams);
        return grams;
    }

    private static float Dice(uint[] x, uint[] y)
    {
        if (x.Length == 0 || y.Length == 0) return x.Length == y.Length ? 1 : 0;
        int i = 0, j = 0, common = 0;
        while (i < x.Length && j < y.Length)
        {
            uint p = x[i], q = y[j];
            if (p == q) common++;
            if (p <= q) i++;
            if (q <= p) j++;
        }
        return (float)(2 * common) / (x.Length + y.Length);
    }

    private static DiffResult Finish(List<DiffRow> rows, bool isApproximate)
    {
        var hunks = new List<IntRange>();
        int start = -1, changed = 0, deleted = 0, inserted = 0;
        for (int k = 0; k < rows.Count; k++)
        {
            switch (rows[k].Kind)
            {
                case RowKind.Same:
                    if (start >= 0) hunks.Add(new(start, k));
                    start = -1;
                    continue;
                case RowKind.Changed: changed++; break;
                case RowKind.Deleted: deleted++; break;
                case RowKind.Inserted: inserted++; break;
            }
            if (start < 0) start = k;
        }
        if (start >= 0) hunks.Add(new(start, rows.Count));
        return new(rows.ToArray(), hunks.ToArray())
        {
            ChangedLines = changed, DeletedLines = deleted, InsertedLines = inserted, IsApproximate = isApproximate,
        };
    }
}
