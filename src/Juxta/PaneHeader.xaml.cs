using Juxta.Core;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace Juxta;

/// <summary>File name, location, format and an Open button above each pane.</summary>
internal sealed partial class PaneHeader : UserControl
{
    public event Action? OpenClicked;

    public PaneHeader()
    {
        InitializeComponent();
        OpenButton.Click += (_, _) => OpenClicked?.Invoke();
    }

    public void Show(Side side, TextDocument? document, TextDocument? other, Palette palette)
    {
        AutomationProperties.SetName(OpenButton, side == Side.Left ? "Open left file" : "Open right file");
        ShowFormat(document?.Format, other?.Format, palette);
        ToolTipService.SetToolTip(Root, document?.Path);
        FileName.Text = document?.Name ?? "No file";
        FileName.Opacity = document is null ? 0.7 : 1;
        Icon.Glyph = document is { Format: null } ? "\uE77F" : "\uE8A5";
        if (document is null)
        {
            Detail.Text = "Drop, open or paste";
            return;
        }
        var lines = document.Lines.Length == 1 ? "1 line" : $"{document.Lines.Length:N0} lines";
        // A side with a format but no path is a file reopened from a saved comparison: its bytes, but no file.
        var where = document.Path is { } path ? Path.GetDirectoryName(path) : document.Format is not null ? "Saved file" : "Pasted text";
        Detail.Text = $"{lines} · {where}";
    }

    /// <summary>
    /// Encoding, line endings and so on. Parts that differ from the other file are highlighted, since lines are
    /// compared without them.
    /// </summary>
    private void ShowFormat(TextFormat? format, TextFormat? other, Palette palette)
    {
        Format.Inlines.Clear();
        ToolTipService.SetToolTip(Format, null);
        if (format is null) return;
        var differing = other is null ? [] : format.DifferencesFrom(other);
        foreach (var aspect in TextFormat.Aspects)
        {
            if (format.Label(aspect) is not { } label) continue;
            if (Format.Inlines.Count > 0) Format.Inlines.Add(new Run { Text = " · " });
            var run = new Run { Text = label };
            if (differing.Contains(aspect))
            {
                run.FontWeight = FontWeights.SemiBold;
                run.Foreground = new SolidColorBrush(palette.FormatDiffers);
            }
            Format.Inlines.Add(run);
        }
        if (differing.Length > 0)
        {
            ToolTipService.SetToolTip(Format, "Differs from the other file: " + string.Join(", ", differing.Select(TextFormat.Name))
                + ". Lines are compared without these, so they're shown here instead.");
        }
    }
}
