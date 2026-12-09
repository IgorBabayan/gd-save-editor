using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace GD.SaveEditor.Services.Instances;

/// <summary>
/// Keeps the editor to one running instance per user. The first instance holds an exclusive lock on a file and listens
/// on a named pipe; a later instance finds the file locked, asks the first one over the pipe to bring its window to
/// the front (<see cref="TrySignalRunningInstance"/>), waits for its confirmation and exits.
/// </summary>
/// <remarks>
/// A file lock is used instead of a named mutex: the operating system drops it when the process ends, even after a
/// crash, on every platform, and it has no thread affinity. Both checks cost well under a millisecond at start-up; the
/// listener is one pending asynchronous pipe accept that uses no thread while waiting; the next pipe instance is opened
/// before the current request is handled, so starts that come in quick succession are never lost.
/// </remarks>
public sealed class SingleInstanceGuard : IDisposable
{
    /// <summary>The single byte a new instance sends to ask the running one to show its window.</summary>
    internal const byte ActivateRequest = 0x01;

    /// <summary>The byte the running instance answers with once it received the request.</summary>
    internal const byte ActivateAcknowledged = 0x06;

    /// <summary>The instance being handled and the next one that already accepts the following start.</summary>
    private const int MaxServerInstances = 2;

    private static readonly TimeSpan RequestReadTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan MinimumReplyWait = TimeSpan.FromMilliseconds(250);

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

        var deadline = Stopwatch.StartNew();
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            // Retries until the running instance listens (it may still be starting) or the timeout ends.
            client.Connect(ToMilliseconds(timeout));
            client.WriteByte(ActivateRequest);
            client.Flush();

            // The running instance confirms the request, so "true" means it was really received.
            using var cancellation = new CancellationTokenSource(Remaining(timeout, deadline));
            var reply = new byte[1];
            var read = client.ReadAsync(reply, cancellation.Token).AsTask().GetAwaiter().GetResult();
            return read == 1 && reply[0] == ActivateAcknowledged;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException
                                       or OperationCanceledException)
        {
            return false;
        }
    }

    private async Task ListenAsync(Action onActivate, CancellationToken cancellationToken)
    {
        NamedPipeServerStream? server = null;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    server ??= CreateServer();
                    await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // The pipe could not be created or the accept failed: start over after a short pause instead of
                    // spinning.
                    System.Diagnostics.Debug.WriteLine($"Single instance listener: {ex}");
                    await DisposeQuietlyAsync(server).ConfigureAwait(false);
                    server = null;
                    if (!await DelayAsync(RetryDelay, cancellationToken).ConfigureAwait(false))
                        return;
                    continue;
                }

                // Open the next pipe instance before this one is handled and closed. On Unix all instances share one
                // listening socket: a start that connects meanwhile waits in its queue, and closing the last instance
                // would drop it. On Windows the pipe name stays available, so the start does not have to retry.
                var connection = server!;
                server = TryCreateServer();
                await HandleConnectionAsync(connection, onActivate, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (ObjectDisposedException)
        {
            // Disposed while stopping.
        }
        finally
        {
            await DisposeQuietlyAsync(server).ConfigureAwait(false);
        }
    }

    private static async Task HandleConnectionAsync(NamedPipeServerStream connection, Action onActivate,
        CancellationToken cancellationToken)
    {
        try
        {
            // A client that connects but never writes must not block the next start for long.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RequestReadTimeout);

            var buffer = new byte[1];
            var read = await connection.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
            if (read != 1 || buffer[0] != ActivateRequest)
                return;

            buffer[0] = ActivateAcknowledged;
            await connection.WriteAsync(buffer, timeout.Token).ConfigureAwait(false);
            await connection.FlushAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // The client went away or never sent anything: nothing to activate.
            return;
        }
        finally
        {
            await DisposeQuietlyAsync(connection).ConfigureAwait(false);
        }

        try
        {
            onActivate();
        }
        catch (Exception ex)
        {
            // A failing activation must not stop the listener (or the editor).
            System.Diagnostics.Debug.WriteLine($"Single instance activation failed: {ex}");
        }
    }

    private NamedPipeServerStream CreateServer() =>
        new(_pipeName, PipeDirection.InOut, MaxServerInstances, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private NamedPipeServerStream? TryCreateServer()
    {
        try
        {
            return CreateServer();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The loop creates it again before the next accept.
            return null;
        }
    }

    private static async ValueTask DisposeQuietlyAsync(NamedPipeServerStream? server)
    {
        if (server is null)
            return;

        try
        {
            await server.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Closing a broken pipe; nothing to do.
        }
    }

    private static async Task<bool> DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private static int ToMilliseconds(TimeSpan timeout) => (int)Math.Clamp(timeout.TotalMilliseconds, 0, int.MaxValue);

    private static TimeSpan Remaining(TimeSpan timeout, Stopwatch elapsed)
    {
        var remaining = timeout - elapsed.Elapsed;
        // Leave the running instance a moment to answer even when connecting used up the whole timeout.
        return remaining < MinimumReplyWait ? MinimumReplyWait : remaining;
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
