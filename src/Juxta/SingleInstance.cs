using System.Diagnostics;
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
        Encoding.UTF8.GetBytes($"{Environment.UserDomainName}\\{Environment.UserName}|{Process.GetCurrentProcess().SessionId}|{Preferences.Folder}")))[..24];

    /// <summary>Owned by the main thread of the one that listens, until its process ends.</summary>
    private static readonly Mutex Mutex = new(false, Name);
    private static bool _isFirst;

    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(nint pipe, out uint process);

    /// <summary>
    /// Gives the files to a Juxta already running. False when this is the first one, or the other doesn't answer. One
    /// that is just closing says no or goes silent, and then this one takes its place.
    /// </summary>
    public static bool HandOver(string[] files)
    {
        var started = Stopwatch.StartNew();
        do
        {
            if (TryBecomeFirst()) return false;
            try
            {
                using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                // The other one may only just have started, or just have ended.
                pipe.Connect(250);
                // Windows lets only the program the user is working with bring a window to the front.
                if (GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out uint process)) Native.AllowSetForegroundWindow(process);
                var message = JsonSerializer.SerializeToUtf8Bytes(files);
                pipe.Write(BitConverter.GetBytes(message.Length));
                pipe.Write(message);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var answer = new byte[1];
                if (Task.Run(() => pipe.ReadAsync(answer, timeout.Token).AsTask()).GetAwaiter().GetResult() == 1) return true;
            }
            catch (OperationCanceledException)
            {
                return false; // it hangs
            }
            catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException)
            {
                // Try again, or take over.
            }
            Thread.Sleep(50);
        } while (started.Elapsed < TimeSpan.FromSeconds(5));
        return false;
    }

    private static bool TryBecomeFirst()
    {
        try
        {
            _isFirst = Mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            _isFirst = true; // the last one ended, which is how it lets go
        }
        return _isFirst;
    }

    /// <summary>
    /// Passes on the files of each later start. <paramref name="arrived"/> says whether they were opened; without that
    /// answer, the later one opens them itself.
    /// </summary>
    public static void Listen(Func<string[], Task<bool>> arrived)
    {
        // One that started because the first didn't answer keeps to itself.
        if (_isFirst) _ = Task.Run(() => ListenForever(arrived));
    }

    private static async Task ListenForever(Func<string[], Task<bool>> arrived)
    {
        while (true)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(Name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var length = new byte[4];
                await pipe.ReadExactlyAsync(length, timeout.Token);
                if (BitConverter.ToInt32(length) is not (> 0 and <= 1_000_000 and var count)) continue;
                var message = new byte[count];
                await pipe.ReadExactlyAsync(message, timeout.Token);
                // Any program this user runs can write here, so only a list of paths gets through.
                if (JsonSerializer.Deserialize<string?[]>(message) is not { } files || files.Any(string.IsNullOrWhiteSpace)) continue;
                if (!await arrived(files!)) continue;
                // The other one hangs up once it has the answer. One that doesn't mustn't hold up the next.
                using var answering = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await pipe.WriteAsync(new byte[] { 1 }, answering.Token);
                _ = await pipe.ReadAsync(new byte[1], answering.Token);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or JsonException or UnauthorizedAccessException)
            {
                await Task.Delay(100); // a start that was cut off; keep listening
            }
        }
    }
}
