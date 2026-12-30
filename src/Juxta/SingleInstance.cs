using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Juxta;

/// <summary>
/// One Juxta runs at a time for each user: starting it again passes the files to the one already running, so they
/// can fill its empty window. They talk over a named pipe only the same user can open.
/// </summary>
internal static partial class SingleInstance
{
    private static readonly string Name = "Juxta-" + Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes($"{Environment.UserDomainName}\\{Environment.UserName}|{System.Diagnostics.Process.GetCurrentProcess().SessionId}|{Preferences.Folder}")))[..24];

    /// <summary>Held for as long as this process is the one that listens.</summary>
    private static Mutex? _mutex;

    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(nint pipe, out uint process);

    /// <summary>Gives the files to a Juxta already running. False when this is the first one, or the other doesn't answer.</summary>
    public static bool HandOver(string[] files)
    {
        _mutex = new Mutex(true, Name, out bool first);
        if (first) return false;
        try
        {
            using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            // The other one may only just have started.
            pipe.Connect(5_000);
            // Windows lets only the program the user is working with bring a window to the front.
            if (GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out uint process)) Native.AllowSetForegroundWindow(process);
            pipe.Write(JsonSerializer.SerializeToUtf8Bytes(files));
            pipe.Flush();
            return true;
        }
        catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static void Listen(Action<string[]> arrived) => _ = Task.Run(async () =>
    {
        while (true)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(Name, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                using var message = new MemoryStream();
                await pipe.CopyToAsync(message, timeout.Token);
                arrived(JsonSerializer.Deserialize<string[]>(message.ToArray()) ?? []);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or JsonException)
            {
                await Task.Delay(100); // a start that was cut off; keep listening
            }
        }
    });
}
