using Juxta.Core;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Juxta;

/// <summary>
/// The colors the panes draw with, for light, dark or a contrast theme. A contrast theme's own colors are used
/// alone, so there rows are told apart by the signs in the gutter and highlights are outlined.
/// </summary>
internal sealed record Palette
{
    public required Color Background { get; init; }
    public required Color Text { get; init; }
    public required Color Separator { get; init; }
    public required Color Deleted { get; init; }
    public required Color Inserted { get; init; }
    public required Color Changed { get; init; }
    public required Color Highlight { get; init; }
    public required Color DeletedMarker { get; init; }
    public required Color InsertedMarker { get; init; }
    public required Color ChangedMarker { get; init; }
    /// <summary>Marks for invisible characters on changed rows: present but faint.</summary>
    public required Color Invisible { get; init; }
    public required Color BadgeFill { get; init; }
    public required Color TrailingWhitespace { get; init; }
    /// <summary>Clears 4.5:1 on all row backgrounds.</summary>
    public required Color LineNumber { get; init; }
    /// <summary>Format parts that differ between the files.</summary>
    public required Color FormatDiffers { get; init; }
    public required Color Filler { get; init; }
    public required Color FillerHatch { get; init; }
    public required Color Selection { get; init; }
    public required Color UnfocusedSelection { get; init; }
    public required Color SelectedText { get; init; }
    public required Color Accent { get; init; }
    public bool IsHighContrast { get; init; }

    private static readonly UISettings System = new();

    private static Color Rgb(byte r, byte g, byte b) => Color.FromArgb(255, r, g, b);

    private static Color Mix(Color over, Color under, double amount)
    {
        byte Channel(byte a, byte b) => (byte)Math.Round(a * amount + b * (1 - amount));
        return Rgb(Channel(over.R, under.R), Channel(over.G, under.G), Channel(over.B, under.B));
    }

    public static Palette Current(bool dark, bool highContrast) => highContrast ? Contrast() : dark ? Dark() : Light();

    private static Palette Light()
    {
        var accent = System.GetColorValue(UIColorType.Accent);
        var white = Rgb(255, 255, 255);
        return new()
        {
            Background = white, Text = Rgb(27, 27, 27), Separator = Rgb(229, 229, 229),
            Deleted = Rgb(255, 233, 233), Inserted = Rgb(228, 247, 229), Changed = Rgb(230, 239, 255),
            Highlight = Rgb(178, 205, 255),
            DeletedMarker = Rgb(224, 49, 49), InsertedMarker = Rgb(43, 158, 68), ChangedMarker = Rgb(0, 108, 230),
            Invisible = Color.FromArgb(110, 0, 0, 0), BadgeFill = Color.FromArgb(18, 0, 0, 0),
            TrailingWhitespace = Color.FromArgb(56, 255, 158, 26), LineNumber = Rgb(105, 105, 110),
            FormatDiffers = Rgb(168, 78, 0), Filler = Rgb(246, 246, 247), FillerHatch = Rgb(226, 226, 229),
            Selection = Mix(accent, white, 0.35), UnfocusedSelection = Rgb(214, 214, 217), SelectedText = Rgb(27, 27, 27),
            Accent = accent,
        };
    }

    private static Palette Dark()
    {
        var accent = System.GetColorValue(UIColorType.Accent);
        var background = Rgb(30, 30, 30);
        return new()
        {
            Background = background, Text = Rgb(240, 240, 240), Separator = Rgb(56, 56, 58),
            Deleted = Rgb(84, 33, 37), Inserted = Rgb(27, 70, 38), Changed = Rgb(29, 50, 88),
            Highlight = Rgb(50, 92, 170),
            DeletedMarker = Rgb(255, 92, 92), InsertedMarker = Rgb(64, 200, 100), ChangedMarker = Rgb(77, 156, 255),
            Invisible = Color.FromArgb(120, 255, 255, 255), BadgeFill = Color.FromArgb(26, 255, 255, 255),
            TrailingWhitespace = Color.FromArgb(71, 255, 158, 26), LineNumber = Rgb(170, 170, 176),
            FormatDiffers = Rgb(255, 159, 10), Filler = Rgb(36, 36, 38), FillerHatch = Rgb(54, 54, 58),
            Selection = Mix(accent, background, 0.6), UnfocusedSelection = Rgb(72, 72, 76), SelectedText = Rgb(240, 240, 240),
            Accent = System.GetColorValue(UIColorType.AccentLight2),
        };
    }

    private static Palette Contrast()
    {
        var background = System.UIElementColor(UIElementType.Window);
        var text = System.UIElementColor(UIElementType.WindowText);
        var highlight = System.UIElementColor(UIElementType.Highlight);
        var gray = System.UIElementColor(UIElementType.GrayText);
        return new()
        {
            Background = background, Text = text, Separator = text,
            Deleted = background, Inserted = background, Changed = background, Highlight = background,
            DeletedMarker = text, InsertedMarker = text, ChangedMarker = highlight,
            Invisible = gray, BadgeFill = background, TrailingWhitespace = background, LineNumber = text,
            FormatDiffers = System.UIElementColor(UIElementType.Hotlight), Filler = background, FillerHatch = gray,
            Selection = highlight, UnfocusedSelection = highlight, SelectedText = System.UIElementColor(UIElementType.HighlightText),
            Accent = highlight, IsHighContrast = true,
        };
    }

    public Color Row(RowKind kind) => kind switch
    {
        RowKind.Changed => Changed, RowKind.Deleted => Deleted, RowKind.Inserted => Inserted, _ => Background,
    };

    public Color Marker(RowKind kind) => kind switch
    {
        RowKind.Changed => ChangedMarker, RowKind.Deleted => DeletedMarker, _ => InsertedMarker,
    };
}
