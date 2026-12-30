using System.Text;
using Juxta.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace Juxta;

/// <summary>Loading, comparing, saving and closing.</summary>
internal sealed partial class CompareWindow
{
    /// <summary>Something for each side; mirrored when the sides are swapped.</summary>
    private struct Sides<T>
    {
        public T Left, Right;
        public T this[Side side]
        {
            readonly get => side == Side.Left ? Left : Right;
            set { if (side == Side.Left) Left = value; else Right = value; }
        }
        public void Swap() => (Left, Right) = (Right, Left);
    }

    private static readonly Side[] BothSides = [Side.Left, Side.Right];

    /// <summary>
    /// The load each side is waiting for, 0 for none. Pasting into a side or swapping drops its entry, so a load that
    /// finishes later can't overwrite what the user did since.
    /// </summary>
    private Sides<int> _loads;
    private int _lastLoad;
    /// <summary>The last load of a saved comparison. It needs both sides, so replacing either drops it for both.</summary>
    private int _savedLoad;
    private bool IsLoading => _loads.Left != 0 || _loads.Right != 0;

    private CancellationTokenSource? _comparison;
    private bool _comparing;
    /// <summary>The user cancelled the comparison, so the documents are shown unaligned.</summary>
    private bool _compareCancelled;
    private bool _saving;
    private DispatcherQueueTimer? _progressTimer;

    /// <summary>
    /// The saved comparison shown, from the file this window opened or last saved to; null once a side is replaced,
    /// since the window no longer shows it.
    /// </summary>
    private SavedComparison? _saved;
    private string? _savedPath;
    /// <summary>
    /// The sides of the comparison last opened or saved here. A side that came from a .juxta file has no file to read
    /// again, so saving takes its bytes from these, looking in its own pane's first.
    /// </summary>
    private Sides<SavedSide?> _snapshot;
    /// <summary>Sides whose bytes were edited after they were saved.</summary>
    private Sides<bool> _edited;
    /// <summary>
    /// Sides still showing what a .juxta file opened here. While there are any, the window keeps the options saved in
    /// that file instead of remembering its toggles.
    /// </summary>
    private Sides<bool> _opened;
    /// <summary>Where each side shown from a .juxta file was loaded from, for exported pages.</summary>
    private Sides<string?> _savedPaths;
    /// <summary>
    /// Sides showing text pasted here that isn't in any file yet, so closing the window would lose it.
    /// </summary>
    private Sides<bool> _unsaved;
    /// <summary>
    /// Counts document changes, swaps included, so a save that finishes after one doesn't relabel the window.
    /// </summary>
    private int _documentsVersion;

    public bool HasUnsavedPaste => _unsaved.Left || _unsaved.Right;
    private bool HasFiles => Presentation.Left?.Path is not null || Presentation.Right?.Path is not null;
    private string? EditedNotice => (_edited.Left, _edited.Right) switch
    {
        (true, true) => "Both sides were edited after they were saved",
        (true, false) => "The left side was edited after it was saved",
        (false, true) => "The right side was edited after it was saved",
        _ => null,
    };

    /// <summary>Sides with no document and none on the way, which opening files may fill.</summary>
    public Side[] FreeSides => [.. BothSides.Where(side => Presentation.Document(side) is null && _loads[side] == 0)];

    // Loading

    public static bool IsSavedComparison(string path) => Path.GetExtension(path).Equals(".juxta", StringComparison.OrdinalIgnoreCase);

    private static bool IsFileError(Exception error) => error is IOException or UnauthorizedAccessException or BinaryFileException
        or SavedComparisonException or ArgumentException or NotSupportedException or System.Security.SecurityException;

    /// <summary>Loads the given files, leaving a side whose path is null as it is.</summary>
    public async void Load(string? left, string? right)
    {
        if (left is null && right is null) return;
        int token = ++_lastLoad;
        foreach (var side in BothSides)
        {
            if ((side == Side.Left ? left : right) is null) continue;
            DropLoad(side);
            _loads[side] = token;
        }
        BusyChanged(restart: true);
        UpdateStatus();
        static (TextDocument?, string?) Read(string path)
        {
            if (Directory.Exists(path)) return (null, $"“{Path.GetFileName(path)}” is a folder.");
            try { return (TextDocument.Load(path), null); }
            catch (Exception error) when (IsFileError(error)) { return (null, error.Message); }
        }
        var (leftResult, rightResult) = await Task.Run(() => (left is null ? default : Read(left), right is null ? default : Read(right)));
        // A cancelled or superseded load can't stop reading, so its documents are dropped here, per side.
        var sides = BothSides.Where(side => _loads[side] == token).ToList();
        if (_closed || sides.Count == 0) return;
        var anchor = TopLine();
        var failures = new List<string>();
        bool replaced = false;
        foreach (var side in sides)
        {
            var (document, error) = side == Side.Left ? leftResult : rightResult;
            if (document is null)
            {
                failures.Add($"{side}: {error}");
                continue;
            }
            SideReplaced(side);
            Presentation.SetDocument(side, document);
            replaced = true;
        }
        // When every file failed, what is shown (and selected) stays as it is.
        if (replaced) DocumentsChanged(anchor);
        // Cleared after the comparison has started, so a visible progress bar stays up.
        foreach (var side in sides) _loads[side] = 0;
        BusyChanged();
        UpdateStatus();
        if (failures.Count > 0)
            await ShowMessage(failures.Count == 1 ? "A file couldn't be opened" : "The files couldn't be opened", string.Join("\n", failures));
    }

    private void DropLoad(Side side)
    {
        if (_loads[side] != 0 && _loads[side] == _savedLoad) _loads = default;
        _loads[side] = 0;
    }

    /// <summary>Opens files dropped or chosen for a side: two fill both sides, whichever they were dropped on.</summary>
    public void OpenHere(IReadOnlyList<string> paths, Side side)
    {
        // A saved comparison opens in its own window, never on one side of this one.
        // The files go first, so that it doesn't take this window as an empty one.
        var files = paths.Where(path => !IsSavedComparison(path)).ToList();
        if (files.Count >= 2) Load(files[0], files[1]);
        else if (files.Count == 1) LoadInto(files[0], side);
        var saved = paths.Where(IsSavedComparison).ToList();
        if (saved.Count > 0) App.Current.OpenFiles(saved);
    }

    public void LoadInto(string path, Side side) => Load(side == Side.Left ? path : null, side == Side.Right ? path : null);

    /// <summary>
    /// Opens a .juxta file in this window, which is empty. If it can't be read, a message says why, and a window made
    /// for it closes.
    /// </summary>
    public async void OpenSaved(string path, bool isNew)
    {
        int token = _savedLoad = ++_lastLoad;
        _loads.Left = _loads.Right = token;
        BusyChanged(restart: true);
        UpdateStatus();
        SavedComparison? saved = null;
        (TextDocument Left, TextDocument Right) documents = default;
        string? failure = null;
        try
        {
            (saved, documents) = await Task.Run(() =>
            {
                var saved = SavedComparison.Decode(File.ReadAllBytes(path));
                return (saved, saved.ToDocuments());
            });
        }
        catch (Exception error) when (IsFileError(error))
        {
            failure = error.Message;
            // Not when a whole drive is missing, since that one may come back.
            if (error is FileNotFoundException or DirectoryNotFoundException && Directory.Exists(Path.GetPathRoot(path)))
                Preferences.ForgetRecent(path);
        }
        // Half a saved comparison is never shown: replacing a side while it loads drops it for both.
        if (_closed || _loads.Left != token || _loads.Right != token) return;
        if (saved is not null)
        {
            _saved = saved;
            _savedPath = path;
            Remember(saved);
            _opened.Left = _opened.Right = true;
            Presentation.Options = saved.Options;
            Presentation.SetDocument(Side.Left, documents.Left);
            Presentation.SetDocument(Side.Right, documents.Right);
            DocumentsChanged();
            Preferences.NoteRecent(path);
        }
        _loads = default;
        BusyChanged();
        UpdateStatus();
        if (failure is null) return;
        await ShowMessage($"“{Path.GetFileName(path)}” couldn't be opened", failure);
        // Something else may have been opened here while the message was up.
        if (isNew && !_closed && FreeSides.Length == 2) Close();
    }

    private void Remember(SavedComparison saved)
    {
        (_snapshot.Left, _snapshot.Right) = (saved.Left, saved.Right);
        (_edited.Left, _edited.Right) = (!saved.Left.MatchesDigest, !saved.Right.MatchesDigest);
        (_savedPaths.Left, _savedPaths.Right) = (saved.Left.Path, saved.Right.Path);
    }

    /// <summary>
    /// A side loaded or pasted over leaves the saved comparison behind. The other side is kept, since it may still be
    /// what's shown there.
    /// </summary>
    private void SideReplaced(Side side)
    {
        _edited[side] = _opened[side] = _unsaved[side] = false;
        _savedPaths[side] = null;
        // Or the same text pasted again later would count as this one, edits after saving included.
        _snapshot[side] = null;
        _saved = null;
        _savedPath = null;
    }

    public void PasteText(string text, Side side)
    {
        var anchor = TopLine();
        DropLoad(side);
        BusyChanged();
        SideReplaced(side);
        _unsaved[side] = true;
        Presentation.SetDocument(side, TextDocument.FromText(text, "Pasted Text"));
        DocumentsChanged(anchor);
    }

    /// <summary>Copied files open as if they were dropped; their names aren't pasted as text.</summary>
    public async Task PasteInto(Side side)
    {
        var (files, text) = await App.ReadClipboard();
        if (_closed) return;
        if (files.Count > 0) OpenHere(files, side);
        else if (text is not null) PasteText(text, side);
        else Native.Beep();
    }

    /// <summary>Pasting fills the first free side; once both are taken it replaces the focused one.</summary>
    private async Task PasteIntoFreeSide()
    {
        if (FreeSides is [var free, ..]) await PasteInto(free);
        else if (FocusedPane is { } pane) await PasteInto(pane.Side);
        else Native.Beep();
    }

    /// <summary>Also retries a cancelled comparison, which for pasted text has nothing to reload.</summary>
    private void ReloadDocuments()
    {
        if (HasFiles) Load(Presentation.Left?.Path, Presentation.Right?.Path);
        else if (_compareCancelled) Recompute();
    }

    /// <summary>Loads on their way are dropped: they would land on the side they were opened for.</summary>
    private void SwapSides()
    {
        _loads = default;
        _edited.Swap();
        _opened.Swap();
        _unsaved.Swap();
        _snapshot.Swap();
        _savedPaths.Swap();
        Presentation.Swap();
        // The mirrored result has the same rows, so the top one is still the place to go back to.
        DocumentsChanged(TopLine());
    }

    // Comparing

    /// <summary>
    /// The first line visible at the top of the window, used to keep the reader's place when the documents are
    /// compared again.
    /// </summary>
    private (Side Side, int Line)? TopLine()
    {
        if (OffsetY <= 0) return null;
        var rows = Presentation.Result.Rows;
        for (int row = (int)(OffsetY / Presentation.LineHeight); row < rows.Length; row++)
        {
            if (rows[row].Left >= 0) return (Side.Left, rows[row].Left);
            if (rows[row].Right >= 0) return (Side.Right, rows[row].Right);
        }
        return null;
    }

    /// <summary>Shows the unaligned documents, then compares them.</summary>
    private void DocumentsChanged((Side, int)? anchor = null)
    {
        _documentsVersion++;
        LeftPane.ClearSelection();
        RightPane.ClearSelection();
        UpdateTitle();
        ShowResult(anchor);
        Recompute(anchor);
    }

    private async void Recompute((Side, int)? keep = null)
    {
        var anchor = keep ?? TopLine();
        _comparison?.Cancel();
        _comparison = null;
        _compareCancelled = false;
        if (Presentation.Left is not { } left || Presentation.Right is not { } right)
        {
            _comparing = false;
            Apply(Presentation.Unaligned(), anchor);
            BusyChanged();
            return;
        }
        var cancellation = _comparison = new();
        _comparing = true;
        // Chained after a load, the delay that started with the load carries on.
        BusyChanged(restart: !IsLoading);
        UpdateStatus();
        var options = Presentation.Options;
        var result = await Task.Run(() =>
        {
            DelayForTests(cancellation.Token);
            return Comparator.Compare(left.Lines, right.Lines, options, 5, cancellation.Token);
        });
        if (_closed || _comparison != cancellation || result is null) return;
        _comparing = false;
        Apply(result, anchor);
        BusyChanged();
    }

    /// <summary><c>JUXTA_SLOW_COMPARE=&lt;seconds&gt;</c> delays each comparison in debug builds, to see the progress bar.</summary>
    [System.Diagnostics.Conditional("DEBUG")]
    private static void DelayForTests(CancellationToken cancellation)
    {
        if (double.TryParse(Environment.GetEnvironmentVariable("JUXTA_SLOW_COMPARE"), out double seconds))
            cancellation.WaitHandle.WaitOne(TimeSpan.FromSeconds(seconds));
    }

    /// <summary>The documents are the same, so each pane keeps the same lines selected.</summary>
    private void Apply(DiffResult result, (Side, int)? anchor)
    {
        var (left, right) = (LeftPane.SaveSelection(), RightPane.SaveSelection());
        Presentation.SetResult(result);
        _pendingReveal = null;
        LeftPane.RestoreSelection(left);
        RightPane.RestoreSelection(right);
        ShowResult(anchor);
    }

    private void ShowResult((Side Side, int Line)? anchor)
    {
        RefreshViews();
        int row = anchor is var (side, line) ? Array.FindIndex(Presentation.Result.Rows, row => row.Line(side) >= line) : 0;
        ScrollTo(y: Math.Max(row, 0) * Presentation.LineHeight);
        UpdateStatus();
    }

    private void SetOptions(DiffOptions options)
    {
        Presentation.Options = options;
        if (!_opened.Left && !_opened.Right) Preferences.Options = options;
        UpdateCommands();
        Recompute();
    }

    /// <summary>
    /// Shows the progress bar once loading or comparing has run for half a second; fast work finishes before then, so
    /// it doesn't flash.
    /// </summary>
    private void BusyChanged(bool restart = false)
    {
        if (!IsLoading && !_comparing)
        {
            _progressTimer?.Stop();
            _progressTimer = null;
            Progress.Visibility = Visibility.Collapsed;
            return;
        }
        ProgressText.Text = IsLoading ? "Loading…" : "Comparing…";
        if (Progress.Visibility == Visibility.Visible) return;
        if (restart)
        {
            _progressTimer?.Stop();
            _progressTimer = null;
        }
        if (_progressTimer is not null) return;
        _progressTimer = DispatcherQueue.CreateTimer();
        _progressTimer.Interval = TimeSpan.FromSeconds(0.5);
        _progressTimer.IsRepeating = false;
        _progressTimer.Tick += (_, _) => Progress.Visibility = IsLoading || _comparing ? Visibility.Visible : Visibility.Collapsed;
        _progressTimer.Start();
    }

    /// <summary>
    /// Stops waiting for the load or comparison. A cancelled load keeps the documents shown; a cancelled comparison
    /// leaves them unaligned. False when nothing is running.
    /// </summary>
    public bool CancelWork()
    {
        if (!IsLoading && !_comparing) return false;
        _loads = default;
        if (_comparing)
        {
            var anchor = TopLine();
            _comparison?.Cancel();
            _comparison = null;
            _comparing = false;
            _compareCancelled = true;
            Apply(Presentation.Unaligned(), anchor);
        }
        BusyChanged();
        UpdateStatus();
        return true;
    }

    /// <summary>Nothing still running may land in the closed window.</summary>
    private void StopWork()
    {
        _comparison?.Cancel();
        _comparison = null;
        _loads = default;
        _progressTimer?.Stop();
    }

    // Choosing files

    public async Task ChooseFile(Side side)
    {
        if (await PickFiles("Open") is { Count: > 0 } paths) OpenHere(paths, side);
    }

    private async Task ChooseFiles()
    {
        if (await PickFiles("Compare") is { Count: > 0 } paths) App.Current.OpenFiles(paths);
    }

    private async Task<List<string>> PickFiles(string commit)
    {
        var picker = new FileOpenPicker(AppWindow.Id) { CommitButtonText = commit };
        picker.FileTypeFilter.Add("*");
        return [.. (await picker.PickMultipleFilesAsync()).Select(file => file.Path)];
    }

    // Saving

    private async Task<string?> PickSavePath(string name, string type, string extension)
    {
        var picker = new FileSavePicker(AppWindow.Id) { SuggestedFileName = name, DefaultFileExtension = extension };
        picker.FileTypeChoices.Add(type, [extension]);
        return (await picker.PickSaveFileAsync())?.Path;
    }

    private static TextBox Field(string header, string text) => new() { Header = header, Text = text };

    /// <summary>False when it's cancelled or fails, which a message has then said.</summary>
    private async Task<bool> SaveComparison()
    {
        if (_dialogOpen || Presentation.Left is not { } left || Presentation.Right is not { } right) return false;
        TextBox leftName = Field("Left name", left.Name), rightName = Field("Right name", right.Name), note = Field("Note", _saved?.Note ?? "");
        note.PlaceholderText = "A ticket number or purpose";
        var dialog = new ContentDialog
        {
            Title = "Save comparison", PrimaryButtonText = "Save…", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
            Content = new StackPanel { Spacing = 12, MinWidth = 380, Children =
            {
                new TextBlock { Text = "Both sides are saved in one .juxta file.", TextWrapping = TextWrapping.Wrap },
                leftName, rightName, note,
            } },
        };
        if (await Show(dialog) != ContentDialogResult.Primary) return false;
        var path = await PickSavePath(FileNames.Suggest(note.Text, leftName.Text, rightName.Text), "Juxta comparison", ".juxta");
        return path is not null && await Write(path, leftName.Text, rightName.Text, note.Text);
    }

    /// <summary>Writes both sides, file sides read again from disk and checked against what was compared.</summary>
    private async Task<bool> Write(string path, string leftName, string rightName, string note)
    {
        if (Presentation.Left is not { } left || Presentation.Right is not { } right) return false;
        var (options, previous, version) = (Presentation.Options, _snapshot, _documentsVersion);
        _saving = true;
        UpdateCommands();
        try
        {
            var saved = await Task.Run(() =>
            {
                static byte[]? Read(TextDocument document)
                {
                    try { return document.Path is { } file ? File.ReadAllBytes(file) : null; }
                    catch (Exception error) when (IsFileError(error)) { return null; }
                }
                var saved = SavedComparison.From(left, right, options, Read(left), Read(right), previous.Left, previous.Right,
                    leftName, rightName) with { Note = note };
                AtomicFile.WriteAllBytes(path, saved.Encode());
                return saved;
            });
            Preferences.NoteRecent(path);
            if (!_closed && version == _documentsVersion) DidSave(saved, path);
            return true;
        }
        catch (Exception error) when (IsFileError(error))
        {
            await SaveFailed(error, "The comparison couldn't be saved");
            return false;
        }
        finally
        {
            _saving = false;
            if (!_closed) UpdateCommands();
        }
    }

    private void DidSave(SavedComparison saved, string path)
    {
        _saved = saved;
        _savedPath = path;
        _unsaved = default;
        Remember(saved);
        Presentation.Rename(Side.Left, saved.Left.Name);
        Presentation.Rename(Side.Right, saved.Right.Name);
        RefreshViews();
        UpdateTitle();
        UpdateStatus();
    }

    private async Task SaveFailed(Exception error, string title)
    {
        if (_closed) return;
        if (error is not SavedComparisonException)
        {
            await ShowMessage(title, error.Message);
            return;
        }
        // A file changed or went missing since it was loaded.
        var dialog = new ContentDialog
        {
            Title = error.Message, PrimaryButtonText = "Reload", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
            Content = "Juxta saves only what it compared. Reload to compare the files as they are now, then save again.",
        };
        if (await Show(dialog) == ContentDialogResult.Primary) ReloadDocuments();
    }

    /// <summary>
    /// Saves pasted text that has nothing to be compared with yet as a plain text file, since a saved comparison needs
    /// both sides.
    /// </summary>
    private async Task<bool> SaveText(Side side)
    {
        if (Presentation.Document(side) is not { } document) return false;
        int version = _documentsVersion;
        if (await PickSavePath(document.Name, "Text file", ".txt") is not { } path) return false;
        try
        {
            await Task.Run(() => AtomicFile.WriteAllBytes(path, Encoding.UTF8.GetBytes(document.SavedText)));
        }
        catch (Exception error) when (IsFileError(error))
        {
            await ShowMessage("The pasted text couldn't be saved", error.Message);
            return false;
        }
        if (version == _documentsVersion) _unsaved[side] = false;
        UpdateTitle();
        return true;
    }

    // Exporting

    private async Task ExportHtml()
    {
        if (_dialogOpen || Presentation.Left is not { } left || Presentation.Right is not { } right) return;
        // What is exported is what was on screen when Export was chosen.
        var report = new HtmlReport(left, right, Presentation.Result, Presentation.Options);
        if (_saved is { } saved) report.Describe(saved);
        report.Notices = EditedNotice is { } notice ? [notice] : [];
        var (note, leftPath, rightPath) = (_saved?.Note ?? "", left.Path ?? _savedPaths.Left, right.Path ?? _savedPaths.Right);
        var (allLines, lines, includesPaths) = Preferences.Export;
        var changes = new RadioButton { Content = "Changes, with some lines around them", IsChecked = !allLines, GroupName = "Extent" };
        var all = new RadioButton { Content = "All lines", IsChecked = allLines, GroupName = "Extent" };
        var context = new NumberBox
        {
            Header = "Lines around each change", Value = lines, Minimum = 0, Maximum = 999, SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, Margin = new(28, 0, 0, 0), IsEnabled = !allLines,
        };
        changes.Checked += (_, _) => context.IsEnabled = true;
        all.Checked += (_, _) => context.IsEnabled = false;
        var paths = new CheckBox { Content = "Include file paths", IsChecked = includesPaths };
        var dialog = new ContentDialog
        {
            Title = "Export as HTML", PrimaryButtonText = "Export…", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
            Content = new StackPanel { Spacing = 8, MinWidth = 380, Children =
            {
                new TextBlock { Text = "One page that opens in any browser.", TextWrapping = TextWrapping.Wrap }, changes, context, all, paths,
            } },
        };
        if (await Show(dialog) != ContentDialogResult.Primary) return;
        int around = double.IsNaN(context.Value) ? 3 : (int)context.Value;
        Preferences.Export = (allLines, lines, includesPaths) = (all.IsChecked == true, around, paths.IsChecked == true);
        report.Context = allLines ? null : lines;
        // Paths are left out unless asked for, since the page is meant to be shared.
        if (includesPaths)
        {
            report.LeftPath = leftPath is null ? null : HtmlReport.DisplayPath(leftPath);
            report.RightPath = rightPath is null ? null : HtmlReport.DisplayPath(rightPath);
        }
        if (await PickSavePath(FileNames.Suggest(note, left.Name, right.Name), "Web page", ".html") is not { } path) return;
        try
        {
            await Task.Run(() => AtomicFile.WriteAllBytes(path, Encoding.UTF8.GetBytes(report.Render())));
        }
        catch (Exception error) when (IsFileError(error))
        {
            await ShowMessage("The page couldn't be exported", error.Message);
        }
    }

    // Closing

    /// <summary>
    /// Closes the window, first asking what to do with pasted text that isn't saved. False when it stays open.
    /// </summary>
    public async Task<bool> ConfirmClose()
    {
        if (HasUnsavedPaste)
        {
            // Also out of the taskbar, or the question couldn't be seen.
            Native.BringToFront(WinRT.Interop.WindowNative.GetWindowHandle(this));
            Activate();
            // Something else is already being asked here.
            if (_dialogOpen)
            {
                Native.Beep();
                return false;
            }
            // A load finishing behind the question could replace the text it's about.
            if (IsLoading)
            {
                _loads = default;
                BusyChanged();
                UpdateStatus();
            }
            var dialog = new ContentDialog
            {
                Title = "Save the pasted text?", Content = "Pasted text is only kept in this window until you save it.",
                PrimaryButtonText = "Save…", SecondaryButtonText = "Don't save", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
            };
            switch (await Show(dialog))
            {
                case ContentDialogResult.Primary:
                    // With both sides filled, a saved comparison keeps the pasted text and what it was compared with.
                    bool saved = Presentation.Left is not null && Presentation.Right is not null ? await SaveComparison()
                        : await SaveText(_unsaved.Left ? Side.Left : Side.Right);
                    if (!saved || HasUnsavedPaste) return false;
                    break;
                case ContentDialogResult.Secondary: break;
                default: return false;
            }
        }
        if (!_closed)
        {
            RememberPlacement();
            Close();
        }
        return true;
    }

    // Dialogs: a window can only show one at a time, so another waits for it.

    private readonly SemaphoreSlim _dialogs = new(1);
    private bool _dialogOpen;

    private async Task<ContentDialogResult> Show(ContentDialog dialog)
    {
        await _dialogs.WaitAsync();
        try
        {
            if (_closed) return ContentDialogResult.None;
            _dialogOpen = true;
            // Shortcuts already stop at a dialog, but Alt+F would still open the menu behind it.
            Menu.IsEnabled = false;
            await WhenLoaded();
            dialog.XamlRoot = Root.XamlRoot;
            dialog.RequestedTheme = Root.ActualTheme;
            return await dialog.ShowAsync();
        }
        finally
        {
            _dialogOpen = false;
            if (!_closed) Menu.IsEnabled = true;
            _dialogs.Release();
        }
    }

    /// <summary>A file can fail to open before a new window has finished loading.</summary>
    private Task WhenLoaded()
    {
        if (Root.IsLoaded) return Task.CompletedTask;
        var loaded = new TaskCompletionSource();
        Root.Loaded += (_, _) => loaded.TrySetResult();
        return loaded.Task;
    }

    private Task ShowMessage(string title, string text) => Show(new()
    {
        Title = title, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
        CloseButtonText = "OK", DefaultButton = ContentDialogButton.Close,
    });
}
