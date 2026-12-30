using System.Runtime.InteropServices;
using Juxta.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;

namespace Juxta;

public partial class App : Application
{
    private readonly string[] _files;
    private readonly List<CompareWindow> _windows = [];
    private CompareWindow? _front;
    private SettingsWindow? _settings;
    private DispatcherQueue _queue = null!;

    internal static new App Current => (App)Application.Current;

    internal App(string[] files)
    {
        _files = files;
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _queue = DispatcherQueue.GetForCurrentThread();
        SingleInstance.Listen(files =>
        {
            var opened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_queue.TryEnqueue(() => opened.SetResult(Arrived(files)))) opened.SetResult(false);
            return opened.Task;
        });
        OpenFiles(_files);
        if (_windows.Count == 0) NewWindow();
    }

    /// <summary>
    /// Juxta was started again: its files open here, and with none a new window does. False when this one is already
    /// on its way out.
    /// </summary>
    private bool Arrived(string[] files)
    {
        if (_windows.Count == 0) return false;
        if (files.Length == 0) NewWindow();
        else OpenFiles(files);
        if (_front is { } front) Native.BringToFront(WinRT.Interop.WindowNative.GetWindowHandle(front));
        return true;
    }

    internal CompareWindow NewWindow()
    {
        var window = new CompareWindow();
        Place(window);
        _windows.Add(window);
        window.Activated += (_, args) =>
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated) _front = window;
        };
        window.Closed += (_, _) =>
        {
            _windows.Remove(window);
            if (_front == window) _front = _windows.LastOrDefault();
            if (_windows.Count == 0) _settings?.Close();
        };
        _front = window;
        window.Activate();
        return window;
    }

    /// <summary>Where the last window was, a little further down and right if it's still there.</summary>
    private void Place(CompareWindow window)
    {
        var app = window.AppWindow;
        double scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(window)) / 96.0;
        int Scaled(double value) => (int)(value * scale);
        if (app.Presenter is OverlappedPresenter presenter)
            (presenter.PreferredMinimumWidth, presenter.PreferredMinimumHeight) = (Scaled(640), Scaled(360));
        RectInt32 area;
        bool maximized = false;
        if (_front is { } front && front.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored })
        {
            var (position, size) = (front.AppWindow.Position, front.AppWindow.Size);
            area = new(position.X + Scaled(32), position.Y + Scaled(32), size.Width, size.Height);
        }
        else if (Preferences.Placement is { } last)
        {
            area = new(last.X, last.Y, last.Width, last.Height);
            maximized = last.Maximized;
        }
        else
        {
            var screen = DisplayArea.Primary.WorkArea;
            var (width, height) = (Math.Min(Scaled(1280), screen.Width), Math.Min(Scaled(820), screen.Height));
            area = new(screen.X + (screen.Width - width) / 2, screen.Y + (screen.Height - height) / 2, width, height);
        }
        // Screens come and go: the window has to fit on one there is now.
        var work = DisplayArea.GetFromRect(area, DisplayAreaFallback.Nearest).WorkArea;
        area.Width = Math.Min(area.Width, work.Width);
        area.Height = Math.Min(area.Height, work.Height);
        if (area.X < work.X || area.X + area.Width > work.X + work.Width) area.X = work.X;
        if (area.Y < work.Y || area.Y + area.Height > work.Y + work.Height) area.Y = work.Y;
        app.MoveAndResize(area);
        if (maximized) (app.Presenter as OverlappedPresenter)?.Maximize();
    }

    [LibraryImport("user32.dll")] private static partial uint GetDpiForWindow(nint window);

    /// <summary>Opens files in pairs, filling an empty front window before opening new ones.</summary>
    internal void OpenFiles(IReadOnlyList<string> paths)
    {
        // A saved comparison always gets its own window, never one side of another. An untouched one will do.
        foreach (var path in paths.Where(CompareWindow.IsSavedComparison))
        {
            if (_front is { FreeSides.Length: 2 } empty) empty.OpenSaved(path, isNew: false);
            else NewWindow().OpenSaved(path, isNew: true);
        }
        var files = new Queue<string>(paths.Where(path => !CompareWindow.IsSavedComparison(path)));
        // A side still loading isn't free, or a second open in quick succession would replace the first.
        if (_front is { } front)
        {
            var free = front.FreeSides;
            if (free.Length == 2 && files.Count >= 2) front.Load(files.Dequeue(), files.Dequeue());
            else if (free.Length > 0 && files.Count == 1) front.LoadInto(files.Dequeue(), free[0]);
        }
        while (files.TryDequeue(out var left)) NewWindow().Load(left, files.TryDequeue(out var right) ? right : null);
    }

    /// <summary>
    /// Always opens a new window, since the front one is usually already full. Copied files open like dropped ones.
    /// </summary>
    internal async Task NewFromClipboard()
    {
        var (files, text) = await ReadClipboard();
        if (files.Count > 0) NewWindow().OpenHere(files, Side.Left);
        else if (text is not null) NewWindow().PasteText(text, Side.Left);
        else Native.Beep();
    }

    /// <summary>The files copied in File Explorer, or else the text, on the clipboard.</summary>
    internal static async Task<(List<string> Files, string? Text)> ReadClipboard()
    {
        try
        {
            var data = Clipboard.GetContent();
            if (data.Contains(StandardDataFormats.StorageItems) && await FilePaths(data) is { Count: > 0 } files) return (files, null);
            return ([], data.Contains(StandardDataFormats.Text) ? await data.GetTextAsync() : null);
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException or IOException)
        {
            return ([], null); // another program has the clipboard open
        }
    }

    /// <summary>
    /// Dropped or copied files. Folders are left out, and so are files that aren't on a disk, such as ones in a ZIP
    /// folder, an email or a phone.
    /// </summary>
    internal static async Task<List<string>> FilePaths(DataPackageView data)
    {
        try
        {
            return [.. (await data.GetStorageItemsAsync()).OfType<StorageFile>().Select(file => file.Path).Where(path => path.Length > 0)];
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException or IOException or ArgumentException)
        {
            return [];
        }
    }

    internal void ShowSettings()
    {
        if (_settings is null)
        {
            _settings = new();
            _settings.Closed += (_, _) => _settings = null;
        }
        _settings.Activate();
    }

    /// <summary>Closes every window, asking in each one with pasted text. Cancelling in one keeps the rest open.</summary>
    internal async Task ExitAll()
    {
        foreach (var window in _windows.OrderBy(window => window.HasUnsavedPaste ? 0 : 1).ToList())
            if (!await window.ConfirmClose()) return;
    }
}
