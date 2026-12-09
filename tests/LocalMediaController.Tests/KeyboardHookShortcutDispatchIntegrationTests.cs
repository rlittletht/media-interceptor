using LocalMediaController.Core;

namespace LocalMediaController.Tests;

public sealed class KeyboardHookShortcutDispatchIntegrationTests
{
    [Fact]
    public void RecognizedAndSuppressedShortcut_CanBeMappedAndQueuedExactlyOnce()
    {
        var launched = 0;
        var launchSignal = new ManualResetEventSlim(false);
        var launcher = new FakeLauncher(_ =>
        {
            Interlocked.Increment(ref launched);
            launchSignal.Set();
            return new ShortcutLaunchResult(true, 99, null);
        });
        var diagnostics = new List<string>();
        using var dispatcher = new ShortcutCommandDispatcher(launcher, diagnostics.Add);

        var validation = ShortcutMappingValidator.Validate([new ShortcutMappingDraft(0, "e", "notepad.exe")]);
        var snapshot = new ShortcutMappingSnapshot(validation.ValidMappings);

        var machine = new WindowsShortcutCaptureStateMachine();
        _ = machine.Process(new WindowsShortcutCaptureInput(0x5B, 0, false, false, true, false, true, true, false)); // LWin down
        var recognized = machine.Process(new WindowsShortcutCaptureInput(0x45, 0, false, false, true, false, true, true, false)); // E down

        Assert.Equal("Win+E", recognized.RecognizedShortcutName);
        Assert.True(recognized.ShouldSuppress);

        var parsedState = ShortcutRecognizer.TryCreatePhysicalState(recognized.ModifierState, out var physicalState);
        var parsedPrimary = ShortcutRecognizer.TryGetPrimaryVirtualKey(recognized.RecognizedShortcutName!, out var primaryVk);
        Assert.True(parsedState);
        Assert.True(parsedPrimary);

        var mapping = snapshot.FindMatch(primaryVk, physicalState);
        Assert.NotNull(mapping);

        var queued = dispatcher.TryQueue(recognized.RecognizedShortcutName!, mapping.CommandText, "test-corr-1");
        Assert.True(queued);
        Assert.True(launchSignal.Wait(TimeSpan.FromSeconds(2)));
        Assert.Equal(1, launched);
    }

    [Fact]
    public void ImplicitWindowsModifier_DoesNotPreventMatching()
    {
        var validation = ShortcutMappingValidator.Validate([new ShortcutMappingDraft(0, "e", "notepad.exe")]);
        var snapshot = new ShortcutMappingSnapshot(validation.ValidMappings);

        var parsed = ShortcutRecognizer.TryCreatePhysicalState("LWin", out var physicalState);
        var primaryParsed = ShortcutRecognizer.TryGetPrimaryVirtualKey("Win+E", out var primaryVk);
        var match = snapshot.FindMatch(primaryVk, physicalState);

        Assert.True(parsed);
        Assert.True(primaryParsed);
        Assert.NotNull(match);
        Assert.Equal("e", match.ShortcutText);
    }

    [Fact]
    public void UnmappedRecognizedShortcut_RemainsSuppressedWithoutLaunch()
    {
        var launched = 0;
        var launcher = new FakeLauncher(_ =>
        {
            Interlocked.Increment(ref launched);
            return new ShortcutLaunchResult(true, 1, null);
        });

        using var dispatcher = new ShortcutCommandDispatcher(launcher, _ => { });
        var validation = ShortcutMappingValidator.Validate([new ShortcutMappingDraft(0, "^1", "calc.exe")]);
        var snapshot = new ShortcutMappingSnapshot(validation.ValidMappings);

        var machine = new WindowsShortcutCaptureStateMachine();
        _ = machine.Process(new WindowsShortcutCaptureInput(0x5B, 0, false, false, true, false, true, true, false)); // LWin down
        var recognized = machine.Process(new WindowsShortcutCaptureInput(0x45, 0, false, false, true, false, true, true, false)); // E down

        Assert.True(recognized.ShouldSuppress);
        Assert.Equal("Win+E", recognized.RecognizedShortcutName);

        var parsedState = ShortcutRecognizer.TryCreatePhysicalState(recognized.ModifierState, out var modifiers);
        var parsedPrimary = ShortcutRecognizer.TryGetPrimaryVirtualKey(recognized.RecognizedShortcutName!, out var primaryVk);
        Assert.True(parsedState);
        Assert.True(parsedPrimary);

        var mapping = snapshot.FindMatch(primaryVk, modifiers);
        Assert.Null(mapping);
        Assert.Equal(0, launched);
    }

    private sealed class FakeLauncher(Func<string, ShortcutLaunchResult> launch) : IShortcutProcessLauncher
    {
        public ShortcutLaunchResult Launch(string commandLine)
        {
            return launch(commandLine);
        }
    }
}
