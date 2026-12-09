using LocalMediaController.Core;

namespace LocalMediaController.Tests;

public sealed class ShortcutCommandDispatcherTests
{
    [Fact]
    public void TryQueue_DispatchesCommandAsynchronously()
    {
        var launched = new ManualResetEventSlim(false);
        var launcher = new FakeLauncher(_ =>
        {
            launched.Set();
            return new ShortcutLaunchResult(true, 1234, null);
        });
        var diagnostics = new List<string>();
        var events = new List<ShortcutCommandDispatchEvent>();

        using var dispatcher = new ShortcutCommandDispatcher(launcher, diagnostics.Add, events.Add);
        var queued = dispatcher.TryQueue("Win+A", "notepad.exe", "corr-1");

        Assert.True(queued);
        Assert.True(launched.Wait(TimeSpan.FromSeconds(2)));
        Assert.Contains(diagnostics, line => line.Contains("CommandQueued", StringComparison.Ordinal));
        Assert.Contains(diagnostics, line => line.Contains("ProcessLaunchSucceeded", StringComparison.Ordinal));
        Assert.Contains(events, e => e.Stage == ShortcutCommandDispatchStage.DispatcherReceived && e.CorrelationId == "corr-1");
        Assert.Contains(events, e => e.Stage == ShortcutCommandDispatchStage.CommandDequeued && e.CorrelationId == "corr-1");
        Assert.Contains(events, e => e.Stage == ShortcutCommandDispatchStage.ProcessLaunchAttempted && e.CorrelationId == "corr-1");
        Assert.Contains(events, e => e.Stage == ShortcutCommandDispatchStage.ProcessLaunchSucceeded && e.CorrelationId == "corr-1");
    }

    [Fact]
    public void TryQueue_ReturnsFalseAfterDispose()
    {
        var launcher = new FakeLauncher(_ => new ShortcutLaunchResult(true, 1, null));
        var diagnostics = new List<string>();
        var dispatcher = new ShortcutCommandDispatcher(launcher, diagnostics.Add);

        dispatcher.Dispose();
        var queued = dispatcher.TryQueue("Win+A", "notepad.exe", "corr-2");

        Assert.False(queued);
    }

    [Fact]
    public void TryQueue_FailurePath_EmitsFailedLaunchEvent()
    {
        var launcher = new FakeLauncher(_ => new ShortcutLaunchResult(false, null, "boom"));
        var diagnostics = new List<string>();
        var events = new List<ShortcutCommandDispatchEvent>();

        using var dispatcher = new ShortcutCommandDispatcher(launcher, diagnostics.Add, events.Add);
        var queued = dispatcher.TryQueue("Win+E", "bad.exe", "corr-3");

        Assert.True(queued);
        SpinWait.SpinUntil(() => events.Any(e => e.Stage == ShortcutCommandDispatchStage.ProcessLaunchFailed), TimeSpan.FromSeconds(2));
        Assert.Contains(events, e => e.Stage == ShortcutCommandDispatchStage.ProcessLaunchFailed && e.CorrelationId == "corr-3" && e.Error == "boom");
        Assert.Contains(diagnostics, line => line.Contains("ProcessLaunchFailed", StringComparison.Ordinal));
    }

    private sealed class FakeLauncher(Func<string, ShortcutLaunchResult> launch) : IShortcutProcessLauncher
    {
        public ShortcutLaunchResult Launch(string commandLine)
        {
            return launch(commandLine);
        }
    }
}
