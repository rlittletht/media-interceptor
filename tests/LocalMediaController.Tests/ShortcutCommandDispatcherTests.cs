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

        using var dispatcher = new ShortcutCommandDispatcher(launcher, diagnostics.Add);
        var queued = dispatcher.TryQueue("Win+A", "notepad.exe");

        Assert.True(queued);
        Assert.True(launched.Wait(TimeSpan.FromSeconds(2)));
        Assert.Contains(diagnostics, line => line.Contains("ExecutionQueued", StringComparison.Ordinal));
        Assert.Contains(diagnostics, line => line.Contains("LaunchSucceeded", StringComparison.Ordinal));
    }

    [Fact]
    public void TryQueue_ReturnsFalseAfterDispose()
    {
        var launcher = new FakeLauncher(_ => new ShortcutLaunchResult(true, 1, null));
        var diagnostics = new List<string>();
        var dispatcher = new ShortcutCommandDispatcher(launcher, diagnostics.Add);

        dispatcher.Dispose();
        var queued = dispatcher.TryQueue("Win+A", "notepad.exe");

        Assert.False(queued);
    }

    private sealed class FakeLauncher(Func<string, ShortcutLaunchResult> launch) : IShortcutProcessLauncher
    {
        public ShortcutLaunchResult Launch(string commandLine)
        {
            return launch(commandLine);
        }
    }
}
