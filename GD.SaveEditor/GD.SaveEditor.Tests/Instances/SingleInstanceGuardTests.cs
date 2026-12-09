using System.IO.Pipes;
using GD.SaveEditor.Services.Instances;
using GD.SaveEditor.Tests.Support;

namespace GD.SaveEditor.Tests.Instances;

public sealed class SingleInstanceGuardTests : IDisposable
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

    private readonly TempFolder _folder = new();
    private readonly string _pipeName = "GD.SaveEditor.Tests." + Guid.NewGuid().ToString("N");

    public void Dispose() => _folder.Dispose();

    private string LockFile => _folder.Combine("instance.lock");

    [Fact]
    public void TryAcquire_RefusesASecondInstanceWhileTheFirstRuns()
    {
        using var first = SingleInstanceGuard.TryAcquire(LockFile, _pipeName);
        Assert.NotNull(first);

        Assert.Null(SingleInstanceGuard.TryAcquire(LockFile, _pipeName));
    }

    [Fact]
    public void TryAcquire_SucceedsAgainOnceTheFirstInstanceEnded()
    {
        var first = SingleInstanceGuard.TryAcquire(LockFile, _pipeName);
        Assert.NotNull(first);
        first.Dispose();

        using var second = SingleInstanceGuard.TryAcquire(LockFile, _pipeName);
        Assert.NotNull(second);
    }

    [Fact]
    public void TryAcquire_CreatesTheLockFolder()
    {
        var lockFile = _folder.Combine("nested", "folder", "instance.lock");

        using var guard = SingleInstanceGuard.TryAcquire(lockFile, _pipeName);

        Assert.NotNull(guard);
        Assert.True(File.Exists(lockFile));
    }

    [Fact]
    public void TryAcquire_KeepsDifferentLockFilesApart()
    {
        using var first = SingleInstanceGuard.TryAcquire(LockFile, _pipeName);
        using var other = SingleInstanceGuard.TryAcquire(_folder.Combine("other.lock"), _pipeName + "x");

        Assert.NotNull(first);
        Assert.NotNull(other);
    }

    [Fact]
    public async Task TrySignalRunningInstance_ActivatesTheRunningInstance()
    {
        using var guard = SingleInstanceGuard.TryAcquire(LockFile, _pipeName)!;
        var activated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        guard.StartListening(() => activated.TrySetResult());

        Assert.True(SingleInstanceGuard.TrySignalRunningInstance(_pipeName, WaitTimeout));
        await activated.Task.WaitAsync(WaitTimeout);
    }

    [Fact]
    public async Task TrySignalRunningInstance_EveryLaterStartActivatesAgain()
    {
        using var guard = SingleInstanceGuard.TryAcquire(LockFile, _pipeName)!;
        var count = 0;
        var thirdActivation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        guard.StartListening(() =>
        {
            if (Interlocked.Increment(ref count) == 3)
                thirdActivation.TrySetResult();
        });

        for (var i = 0; i < 3; i++)
            Assert.True(SingleInstanceGuard.TrySignalRunningInstance(_pipeName, WaitTimeout));

        await thirdActivation.Task.WaitAsync(WaitTimeout);
        Assert.Equal(3, Volatile.Read(ref count));
    }

    [Fact]
    public async Task StartListening_TwiceKeepsOneListener()
    {
        using var guard = SingleInstanceGuard.TryAcquire(LockFile, _pipeName)!;
        var first = 0;
        var second = 0;
        var activated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        guard.StartListening(() =>
        {
            Interlocked.Increment(ref first);
            activated.TrySetResult();
        });
        guard.StartListening(() => Interlocked.Increment(ref second));

        Assert.True(SingleInstanceGuard.TrySignalRunningInstance(_pipeName, WaitTimeout));
        await activated.Task.WaitAsync(WaitTimeout);

        Assert.Equal(1, Volatile.Read(ref first));
        Assert.Equal(0, Volatile.Read(ref second));
    }

    [Fact]
    public async Task StartListening_AFailingCallbackDoesNotStopTheListener()
    {
        using var guard = SingleInstanceGuard.TryAcquire(LockFile, _pipeName)!;
        var count = 0;
        var secondActivation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        guard.StartListening(() =>
        {
            if (Interlocked.Increment(ref count) == 1)
                throw new InvalidOperationException("window is gone");
            secondActivation.TrySetResult();
        });

        Assert.True(SingleInstanceGuard.TrySignalRunningInstance(_pipeName, WaitTimeout));
        Assert.True(SingleInstanceGuard.TrySignalRunningInstance(_pipeName, WaitTimeout));

        await secondActivation.Task.WaitAsync(WaitTimeout);
    }

    [Fact]
    public async Task TrySignalRunningInstance_StartsInQuickSuccessionAreAllActivated()
    {
        // Several starts at once: none may be lost while the listener handles another one.
        using var guard = SingleInstanceGuard.TryAcquire(LockFile, _pipeName)!;
        const int starts = 5;
        var count = 0;
        var allActivated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        guard.StartListening(() =>
        {
            if (Interlocked.Increment(ref count) == starts)
                allActivated.TrySetResult();
        });

        var results = await Task.WhenAll(Enumerable.Range(0, starts)
            .Select(_ => Task.Run(() => SingleInstanceGuard.TrySignalRunningInstance(_pipeName, WaitTimeout))));

        Assert.All(results, result => Assert.True(result));
        await allActivated.Task.WaitAsync(WaitTimeout);
        Assert.Equal(starts, Volatile.Read(ref count));
    }

    [Fact]
    public async Task StartListening_AClientThatSendsNothingDoesNotBlockLaterStarts()
    {
        using var guard = SingleInstanceGuard.TryAcquire(LockFile, _pipeName)!;
        var activated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        guard.StartListening(() => activated.TrySetResult());

        await using var silent = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await silent.ConnectAsync((int)WaitTimeout.TotalMilliseconds);

        Assert.True(SingleInstanceGuard.TrySignalRunningInstance(_pipeName, WaitTimeout));
        await activated.Task.WaitAsync(WaitTimeout);
    }

    [Fact]
    public async Task TrySignalRunningInstance_ReturnsFalseWhenTheRequestIsNotConfirmed()
    {
        // Something listens on the pipe but never answers.
        await using var server = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var accepted = server.WaitForConnectionAsync();

        Assert.False(SingleInstanceGuard.TrySignalRunningInstance(_pipeName, TimeSpan.FromMilliseconds(500)));
        await accepted.WaitAsync(WaitTimeout);
    }

    [Fact]
    public void TrySignalRunningInstance_ReturnsFalseWhenNoInstanceListens()
    {
        Assert.False(SingleInstanceGuard.TrySignalRunningInstance(_pipeName, TimeSpan.FromMilliseconds(200)));
    }

    [Fact]
    public void TrySignalRunningInstance_ReturnsFalseOnceTheInstanceEnded()
    {
        var guard = SingleInstanceGuard.TryAcquire(LockFile, _pipeName)!;
        guard.StartListening(() => { });
        guard.Dispose();

        Assert.False(SingleInstanceGuard.TrySignalRunningInstance(_pipeName, TimeSpan.FromMilliseconds(200)));
    }

    [Fact]
    public void StartListening_AfterDisposeThrows()
    {
        var guard = SingleInstanceGuard.TryAcquire(LockFile, _pipeName)!;
        guard.Dispose();
        guard.Dispose(); // a second dispose is harmless

        Assert.Throws<ObjectDisposedException>(() => guard.StartListening(() => { }));
    }

    [Theory]
    [InlineData("igor", "igor")]
    [InlineData("Igor Babayan", "IgorBabayan")]
    [InlineData(@"DOMAIN\omega", "DOMAINomega")]
    [InlineData("Ігор", "user")]
    [InlineData("", "user")]
    public void SanitizeForPipe_KeepsAsciiLettersAndDigits(string userName, string expected)
    {
        Assert.Equal(expected, SingleInstanceGuard.SanitizeForPipe(userName));
    }

    [Fact]
    public void SanitizeForPipe_LimitsTheLength()
    {
        Assert.Equal(32, SingleInstanceGuard.SanitizeForPipe(new string('a', 100)).Length);
    }

    [Fact]
    public void DefaultPipeName_IsPerUser()
    {
        Assert.Equal("GD.SaveEditor." + SingleInstanceGuard.SanitizeForPipe(Environment.UserName),
            SingleInstanceGuard.DefaultPipeName);
    }
}
