using System.Runtime.InteropServices;

namespace Juxta;

/// <summary>The few Win32 calls the Windows App SDK has no equivalent for.</summary>
internal static partial class Native
{
    private const uint WM_QUERYENDSESSION = 0x11, WM_ENDSESSION = 0x16, WM_NCDESTROY = 0x82;

    [LibraryImport("user32.dll")] public static partial uint GetDoubleClickTime();
    [LibraryImport("user32.dll")] private static partial int GetSystemMetrics(int index);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool MessageBeep(uint type);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint window);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool AllowSetForegroundWindow(uint process);
    [LibraryImport("shell32.dll")] private static partial void SHAddToRecentDocs(uint flags, [MarshalAs(UnmanagedType.LPWStr)] string path);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShutdownBlockReasonCreate(nint window, [MarshalAs(UnmanagedType.LPWStr)] string reason);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShutdownBlockReasonDestroy(nint window);
    [LibraryImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowSubclass(nint window, nint procedure, nuint id, nuint data);
    [LibraryImport("comctl32.dll")] private static partial nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);

    [LibraryImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RemoveWindowSubclass(nint window, nint procedure, nuint id);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint window);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint window, int command);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowPlacement(nint window, ref WindowPlacement placement);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlacement
    {
        public int Size, Flags, ShowCommand, MinimizedX, MinimizedY, MaximizedX, MaximizedY, Left, Top, Right, Bottom;
    }

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(uint action, uint parameter, out uint value, uint update);

    /// <summary>The lines a wheel notch scrolls, from Settings; null when it scrolls a screen at a time.</summary>
    public static uint? WheelLines =>
        !SystemParametersInfo(0x68 /* SPI_GETWHEELSCROLLLINES */, 0, out uint lines, 0) ? 3 : lines == uint.MaxValue ? null : lines;

    private delegate nint SubclassProcedure(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    /// <summary>Brings a window to the front, out of the taskbar if it was minimized.</summary>
    public static void BringToFront(nint window)
    {
        if (IsIconic(window)) ShowWindow(window, 9 /* SW_RESTORE */);
        SetForegroundWindow(window);
    }

    /// <summary>Where a maximized window goes when it's restored, measured from the corner of the screen's work area.</summary>
    public static Windows.Graphics.RectInt32? RestoredBounds(nint window)
    {
        var placement = new WindowPlacement { Size = Marshal.SizeOf<WindowPlacement>() };
        return GetWindowPlacement(window, ref placement)
            ? new(placement.Left, placement.Top, placement.Right - placement.Left, placement.Bottom - placement.Top) : null;
    }

    /// <summary>What each open window says to a shutdown, by its handle.</summary>
    private static readonly Dictionary<nint, Func<string?>> ShutdownReasons = [];
    /// <summary>One for all windows and never collected, since Windows can call it until the very end of each.</summary>
    private static readonly SubclassProcedure Subclass = HandleMessage;

    public static void Beep() => MessageBeep(0);

    /// <summary>How far apart two clicks can be, in pixels, and still be a double-click.</summary>
    public static (int Width, int Height) DoubleClickSize => (GetSystemMetrics(36), GetSystemMetrics(37));

    /// <summary>Puts a file in the taskbar's jump list, once .juxta files belong to Juxta.</summary>
    public static void AddToRecentDocuments(string path) => SHAddToRecentDocs(3 /* SHARD_PATHW */, path);

    /// <summary>
    /// Stops Windows from shutting down or signing out while <paramref name="reason"/> gives a reason, which its
    /// shutdown screen shows.
    /// </summary>
    public static void BlockShutdown(nint window, Func<string?> reason)
    {
        ShutdownReasons[window] = reason;
        SetWindowSubclass(window, Marshal.GetFunctionPointerForDelegate(Subclass), 1, 0);
    }

    private static nint HandleMessage(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        switch (message)
        {
            case WM_QUERYENDSESSION when ShutdownReasons.TryGetValue(window, out var reason) && reason() is { } text:
                ShutdownBlockReasonCreate(window, text);
                return 0;
            case WM_ENDSESSION when wParam == 0:
                ShutdownBlockReasonDestroy(window);
                break;
            case WM_NCDESTROY:
                ShutdownReasons.Remove(window);
                RemoveWindowSubclass(window, Marshal.GetFunctionPointerForDelegate(Subclass), id);
                break;
        }
        return DefSubclassProc(window, message, wParam, lParam);
    }
}
