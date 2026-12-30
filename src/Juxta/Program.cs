using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Juxta;

internal static class Program
{
    [STAThread]
    private static void Main(string[] arguments)
    {
        // Paths are relative to this process's folder, so they are made whole before another Juxta gets them.
        // Missing ones are passed on too, so the window says so.
        var files = arguments.Where(argument => !string.IsNullOrWhiteSpace(argument)).Select(Path.GetFullPath).ToArray();
        if (SingleInstance.HandOver(files)) return;
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(start =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App(files);
        });
    }
}
