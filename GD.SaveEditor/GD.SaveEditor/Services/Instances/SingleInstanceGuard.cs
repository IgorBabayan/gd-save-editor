using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace GD.SaveEditor.Services.Instances;

/// <summary>
/// Keeps the editor to one running instance per user. The first instance holds an exclusive lock on a file and listens
/// on a named pipe; a later instance finds the file locked, asks the first one over the pipe to bring its window to
/// the front (<see cref="TrySignalRunningInstance"/>) and exits.
/// </summary>
/// <remarks>
/// A file lock is used instead of a named mutex: the operating system drops it when the process ends, even after a
/// crash, on every platform, and it has no thread affinity. Both checks cost well under a millisecond at start-up; the
/// listener is one pending asynchronous pipe accept that uses no thread while waiting.
/// </remarks>
public sealed class SingleInstanceGuard : IDisposable
{
    /// <summary>The single byte a new instance sends to ask the running one to show its window.</summary>
    internal const byte ActivateRequest = 0x01;

    /// <summary>How long a new instance waits for the running one to accept the request.</summary>
    public static readonly TimeSpan DefaultSignalTimeout = TimeSpan.FromSeconds(2);

    private readonly FileStream _lock;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _stop = new();
    private Task? _listener;
    private int _disposed;

    private SingleInstanceGuard(FileStream @lock, string pipeName)
    {
        _lock = @lock;
        _pipeName = pipeName;
    }

    /// <summary>Lock file of the editor, next to its settings.</summary>
    public static string DefaultLockFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GD.SaveEditor",
        "instance.lock");

    /// <summary>Pipe of the editor. The user name keeps the instances of different users on one machine apart.</summary>
    public static string DefaultPipeName => "GD.SaveEditor." + SanitizeForPipe(Environment.UserName);

    /// <summary>
    /// Takes the instance lock. Returns <c>null</c> when another instance already holds it.
    /// </summary>
    public static SingleInstanceGuard? TryAcquire(string lockFilePath, string pipeName)
    {
        ArgumentException.ThrowIfNullOrEmpty(lockFilePath);
        ArgumentException.ThrowIfNullOrEmpty(pipeName);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(lockFilePath))!);
            // FileShare.None: Windows refuses any other open; on Unix .NET takes an exclusive flock(), which every other
            // .NET process honours and the kernel releases when the process ends.
            var stream = new FileStream(lockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                bufferSize: 1, FileOptions.None);
            return new SingleInstanceGuard(stream, pipeName);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            // Windows reports a file opened elsewhere without sharing as access denied in some cases.
            return null;
        }
    }

    /// <summary>
    /// Starts accepting activation requests from new instances. <paramref name="onActivate"/> runs on a thread-pool
    /// thread; marshal to the UI thread there. Calling it again has no effect.
    /// </summary>
    public void StartListening(Action onActivate)
    {
        ArgumentNullException.ThrowIfNull(onActivate);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        _listener ??= ListenAsync(onActivate, _stop.Token);
    }

    /// <summary>
    /// Asks the running instance to show its window. Returns <c>false</c> when no instance answered within
    /// <paramref name="timeout"/>.
    /// </summary>
    public static bool TrySignalRunningInstance(string pipeName, TimeSpan timeout)
    {
        ArgumentException.ThrowIfNullOrEmpty(pipeName);

        // This process was started by the user, so it may hand the foreground over; without that Windows only flashes
        // the taskbar button of the running instance instead of bringing it to the front.
        if (OperatingSystem.IsWindows())
            AllowSetForegroundWindow(AsfwAny);

        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            // Retries until the running instance listens (it may still be starting) or the timeout ends.
            client.Connect((int)Math.Clamp(timeout.TotalMilliseconds, 0, int.MaxValue));
            client.WriteByte(ActivateRequest);
            client.Flush();
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task ListenAsync(Action onActivate, CancellationToken cancellationToken)
    {
        var buffer = new byte[1];
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(_pipeName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

                var read = await server.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 1 && buffer[0] == ActivateRequest)
                    onActivate();
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (Exception ex)
            {
                // A broken client or a failing callback must not stop the listener (or the editor).
                System.Diagnostics.Debug.WriteLine($"Single instance listener: {ex}");
                try
                {
                    // Avoid a busy loop when the pipe cannot be created at all.
                    await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _stop.Cancel();
        try
        {
            _listener?.Wait(TimeSpan.FromSeconds(1));
        }
        catch (AggregateException)
        {
            // The listener ends with cancellation; nothing to report.
        }

        _stop.Dispose();
        _lock.Dispose();
    }

    internal static string SanitizeForPipe(string value)
    {
        var chars = value.Where(char.IsAsciiLetterOrDigit).Take(32).ToArray();
        return chars.Length == 0 ? "user" : new string(chars);
    }

    private const int AsfwAny = -1;

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool AllowSetForegroundWindow(int processId);
}
