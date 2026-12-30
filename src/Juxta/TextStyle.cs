using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.Graphics.Canvas.Text;
using Windows.UI.Text;

namespace Juxta;

internal enum LineSpacing { Compact, Normal, Relaxed }

/// <summary>How the panes draw text: the font chosen in Settings, plus the View menu's zoom. Sizes are in points.</summary>
internal sealed record TextStyle
{
    public const double MinSize = 6, MaxSize = 36;

    /// <summary>A monospaced family; null is the default one.</summary>
    public string? Family { get; init; }
    public int Weight { get; init; } = 400;
    public bool Italic { get; init; }
    /// <summary>The size chosen in Settings.</summary>
    public double Size { get; init; } = 10;
    /// <summary>Points added by View › Zoom; Reset Zoom sets it back to 0.</summary>
    public double Zoom { get; init; }
    public LineSpacing LineSpacing { get; init; } = LineSpacing.Normal;
    /// <summary>Off by default: a diff should show exactly which characters are in the file.</summary>
    public bool Ligatures { get; init; }

    /// <summary>With numbers DirectWrite would refuse brought into range, for settings edited by hand.</summary>
    [JsonIgnore]
    public TextStyle Valid => this with
    {
        Weight = Math.Clamp(Weight, 1, 999), Size = Clamp(Size),
        LineSpacing = Enum.IsDefined(LineSpacing) ? LineSpacing : LineSpacing.Normal,
    };

    public static double Clamp(double size) => Math.Clamp(size, MinSize, MaxSize);

    [JsonIgnore] public double EffectiveSize => Clamp(Size + Zoom);

    /// <summary>Space added to each row, as a fraction of the font size.</summary>
    [JsonIgnore]
    public double ExtraSpacing => LineSpacing switch { LineSpacing.Compact => 0.1, LineSpacing.Relaxed => 0.5, _ => 0.25 };

    /// <summary>The family drawn with: the one chosen if it's installed, else the default.</summary>
    [JsonIgnore]
    public string InstalledFamily => Family is not null && MonospacedFonts.Find(Family) is not null ? Family : MonospacedFonts.Default;

    public CanvasTextFormat Format(double points) => new()
    {
        FontFamily = InstalledFamily,
        FontSize = (float)(points * 96 / 72),
        FontWeight = new FontWeight((ushort)Weight),
        FontStyle = Italic ? FontStyle.Italic : FontStyle.Normal,
        WordWrapping = CanvasWordWrapping.NoWrap,
    };
}

/// <summary>
/// The installed fonts whose letters, digits and spaces all have the same width, which the panes need to keep
/// columns lined up. Measured, since some fonts (Nerd Fonts) don't declare it.
/// </summary>
internal static class MonospacedFonts
{
    internal sealed record Face(string Name, int Weight, bool Italic);
    internal sealed record Family(string Name, List<Face> Faces);

    /// <summary>Comes with Windows 11; Consolas has since Vista.</summary>
    private static readonly string[] Defaults = ["Cascadia Mono", "Consolas"];

    private static readonly Lazy<List<Family>> Installed = new(FindFamilies);
    public static List<Family> Families => Installed.Value;
    public static string Default { get; } = Defaults.FirstOrDefault(name => Find(name) is not null) ?? "Courier New";

    public static Family? Find(string name) =>
        Families.Find(family => string.Equals(family.Name, name, StringComparison.OrdinalIgnoreCase));

    private static List<Family> FindFamilies()
    {
        var families = new Dictionary<string, List<Face>>(StringComparer.OrdinalIgnoreCase);
        using var fonts = CanvasFontSet.GetSystemFontSet();
        foreach (var font in fonts.Fonts)
        {
            using (font)
            {
                if (font.Stretch != FontStretch.Normal || !IsMonospaced(font) || Name(font.FamilyNames) is not { } family) continue;
                if (!families.TryGetValue(family, out var faces)) families[family] = faces = [];
                var face = new Face(Name(font.FaceNames) ?? "Regular", font.Weight.Weight, font.Style != FontStyle.Normal);
                if (!faces.Exists(other => other.Weight == face.Weight && other.Italic == face.Italic)) faces.Add(face);
            }
        }
        foreach (var faces in families.Values) faces.Sort((a, b) => (a.Weight, a.Italic).CompareTo((b.Weight, b.Italic)));
        return [.. families.Select(entry => new Family(entry.Key, entry.Value))
            .OrderBy(family => family.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    private static string? Name(IReadOnlyDictionary<string, string> names) =>
        names.TryGetValue(CultureInfo.CurrentUICulture.Name.ToLowerInvariant(), out var local) ? local
        : names.TryGetValue("en-us", out var english) ? english : names.Values.FirstOrDefault();

    private static bool IsMonospaced(CanvasFontFace font)
    {
        try
        {
            if (font.IsSymbolFont) return false;
            var glyphs = font.GetGlyphIndices([.. "iW0 .m".Select(c => (uint)c)]);
            if (glyphs.Contains(0)) return false;
            var widths = font.GetGlyphMetrics(glyphs, isSideways: false).Select(metrics => metrics.AdvanceWidth).ToArray();
            return widths[0] > 0 && widths.All(width => Math.Abs(width - widths[0]) < 0.001);
        }
        catch (Exception error) when (error is ArgumentException or System.Runtime.InteropServices.COMException)
        {
            return false; // a damaged font
        }
    }
}
