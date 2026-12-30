using System.Runtime.InteropServices;

namespace Juxta;

/// <summary>The few Win32 calls the Windows App SDK has no equivalent for.</summary>
internal static partial class Native
{
    private const uint WM_QUERYENDSESSION = 0x11, WM_ENDSESSION = 0x16;

    [LibraryImport("user32.dll")] public static partial uint GetDoubleClickTime();
    [LibraryImport("user32.dll")] private static partial int GetSystemMetrics(int index);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool MessageBeep(uint type);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool SetForegroundWindow(nint window);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool AllowSetForegroundWindow(uint process);
    [LibraryImport("shell32.dll")] private static partial void SHAddToRecentDocs(uint flags, [MarshalAs(UnmanagedType.LPWStr)] string path);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShutdownBlockReasonCreate(nint window, [MarshalAs(UnmanagedType.LPWStr)] string reason);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShutdownBlockReasonDestroy(nint window);
    [LibraryImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowSubclass(nint window, nint procedure, nuint id, nuint data);
    [LibraryImport("comctl32.dll")] private static partial nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(uint action, uint parameter, out uint value, uint update);

    /// <summary>The lines a wheel notch scrolls, from Settings; null when it scrolls a screen at a time.</summary>
    public static uint? WheelLines =>
        !SystemParametersInfo(0x68 /* SPI_GETWHEELSCROLLLINES */, 0, out uint lines, 0) ? 3 : lines == uint.MaxValue ? null : lines;

    private delegate nint SubclassProcedure(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    public static void Beep() => MessageBeep(0);

    /// <summary>How far apart two clicks can be, in pixels, and still be a double-click.</summary>
    public static (int Width, int Height) DoubleClickSize => (GetSystemMetrics(36), GetSystemMetrics(37));

    /// <summary>Puts a file in the taskbar's jump list, once .juxta files belong to Juxta.</summary>
    public static void AddToRecentDocuments(string path) => SHAddToRecentDocs(3 /* SHARD_PATHW */, path);

    /// <summary>
    /// Stops Windows from shutting down or signing out while <paramref name="reason"/> gives a reason, which its
    /// shutdown screen shows. Keep the returned object as long as the window.
    /// </summary>
    public static object BlockShutdown(nint window, Func<string?> reason)
    {
        SubclassProcedure procedure = (hwnd, message, wParam, lParam, _, _) =>
        {
            if (message == WM_QUERYENDSESSION && reason() is { } text)
            {
                ShutdownBlockReasonCreate(hwnd, text);
                return 0;
            }
            if (message == WM_ENDSESSION && wParam == 0) ShutdownBlockReasonDestroy(hwnd);
            return DefSubclassProc(hwnd, message, wParam, lParam);
        };
        SetWindowSubclass(window, Marshal.GetFunctionPointerForDelegate(procedure), 1, 0);
        return procedure;
    }
}
