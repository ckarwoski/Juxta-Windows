using Juxta.Core;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.System;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Juxta;

/// <summary>Font settings. They apply to every open window as they are changed.</summary>
internal sealed partial class SettingsWindow : Window
{
    private static readonly (string Text, RowKind Kind)[] PreviewRows =
    [
        ("interface GigabitEthernet0/1", RowKind.Same), (" description uplink -> core-sw-02", RowKind.Same),
        (" ip address 10.0.0.1 255.255.255.0", RowKind.Deleted), (" ip address 10.0.0.10 255.255.255.0", RowKind.Inserted),
        (" mtu 9216", RowKind.Changed), ("!", RowKind.Same),
    ];

    private readonly Presentation _presentation;
    private readonly ThemeSettings _theme;
    /// <summary>The controls are being set to the current style, not changed by the user.</summary>
    private bool _showing;
    private bool _closed;

    public SettingsWindow()
    {
        _presentation = new(DispatcherQueue);
        _showing = true;
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Juxta.ico"));
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsMaximizable = presenter.IsMinimizable = false;
        _theme = ThemeSettings.CreateForWindowId(AppWindow.Id);
        _theme.Changed += (_, _) => Redraw();
        Root.ActualThemeChanged += (_, _) => Redraw();
        Root.Loaded += (_, _) =>
        {
            double scale = Root.XamlRoot.RasterizationScale;
            // What doesn't fit on a small screen can be scrolled to.
            var screen = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
            int width = Math.Min((int)(680 * scale), screen.Width), height = Math.Min((int)(640 * scale), screen.Height);
            AppWindow.MoveAndResize(new(Math.Clamp(AppWindow.Position.X, screen.X, screen.X + screen.Width - width),
                Math.Clamp(AppWindow.Position.Y, screen.Y, screen.Y + screen.Height - height), width, height));
            ShowStyle();
        };
        Preferences.TextStyleChanged += ShowStyle;
        Closed += (_, _) =>
        {
            _closed = true;
            Preferences.TextStyleChanged -= ShowStyle;
            Preview.RemoveFromVisualTree();
        };
        ShowStyle();
    }

    private void Redraw()
    {
        if (!_closed) Preview.Invalidate();
    }

    private void ShowStyle()
    {
        _showing = true;
        var style = Preferences.TextStyle;
        var installed = MonospacedFonts.Find(style.InstalledFamily);
        if (Family.Items.Count == 0)
        {
            foreach (var family in MonospacedFonts.Families)
                Family.Items.Add(new ComboBoxItem { Content = family.Name, Tag = family.Name, FontFamily = new FontFamily(family.Name) });
            // A font that was uninstalled stays listed, so the window doesn't claim another one was chosen.
            if (style.Family is { } missing && MonospacedFonts.Find(missing) is null)
                Family.Items.Add(new ComboBoxItem { Content = $"{missing} (missing)", Tag = missing, IsEnabled = false });
        }
        var chosen = style.Family ?? style.InstalledFamily;
        Family.SelectedItem = Family.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => string.Equals((string)item.Tag, chosen, StringComparison.OrdinalIgnoreCase));
        Face.Items.Clear();
        foreach (var face in installed?.Faces ?? [])
        {
            var item = new ComboBoxItem { Content = face.Name, Tag = face };
            Face.Items.Add(item);
            if (face.Weight == style.Weight && face.Italic == style.Italic) Face.SelectedItem = item;
        }
        Face.IsEnabled = Face.Items.Count > 1;
        Size.Value = style.Size;
        Spacing.SelectedIndex = (int)style.LineSpacing;
        Ligatures.IsOn = style.Ligatures;
        // The size set here, without the View menu's zoom.
        _presentation.SetTextStyle(style with { Zoom = 0 }, Root.XamlRoot?.RasterizationScale ?? 1);
        Preview.Invalidate();
        // Selecting an item reports the change later, so this waits for it.
        DispatcherQueue.TryEnqueue(() => _showing = false);
    }

    private void Change(Func<TextStyle, TextStyle> change)
    {
        if (!_showing) Preferences.TextStyle = change(Preferences.TextStyle);
    }

    /// <summary>Keeps the weight and slant when the new family has them, else its nearest to regular.</summary>
    private void FamilyChosen(object sender, SelectionChangedEventArgs e)
    {
        if (Family.SelectedItem is not ComboBoxItem { Tag: string name } || MonospacedFonts.Find(name) is not { } family) return;
        Change(style =>
        {
            var face = family.Faces.Find(face => face.Weight == style.Weight && face.Italic == style.Italic)
                ?? family.Faces.OrderBy(face => face.Italic).ThenBy(face => Math.Abs(face.Weight - 400)).First();
            return style with { Family = name, Weight = face.Weight, Italic = face.Italic };
        });
    }

    private void FaceChosen(object sender, SelectionChangedEventArgs e)
    {
        if (Face.SelectedItem is ComboBoxItem { Tag: MonospacedFonts.Face face })
            Change(style => style with { Weight = face.Weight, Italic = face.Italic });
    }

    /// <summary>A size set here replaces any zoom, so windows show exactly this size.</summary>
    private void SizeChosen(NumberBox sender, NumberBoxValueChangedEventArgs e)
    {
        if (double.IsNaN(sender.Value)) sender.Value = Preferences.TextStyle.Size;
        else Change(style => style with { Size = TextStyle.Clamp(sender.Value), Zoom = 0 });
    }

    private void SpacingChosen(object sender, SelectionChangedEventArgs e)
    {
        if (Spacing.SelectedIndex >= 0) Change(style => style with { LineSpacing = (LineSpacing)Spacing.SelectedIndex });
    }

    private void LigaturesToggled(object sender, RoutedEventArgs e) => Change(style => style with { Ligatures = Ligatures.IsOn });

    /// <summary>A few rows drawn the way the panes draw them, so the font can be judged before any files are open.</summary>
    private void DrawPreview(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var p = _presentation;
        var palette = Palette.Current(Root.ActualTheme == ElementTheme.Dark, _theme.HighContrast);
        var session = args.DrawingSession;
        session.Clear(palette.Background);
        double y = 6;
        foreach (var (text, kind) in PreviewRows)
        {
            // Only whole rows: at large sizes the last ones are left out rather than cut off.
            if (y + p.LineHeight > sender.ActualHeight - 4) break;
            session.FillRectangle(new Rect(0, y, sender.ActualWidth, p.LineHeight), palette.Row(kind));
            if (kind == RowKind.Changed)
                session.FillRectangle(new Rect(Presentation.TextInset + 5 * p.CharWidth, y + 1, 4 * p.CharWidth, p.LineHeight - 2), palette.Highlight);
            using var layout = new CanvasTextLayout(sender, text, p.TextFormat, 0, 0);
            if (p.Typography is not null) layout.SetTypography(0, text.Length, p.Typography);
            session.DrawTextLayout(layout, (float)Presentation.TextInset, (float)y, palette.Text);
            y += p.LineHeight;
        }
    }
}
