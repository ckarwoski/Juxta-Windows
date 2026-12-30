using System.Globalization;
using Juxta.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.System;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;
using Windows.UI.ViewManagement;

namespace Juxta;

/// <summary>
/// One comparison: two panes whose scrolling is locked together, plus the change map on the right. This part has
/// the layout, scrolling, navigation and commands; loading, comparing and saving are in CompareWindow.Documents.cs.
/// </summary>
internal sealed partial class CompareWindow : Window
{
    // Internal, or the XAML compiler makes metadata for their types.
    internal Presentation Presentation { get; }
    internal Palette Palette { get; private set; }
    public bool IsActive { get; private set; }

    private readonly ThemeSettings _theme;
    private readonly UISettings _system = new();
    private double _scale = 1;
    private bool _closed;

    public CompareWindow()
    {
        Presentation = new(DispatcherQueue);
        InitializeComponent();
        Palette = Palette.Current(false, false);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Juxta.ico"));
        // Punctuation keys have no names in VirtualKey.
        SettingsKey.Key = (VirtualKey)188;
        PlusKey.Key = ShiftPlusKey.Key = (VirtualKey)187;
        MinusKey.Key = (VirtualKey)189;

        foreach (var (side, pane, header, drop) in new[]
            { (Side.Left, LeftPane, LeftHeader, LeftDrop), (Side.Right, RightPane, RightHeader, RightDrop) })
        {
            pane.Attach(this, side);
            header.OpenClicked += () => _ = ChooseFile(side);
            pane.GotFocus += (_, _) => UpdateCommands();
            foreach (FrameworkElement target in new FrameworkElement[] { pane, header }) AcceptDrops(target, side, drop);
        }
        Map.Attach(this);
        Presentation.SetTextStyle(Preferences.TextStyle, _scale);
        Presentation.VisibleRows = () => LeftPane.VisibleRows is { IsEmpty: false } rows ? rows : RightPane.VisibleRows;
        Presentation.InlineChangesArrived += InlineChangesArrived;

        ForceTheme();
        _theme = ThemeSettings.CreateForWindowId(AppWindow.Id);
        _theme.Changed += (_, _) => UpdatePalette();
        Root.ActualThemeChanged += (_, _) => UpdatePalette();
        _system.ColorValuesChanged += AccentChanged;
        Root.Loaded += (_, _) =>
        {
            Root.XamlRoot.Changed += (_, _) => ScaleChanged();
            ScaleChanged();
            UpdatePalette();
            // As if clicked, so no focus box shows until the keyboard is used to move around.
            LeftPane.Focus(FocusState.Pointer);
        };
        LeftPane.SizeChanged += (_, _) => Resized();
        RightPane.SizeChanged += (_, _) => Resized();
        Preferences.TextStyleChanged += TextStyleChanged;
        Activated += (_, args) =>
        {
            IsActive = args.WindowActivationState != WindowActivationState.Deactivated;
            LeftPane.Redraw();
            RightPane.Redraw();
        };
        Menu.Items[0].GettingFocus += (_, _) => FillRecent();
        Menu.Items[0].PointerEntered += (_, _) => FillRecent();
        AppWindow.Closing += (sender, args) =>
        {
            RememberPlacement();
            if (!HasUnsavedPaste) return;
            args.Cancel = true;
            _ = ConfirmClose();
        };
        Closed += (_, _) => Shut();
        Native.BlockShutdown(WinRT.Interop.WindowNative.GetWindowHandle(this),
            () => HasUnsavedPaste ? "A comparison has pasted text that isn't saved." : null);
        FillRecent();
        DocumentsChanged();
    }

    private void Shut()
    {
        _closed = true;
        StopScrolling();
        StopWork();
        Preferences.TextStyleChanged -= TextStyleChanged;
        _system.ColorValuesChanged -= AccentChanged;
    }

    // Colors and text

    private void AccentChanged(UISettings sender, object args) => DispatcherQueue.TryEnqueue(UpdatePalette);

    private void UpdatePalette()
    {
        if (_closed) return;
        Palette = Palette.Current(Root.ActualTheme == ElementTheme.Dark, _theme.HighContrast || ForcesContrast);
        RefreshViews();
    }

    // JUXTA_DARK=1 and JUXTA_HC=1 show debug builds in dark mode or with contrast colors, to check them.
#if DEBUG
    private static bool ForcesContrast => Environment.GetEnvironmentVariable("JUXTA_HC") == "1";
    private void ForceTheme()
    {
        if (Environment.GetEnvironmentVariable("JUXTA_DARK") == "1") Root.RequestedTheme = ElementTheme.Dark;
    }
#else
    private const bool ForcesContrast = false;
    private static void ForceTheme() { }
#endif

    private void ScaleChanged()
    {
        if (_closed || Root.XamlRoot is not { } root || root.RasterizationScale == _scale) return;
        _scale = root.RasterizationScale;
        ApplyTextStyle();
    }

    private void TextStyleChanged() => ApplyTextStyle();

    /// <summary>Keeps the top row in place, so the text grows or shrinks around what was being read.</summary>
    private void ApplyTextStyle()
    {
        double topRow = OffsetY / Presentation.LineHeight, column = _offsetX / Presentation.CharWidth;
        Presentation.SetTextStyle(Preferences.TextStyle, _scale);
        RefreshViews();
        ScrollTo(column * Presentation.CharWidth, topRow * Presentation.LineHeight);
        UpdateCommands();
    }

    private void RefreshViews()
    {
        LeftHeader.Show(Side.Left, Presentation.Left, Presentation.Right, Palette);
        RightHeader.Show(Side.Right, Presentation.Right, Presentation.Left, Palette);
        foreach (var (document, panel, text) in new[]
            { (Presentation.Left, LeftEmpty, LeftEmptyText), (Presentation.Right, RightEmpty, RightEmptyText) })
        {
            // Otherwise an empty file is a blank pane.
            panel.Visibility = document is null || document.Lines.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            text.Text = document is null ? "Drop a file here,\nor paste text with Ctrl+V" : "Empty file";
        }
        LeftPane.Refresh();
        RightPane.Refresh();
        Map.Redraw();
        UpdateScrollBars();
    }

    // Scrolling. Both sides share one position; sideways, the one with shorter lines stops at its own end.

    private double _offsetX;
    public double OffsetY { get; private set; }
    public double OffsetX(Side side) => Math.Min(_offsetX, LargestX(side == Side.Left ? LeftPane : RightPane));
    public double ViewHeight => LeftPane.ActualHeight;
    /// <summary>A line taller than the rows, so the last one isn't tight against the bottom.</summary>
    public double ContentHeight => Presentation.Result.Rows.Length == 0 ? 0
        : (Presentation.Result.Rows.Length + 1) * Presentation.LineHeight;

    private static double LargestX(DiffPane pane) => Math.Max(0, pane.ContentWidth - pane.TextWidth);
    private double MaxX => Math.Max(LargestX(LeftPane), LargestX(RightPane));
    private double MaxY => Math.Max(0, ContentHeight - ViewHeight);
    private double Snapped(double value) => Math.Round(value * _scale) / _scale;

    /// <summary>
    /// The columns on screen in both panes. Their line numbers can differ in width, so the narrower text area
    /// decides how far right is visible.
    /// </summary>
    private (double Start, double End) VisibleX => (_offsetX, _offsetX + Math.Min(LeftPane.TextWidth, RightPane.TextWidth));

    public void ScrollTo(double? x = null, double? y = null)
    {
        StopScrolling();
        Move(x ?? _offsetX, y ?? OffsetY);
    }

    private void Move(double x, double y)
    {
        // Whole pixels keep text sharp and rows free of seams.
        x = Snapped(Math.Clamp(x, 0, MaxX));
        y = Snapped(Math.Clamp(y, 0, MaxY));
        if (x == _offsetX && y == OffsetY) return;
        (_offsetX, OffsetY) = (x, y);
        LeftPane.Redraw();
        RightPane.Redraw();
        Map.Redraw();
        UpdateScrollBars();
        Presentation.StartInlineRequest();
        UpdateNotice();
    }

    // A wheel notch or a key glides to where it leads; a touchpad already sends small steps.
    private double _targetX, _targetY;
    private bool _gliding;
    private long _glideTime;

    public void ScrollBy(double x, double y, bool animated = false)
    {
        if (!animated || !_system.AnimationsEnabled)
        {
            ScrollTo(_offsetX + x, OffsetY + y);
            return;
        }
        if (!_gliding)
        {
            (_targetX, _targetY, _gliding, _glideTime) = (_offsetX, OffsetY, true, Environment.TickCount64);
            CompositionTarget.Rendering += Glide;
        }
        _targetX = Math.Clamp(_targetX + x, 0, MaxX);
        _targetY = Math.Clamp(_targetY + y, 0, MaxY);
    }

    private void Glide(object? sender, object args)
    {
        long now = Environment.TickCount64;
        // The distance left shrinks by the same share each millisecond, whatever the frame rate.
        double share = 1 - Math.Exp(-Math.Clamp(now - _glideTime, 1, 100) / 45.0);
        _glideTime = now;
        double x = _offsetX + (_targetX - _offsetX) * share, y = OffsetY + (_targetY - OffsetY) * share;
        bool arrived = Math.Abs(_targetX - x) < 1 && Math.Abs(_targetY - y) < 1;
        if (arrived) ScrollTo(_targetX, _targetY); else Move(x, y);
    }

    private void StopScrolling()
    {
        if (!_gliding) return;
        _gliding = false;
        CompositionTarget.Rendering -= Glide;
    }

    public void Wheel(PointerRoutedEventArgs e, UIElement source)
    {
        var properties = e.GetCurrentPoint(source).Properties;
        double notches = properties.MouseWheelDelta / 120.0;
        e.Handled = true;
        if (e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control))
        {
            _zoomNotches += notches;
            if (Math.Abs(_zoomNotches) < 1) return;
            Zoom(Math.Sign(_zoomNotches));
            _zoomNotches = 0;
            return;
        }
        double step = Native.WheelLines is not uint lines ? ViewHeight : lines * Presentation.LineHeight;
        bool sideways = properties.IsHorizontalMouseWheel, shift = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift);
        double amount = sideways || shift ? notches * Presentation.CharWidth * 12 : notches * step;
        // A tilt to the right is positive, unlike a turn down.
        ScrollBy(sideways ? amount : shift ? -amount : 0, sideways || shift ? 0 : -amount, animated: properties.MouseWheelDelta % 120 == 0);
    }

    private double _zoomNotches;

    private void UpdateScrollBars()
    {
        foreach (var (bar, pane) in new[] { (LeftScroll, LeftPane), (RightScroll, RightPane) })
        {
            bar.Maximum = LargestX(pane);
            bar.ViewportSize = pane.TextWidth;
            bar.SmallChange = Presentation.CharWidth * 4;
            bar.LargeChange = Math.Max(1, pane.TextWidth * 0.9);
            bar.Value = OffsetX(pane.Side);
            bar.IsEnabled = bar.Maximum > 0;
        }
    }

    private void ScrolledSideways(object sender, ScrollEventArgs e) => ScrollTo(x: e.NewValue);

    private void Resized()
    {
        Move(_offsetX, OffsetY);
        LeftPane.Redraw();
        RightPane.Redraw();
        Map.Redraw();
        UpdateScrollBars();
        UpdateNotice();
    }

    // Going from change to change

    /// <summary>
    /// A change navigated to whose long first row was still being diffed, and where the view was then: its
    /// highlights are scrolled to when they arrive, unless the user has scrolled.
    /// </summary>
    private (int Row, double X, double Y)? _pendingReveal;

    private void NextChange(object sender, RoutedEventArgs e) => Navigate(forward: true);
    private void PreviousChange(object sender, RoutedEventArgs e) => Navigate(forward: false);

    public void Navigate(bool forward)
    {
        if (_gliding) ScrollTo(_targetX, _targetY);
        var result = Presentation.Result;
        if (result.Hunks.Length == 0)
        {
            Native.Beep();
            return;
        }
        int top = (int)Math.Ceiling(OffsetY / Presentation.LineHeight);
        int bottom = (int)Math.Floor((OffsetY + ViewHeight) / Presentation.LineHeight);
        int target;
        if (Presentation.CurrentHunk is int current && top <= result.Hunks[current].Start && result.Hunks[current].Start < bottom)
        {
            if (StepHighlight(current, forward)) return;
            target = forward ? current + 1 : current - 1;
        }
        else
        {
            int next = result.FirstHunkAtOrAfter(top);
            target = forward ? next : next - 1;
        }
        if (target < 0 || target >= result.Hunks.Length) Native.Beep();
        else ShowHunk(target);
    }

    private void ShowHunk(int index)
    {
        Presentation.CurrentHunk = index;
        var rows = Presentation.Result.Hunks[index];
        double line = Presentation.LineHeight, start = rows.Start * line;
        ScrollTo(y: rows.Length * line > ViewHeight * 0.6 ? start - line * 2 : start - ViewHeight / 3);
        RevealSideways(index);
        LeftPane.Redraw();
        RightPane.Redraw();
        UpdateStatus();
        Announce(index);
    }

    /// <summary>
    /// Navigating only scrolls, which screen readers don't report, so say where we landed: "Change 3 of 12, 2 lines
    /// modified, at line 30".
    /// </summary>
    private void Announce(int index)
    {
        var result = Presentation.Result;
        var hunk = result.Hunks[index];
        var parts = new List<string> { $"Change {index + 1} of {result.Hunks.Length}" };
        foreach (var (kind, word) in new[] { (RowKind.Changed, "modified"), (RowKind.Deleted, "removed"), (RowKind.Inserted, "added") })
        {
            int count = result.Rows.AsSpan(hunk.Start, hunk.Length).ToArray().Count(row => row.Kind == kind);
            if (count > 0) parts.Add($"{count} {(count == 1 ? "line" : "lines")} {word}");
        }
        var first = result.Rows[hunk.Start];
        parts.Add(first.Right >= 0 ? $"at line {first.Right + 1}" : $"at line {first.Left + 1} on the left");
        FrameworkElementAutomationPeer.FromElement(LeftPane)?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted,
            AutomationNotificationProcessing.MostRecent, string.Join(", ", parts), "change");
    }

    /// <summary>
    /// Where the highlights of a changed row start on each side, ascending; empty when it has none, null while they
    /// are still being found.
    /// </summary>
    private double[][]? HighlightStarts(int row)
    {
        var p = Presentation;
        if (p.Result.Rows[row].Kind != RowKind.Changed) return [];
        if (p.InlineChanges(row) is not { } inline) return p.IsInlinePending(row) ? null : [];
        double[] Starts(IntRange[] ranges, Side side) => [.. HorizontalReveal
            .Columns([.. ranges.Select(range => range.Start)], p.Line(row, side)!)
            .Select(column => Presentation.TextInset + column * p.CharWidth)];
        return [Starts(inline.Left, Side.Left), Starts(inline.Right, Side.Right)];
    }

    /// <summary>
    /// After going to a change, scrolls sideways only when it would otherwise be off screen: to the first highlight
    /// of each side on a changed row, else back to the left edge when none of its text reaches the visible columns.
    /// </summary>
    private void RevealSideways(int hunk)
    {
        _pendingReveal = null;
        var p = Presentation;
        var rows = p.Result.Hunks[hunk];
        var starts = HighlightStarts(rows.Start);
        var firsts = (starts ?? []).Where(side => side.Length > 0).Select(side => side[0]).ToArray();
        var visible = VisibleX;
        if (firsts.Length > 0)
        {
            if (HorizontalReveal.ScrollX(firsts.Min(), firsts.Max() + p.CharWidth, visible.Start, visible.End, p.CharWidth) is double x)
                ScrollTo(x: x);
            return;
        }
        if (visible.Start > 0)
        {
            var shown = p.VisibleRows();
            bool reaches = false;
            for (int row = Math.Max(rows.Start, shown.Start); row < Math.Min(rows.End, shown.End) && !reaches; row++)
            {
                foreach (var side in new[] { Side.Left, Side.Right })
                {
                    if (p.Line(row, side) is not { } line) continue;
                    reaches |= Presentation.TextInset + HorizontalReveal.Columns([line.Length], line)[0] * p.CharWidth > visible.Start;
                }
            }
            if (!reaches) ScrollTo(x: 0);
        }
        if (starts is null) _pendingReveal = (rows.Start, _offsetX, OffsetY);
    }

    private void InlineChangesArrived(int row)
    {
        LeftPane.Redraw();
        RightPane.Redraw();
        if (_pendingReveal is not { } pending || pending.Row != row) return;
        _pendingReveal = null;
        if (Presentation.CurrentHunk is int current && Presentation.Result.Hunks[current].Start == row
            && (pending.X, pending.Y) == (_offsetX, OffsetY)) RevealSideways(current);
    }

    /// <summary>
    /// Next and previous first step through the current change's first row, to the nearest highlight off screen in
    /// that direction, so changes far apart on one long line can each be reached. False when there is none.
    /// </summary>
    private bool StepHighlight(int hunk, bool forward)
    {
        if (HighlightStarts(Presentation.Result.Hunks[hunk].Start) is not { } starts) return false;
        double width = Presentation.CharWidth;
        var visible = VisibleX;
        var all = starts.SelectMany(side => side).Order().ToList();
        double target = forward ? all.Find(start => start + width > visible.End) : all.FindLast(start => start < visible.Start);
        // Starts are never 0: the text is inset.
        if (target == 0 || HorizontalReveal.ScrollX(target, target + width, visible.Start, visible.End, width) is not double x) return false;
        ScrollTo(x: x);
        // Stepping must make progress, or next would never leave this change.
        return _offsetX != visible.Start;
    }

    // What the window says

    private string? _notice;

    private void UpdateStatus()
    {
        var p = Presentation;
        _notice = null;
        string Text()
        {
            if (IsLoading) return "Loading…";
            if (_comparing) return "Comparing…";
            if (_compareCancelled) return "Comparison cancelled · press F5 to compare again";
            if (p.Left is null && p.Right is null) return "Drop two files, open them with Ctrl+O, or paste text with Ctrl+V";
            if (p.Left is not { } left || p.Right is not { } right)
                return $"Add something to compare on the {(p.Left is null ? "left" : "right")}";
            // A saved comparison names the options it was saved with up front.
            var parts = ComparisonSummary.Parts(p.Result, left, right, p.Options, CultureInfo.CurrentCulture, p.CurrentHunk,
                listsIgnored: p.Options != _saved?.Options);
            var before = new List<string>();
            if (_saved is { } saved)
            {
                before.Add("Saved " + saved.Saved.ToLocalTime().ToString("d", CultureInfo.CurrentCulture));
                if (saved.Note.Length > 0) before.Add(saved.Note);
                if (ComparisonSummary.OptionTitles(saved.Options) is { Count: > 0 } titles) before.Add(ComparisonSummary.Listed(titles));
            }
            if (EditedNotice is { } edited) before.Add(edited);
            if (p.Result.IsIdentical || EditedNotice is not null)
            {
                _notice = string.Join(" · ", (EditedNotice is { } note ? [note] : Array.Empty<string>()).Concat(p.Result.IsIdentical ? parts : []));
                bool identical = EditedNotice is null && left.HiddenDifferencesFrom(right).Length == 0 && left.IsByteIdenticalTo(right) == true;
                // A check mark only when the files are the same byte for byte.
                NoticeIcon.Glyph = identical ? "\uE930" : "\uE946";
                NoticeText.Text = _notice;
            }
            return string.Join(" · ", before.Concat(parts));
        }
        Status.Text = Text();
        ToolTipService.SetToolTip(Status, Status.Text);
        UpdateNotice();
        UpdateCommands();
    }

    /// <summary>
    /// The notice floats over the bottom of the panes. Rows under it can be scrolled out from under it, except the
    /// last few, so it hides once the end of the document reaches it.
    /// </summary>
    private void UpdateNotice()
    {
        double covered = 80, bottom = Presentation.Result.Rows.Length * Presentation.LineHeight - OffsetY;
        bool clear = bottom <= ViewHeight - covered || bottom > ViewHeight + covered;
        Notice.Visibility = _notice is not null && clear ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateTitle()
    {
        string?[] names = [Presentation.Left?.Name, Presentation.Right?.Name];
        var title = _savedPath is not null ? Path.GetFileName(_savedPath)
            : names is [null, null] ? "Juxta" : string.Join(" ⇄ ", names.Select(name => name ?? "…"));
        if (HasUnsavedPaste) title = "*" + title;
        AppTitleBar.Title = title;
        Title = title == "Juxta" ? title : title + " - Juxta";
    }

    public void SelectionChanged() => UpdateCommands();

    private void UpdateCommands()
    {
        var p = Presentation;
        bool both = p.Left is not null && p.Right is not null, busy = IsLoading || _comparing;
        SaveItem.IsEnabled = both && !busy && !_saving;
        // A cancelled comparison isn't aligned, so it would look like no changes.
        ExportItem.IsEnabled = both && !busy && !_compareCancelled;
        NextItem.IsEnabled = PreviousItem.IsEnabled = NextButton.IsEnabled = PreviousButton.IsEnabled = p.Result.Hunks.Length > 0;
        ReloadItem.IsEnabled = ReloadButton.IsEnabled = HasFiles || _compareCancelled;
        ToolTipService.SetToolTip(ReloadButton, HasFiles || !_compareCancelled ? "Reload files from disk (F5)" : "Compare again (F5)");
        SwapItem.IsEnabled = SwapButton.IsEnabled = p.Left is not null || p.Right is not null;
        CopyItem.IsEnabled = CopyPane is not null;
        SelectAllItem.IsEnabled = p.Left is not null || p.Right is not null;
        WhitespaceItem.IsChecked = WhitespaceOption.IsChecked = p.Options.IgnoreWhitespace;
        CaseItem.IsChecked = CaseOption.IsChecked = p.Options.IgnoreCase;
        TimersItem.IsChecked = TimersOption.IsChecked = p.Options.IgnoreTimers;
        ZoomInItem.IsEnabled = p.Style.EffectiveSize < TextStyle.MaxSize;
        ZoomOutItem.IsEnabled = p.Style.EffectiveSize > TextStyle.MinSize;
        ZoomResetItem.IsEnabled = p.Style.EffectiveSize != TextStyle.Clamp(p.Style.Size);
        ZoomText.Text = $"{Math.Round(p.Style.EffectiveSize / TextStyle.Clamp(p.Style.Size) * 100)}%";
    }

    // Commands

    private void NewComparison(object sender, RoutedEventArgs e) => App.Current.NewWindow();
    private void NewFromClipboard(object sender, RoutedEventArgs e) => _ = App.Current.NewFromClipboard();
    private void Open(object sender, RoutedEventArgs e) => _ = ChooseFiles();
    private void OpenLeft(object sender, RoutedEventArgs e) => _ = ChooseFile(Side.Left);
    private void OpenRight(object sender, RoutedEventArgs e) => _ = ChooseFile(Side.Right);
    private void Reload(object sender, RoutedEventArgs e) => ReloadDocuments();
    private void Save(object sender, RoutedEventArgs e) => _ = SaveComparison();
    private void Export(object sender, RoutedEventArgs e) => _ = ExportHtml();
    private void OpenSettings(object sender, RoutedEventArgs e) => App.Current.ShowSettings();
    private void Exit(object sender, RoutedEventArgs e) => _ = App.Current.ExitAll();
    private void Cancel(object sender, RoutedEventArgs e) => CancelWork();
    private void Swap(object sender, RoutedEventArgs e) => SwapSides();
    private void Paste(object sender, RoutedEventArgs e) => _ = PasteIntoFreeSide();
    private void PasteLeft(object sender, RoutedEventArgs e) => _ = PasteInto(Side.Left);
    private void PasteRight(object sender, RoutedEventArgs e) => _ = PasteInto(Side.Right);

    private void CloseWindow(object sender, RoutedEventArgs e) => _ = ConfirmClose();

    /// <summary>The pane with keyboard focus. A menu takes focus while it's open, so the last one counts.</summary>
    private DiffPane? FocusedPane => (Root.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) : null) as DiffPane;

    /// <summary>The focused pane if it has something to copy, else the only one that does.</summary>
    private DiffPane? CopyPane => FocusedPane is { CanCopy: true } focused ? focused
        : LeftPane.CanCopy == RightPane.CanCopy ? (LeftPane.CanCopy ? _lastPane : null) : LeftPane.CanCopy ? LeftPane : RightPane;

    private DiffPane _lastPane => _lastFocused ?? LeftPane;
    private DiffPane? _lastFocused;

    public void PaneFocused(DiffPane pane) => _lastFocused = pane;

    private void Copy(object sender, RoutedEventArgs e) => CopyPane?.Copy();
    private void SelectAll(object sender, RoutedEventArgs e) => (FocusedPane ?? _lastPane).SelectAll();

    private void ToggleWhitespace(object sender, RoutedEventArgs e) =>
        SetOptions(Presentation.Options with { IgnoreWhitespace = !Presentation.Options.IgnoreWhitespace });
    private void ToggleCase(object sender, RoutedEventArgs e) =>
        SetOptions(Presentation.Options with { IgnoreCase = !Presentation.Options.IgnoreCase });
    private void ToggleTimers(object sender, RoutedEventArgs e) =>
        SetOptions(Presentation.Options with { IgnoreTimers = !Presentation.Options.IgnoreTimers });

    private static void Zoom(double points)
    {
        var style = Preferences.TextStyle;
        Preferences.TextStyle = style with { Zoom = TextStyle.Clamp(style.EffectiveSize + points) - style.Size };
    }

    private void ZoomIn(object sender, RoutedEventArgs e) => Zoom(1);
    private void ZoomOut(object sender, RoutedEventArgs e) => Zoom(-1);
    /// <summary>Back to the size chosen in Settings.</summary>
    private void ZoomReset(object sender, RoutedEventArgs e) => Preferences.TextStyle = Preferences.TextStyle with { Zoom = 0 };

    private void FullScreen(object sender, RoutedEventArgs e) => AppWindow.SetPresenter(
        AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen ? AppWindowPresenterKind.Default : AppWindowPresenterKind.FullScreen);

    private void FillRecent()
    {
        RecentMenu.Items.Clear();
        foreach (var path in Preferences.Recent)
        {
            var item = new MenuFlyoutItem { Text = Path.GetFileName(path) };
            ToolTipService.SetToolTip(item, path);
            item.Click += (_, _) => App.Current.OpenFiles([path]);
            RecentMenu.Items.Add(item);
        }
        RecentMenu.IsEnabled = RecentMenu.Items.Count > 0;
        if (!RecentMenu.IsEnabled) return;
        var clear = new MenuFlyoutItem { Text = "Clear list" };
        clear.Click += (_, _) => { Preferences.ClearRecent(); FillRecent(); };
        RecentMenu.Items.Add(new MenuFlyoutSeparator());
        RecentMenu.Items.Add(clear);
    }

    private void RememberPlacement()
    {
        if (AppWindow.Presenter is not OverlappedPresenter { State: not OverlappedPresenterState.Minimized } presenter) return;
        bool maximized = presenter.State == OverlappedPresenterState.Maximized;
        var (position, size) = (AppWindow.Position, AppWindow.Size);
        // For a maximized window, where it would go back to, which is on the same screen.
        if (maximized && Native.RestoredBounds(WinRT.Interop.WindowNative.GetWindowHandle(this)) is { } restored)
        {
            // Windows measures these from the corner of the work area, beside a taskbar at the top or left.
            var screen = DisplayArea.GetFromRect(restored, DisplayAreaFallback.Nearest);
            position = new(restored.X + screen.WorkArea.X - screen.OuterBounds.X, restored.Y + screen.WorkArea.Y - screen.OuterBounds.Y);
            size = new(restored.Width, restored.Height);
        }
        Preferences.Placement = new(position.X, position.Y, size.Width, size.Height, maximized);
    }

    // Dropping files

    private void AcceptDrops(FrameworkElement target, Side side, Border outline)
    {
        target.AllowDrop = true;
        target.DragOver += (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = side == Side.Left ? "Compare on the left" : "Compare on the right";
            outline.Visibility = Visibility.Visible;
        };
        target.DragLeave += (_, _) => outline.Visibility = Visibility.Collapsed;
        target.Drop += async (_, e) =>
        {
            outline.Visibility = Visibility.Collapsed;
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var deferral = e.GetDeferral();
            try
            {
                var files = await App.FilePaths(e.DataView);
                if (_closed) return;
                if (files.Count > 0) OpenHere(files, side);
                else _ = ShowMessage("That can't be opened from there", "Copy the file to a folder on this PC first, then drop it here.");
            }
            finally
            {
                deferral.Complete();
            }
        };
    }
}
