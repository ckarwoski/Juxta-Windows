namespace Juxta.Core;

/// <summary>
/// Geometry of the change map's track: the view's height less an inset at each end, with markers placed
/// by row and a knob showing the viewport. Device-independent pixels, y down.
/// </summary>
public readonly record struct ChangeMapTrack(double Height, double Top, double Bottom)
{
    public double Length => Math.Max(1, Height - Top - Bottom);

    /// <summary>
    /// The bottom inset that keeps a marker whose right edge is <paramref name="edge"/> in from the view's
    /// right clear of a rounded window corner (1 to spare), rounded up to whole <paramref name="pixel"/>s;
    /// at least <paramref name="minimum"/>.
    /// </summary>
    public static double BottomInset(double cornerRadius, double edge = 3, double pixel = 1, double minimum = 4)
    {
        if (cornerRadius <= edge) return minimum;
        double d = cornerRadius - edge;
        double clearance = cornerRadius - Math.Sqrt(cornerRadius * cornerRadius - d * d) + 1;
        return Math.Max(minimum, Math.Ceiling(clearance / pixel) * pixel);
    }

    /// <summary>A marker for rows of <paramref name="rowCount"/>, at least 2 tall and kept inside the track.</summary>
    public (double Y, double Height) Marker(IntRange rows, int rowCount)
    {
        double scale = Length / Math.Max(1, rowCount);
        double h = Math.Max(2, rows.Length * scale);
        return (Math.Min(Top + rows.Start * scale, Top + Length - h), h);
    }

    /// <summary>The knob for a viewport given as fractions of the document; at least 16 tall.</summary>
    public (double Y, double Height) Knob(double top, double height)
    {
        double h = Math.Max(16, height * Length);
        return (Top + top * (Length - h) / Math.Max(0.0001, 1 - height), h);
    }

    /// <summary>
    /// How far down the document (0 to 1) a knob whose top is at <paramref name="knobY"/> is, or null when
    /// it fills the track.
    /// </summary>
    public double? Fraction(double knobY, double knobHeight)
    {
        double travel = Length - knobHeight;
        return travel > 0 ? Math.Clamp((knobY - Top) / travel, 0, 1) : null;
    }
}

/// <summary>
/// Finds the place in a line under the mouse, for selecting text. The pane lays a row out and asks
/// DirectWrite where a point falls; these are the parts that don't need it.
/// </summary>
public static class HitTest
{
    public enum Rounding
    {
        /// <summary>
        /// The boundary between characters nearest the point, where a click or drag puts an end of the
        /// selection.
        /// </summary>
        NearestEdge,
        /// <summary>The start of the character the point is over, whose word a double-click selects.</summary>
        CharacterUnder,
    }

    /// <summary>
    /// The offset at <paramref name="x"/>, measured from where the text starts, in a line of
    /// <paramref name="length"/> printable ASCII characters, each one <paramref name="charWidth"/> wide.
    /// Clamped to the line, so a point left of the text is offset 0 and one past its end is the end.
    /// </summary>
    public static int OffsetAt(double x, double charWidth, int length, Rounding rounding)
    {
        if (charWidth <= 0) return 0;
        double columns = x / charWidth;
        double offset = rounding == Rounding.NearestEdge
            ? Math.Round(columns, MidpointRounding.AwayFromZero) : Math.Floor(columns);
        return double.IsFinite(offset) ? (int)Math.Clamp(offset, 0, length) : 0;
    }

    /// <summary>
    /// The line offset for <paramref name="index"/> in the layout's display string. Inside a badge,
    /// NearestEdge goes to the nearer side of the character it stands for, and CharacterUnder to its
    /// start, since the badge is that character.
    /// </summary>
    public static int SourceOffset(int index, Invisibles.Layout layout, Rounding rounding)
    {
        int offset = layout.SourceOffset(index);
        // Rounded up to the end of a badged character: step back onto it. Badged characters are all one
        // UTF-16 unit.
        return rounding == Rounding.CharacterUnder && offset > 0 && layout.DisplayOffset(offset) > index
            ? offset - 1 : offset;
    }
}

/// <summary>
/// Where to scroll horizontally so a change inside a long line can be seen: panes don't wrap, so a change
/// far along a line is otherwise off screen.
/// </summary>
public static class HorizontalReveal
{
    /// <summary>
    /// The columns UTF-16 <paramref name="offsets"/> (ascending) are drawn at on a changed row: tabs
    /// advance to the next multiple of four and badged characters take their label's width, as when drawn.
    /// Other characters count one column per UTF-16 unit, which is exact for the ASCII long lines this
    /// matters most for.
    /// </summary>
    public static int[] Columns(int[] offsets, string line)
    {
        var result = new int[offsets.Length];
        int next = 0, column = 0;
        for (int offset = 0; offset < line.Length && next < offsets.Length; offset++)
        {
            while (next < offsets.Length && offsets[next] <= offset) result[next++] = column;
            char c = line[offset];
            column = c == '\t' ? (column / 4 + 1) * 4 : column + (Invisibles.BadgeLabel(c)?.Length ?? 1);
        }
        while (next < offsets.Length) result[next++] = column;
        return result;
    }

    /// <summary>
    /// The scroll x that shows the span with some context to its left, or null when it is already in view,
    /// so a change on screen never moves.
    /// </summary>
    public static double? ScrollX(double spanStart, double spanEnd, double visibleStart, double visibleEnd,
        double charWidth)
    {
        if (visibleStart <= spanStart && spanEnd <= visibleEnd) return null;
        // Room left of a revealed change, enough to read the token before it.
        double margin = Math.Min((visibleEnd - visibleStart) / 3, charWidth * 16);
        return Math.Max(0, spanStart - margin);
    }
}
