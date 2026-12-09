using LocalMediaController.Core;

namespace LocalMediaController.Tests;

public sealed class WindowsShortcutCaptureStateMachineTests
{
    [Fact]
    public void LeftWindowsKeyFirstRecognizesShortcut()
    {
        var machine = new WindowsShortcutCaptureStateMachine();

        var winDown = ProcessDown(machine, 0x5B);
        var eDown = ProcessDown(machine, 0x45);

        Assert.True(winDown.ShouldSuppress);
        Assert.True(eDown.ShouldSuppress);
        Assert.Equal("Win+E", eDown.RecognizedShortcutName);
    }

    [Fact]
    public void RightWindowsKeyFirstRecognizesShortcut()
    {
        var machine = new WindowsShortcutCaptureStateMachine();

        _ = ProcessDown(machine, 0x5C);
        var f12 = ProcessDown(machine, 0x7B);

        Assert.Equal("Win+F12", f12.RecognizedShortcutName);
    }

    [Fact]
    public void CtrlBeforeWindowsDoesNotCapture()
    {
        var machine = new WindowsShortcutCaptureStateMachine();

        _ = ProcessDown(machine, 0xA2);
        var winDown = ProcessDown(machine, 0x5B);
        var oneDown = ProcessDown(machine, 0x31);

        Assert.False(winDown.ShouldSuppress);
        Assert.Equal("WindowsKeyNotFirst", winDown.Reason);
        Assert.Null(oneDown.RecognizedShortcutName);
    }

    [Fact]
    public void ShiftBeforeWindowsDoesNotCapture()
    {
        var machine = new WindowsShortcutCaptureStateMachine();

        _ = ProcessDown(machine, 0xA0);
        var winDown = ProcessDown(machine, 0x5B);

        Assert.False(winDown.ShouldSuppress);
        Assert.Equal("WindowsKeyNotFirst", winDown.Reason);
    }

    [Fact]
    public void AltBeforeWindowsDoesNotCapture()
    {
        var machine = new WindowsShortcutCaptureStateMachine();

        _ = ProcessDown(machine, 0xA4);
        var winDown = ProcessDown(machine, 0x5B);

        Assert.False(winDown.ShouldSuppress);
        Assert.Equal("WindowsKeyNotFirst", winDown.Reason);
    }

    [Fact]
    public void AdditionalModifiersAfterWindowsAreIncluded()
    {
        var machine = new WindowsShortcutCaptureStateMachine();

        _ = ProcessDown(machine, 0x5B);
        _ = ProcessDown(machine, 0xA2);
        _ = ProcessDown(machine, 0xA4);
        var f12 = ProcessDown(machine, 0x7B);

        Assert.Equal("Win+Ctrl+Alt+F12", f12.RecognizedShortcutName);
    }

    [Fact]
    public void WindowsOnlyPressSuppressesWithoutRecognition()
    {
        var machine = new WindowsShortcutCaptureStateMachine();

        var winDown = ProcessDown(machine, 0x5B);
        var winUp = ProcessUp(machine, 0x5B);

        Assert.True(winDown.ShouldSuppress);
        Assert.True(winUp.ShouldSuppress);
        Assert.Null(winDown.RecognizedShortcutName);
        Assert.Equal(ShortcutCaptureState.Idle, winUp.StateAfter);
    }

    [Fact]
    public void MultiplePrimaryKeysRecognizedWhileWindowsHeld()
    {
        var machine = new WindowsShortcutCaptureStateMachine();

        _ = ProcessDown(machine, 0x5B);
        var oneDown = ProcessDown(machine, 0x31);
        _ = ProcessUp(machine, 0x31);
        var twoDown = ProcessDown(machine, 0x32);

        Assert.Equal("Win+1", oneDown.RecognizedShortcutName);
        Assert.Equal("Win+2", twoDown.RecognizedShortcutName);
        Assert.Equal(2, twoDown.RecognitionCount);
    }

    [Fact]
    public void ModifierChangesBetweenPrimaryKeysAffectsSubsequentShortcut()
    {
        var machine = new WindowsShortcutCaptureStateMachine();

        _ = ProcessDown(machine, 0x5B);
        var first = ProcessDown(machine, 0x31);
        _ = ProcessUp(machine, 0x31);
        _ = ProcessDown(machine, 0xA2);
        var second = ProcessDown(machine, 0x32);

        Assert.Equal("Win+1", first.RecognizedShortcutName);
        Assert.Equal("Win+Ctrl+2", second.RecognizedShortcutName);
    }

    [Fact]
    public void AutoRepeatDoesNotCreateAdditionalRecognition()
    {
        var machine = new WindowsShortcutCaptureStateMachine();

        _ = ProcessDown(machine, 0x5B);
        var first = ProcessDown(machine, 0x45);
        var repeat = ProcessDown(machine, 0x45, alreadyDown: true);

        Assert.Equal("Win+E", first.RecognizedShortcutName);
        Assert.Null(repeat.RecognizedShortcutName);
        Assert.Equal("SuppressedRepeat", repeat.Reason);
        Assert.Equal(1, repeat.RecognitionCount);
    }

    [Fact]
    public void BothWindowsKeysHeldStillAllowsRecognition()
    {
        var machine = new WindowsShortcutCaptureStateMachine();

        _ = ProcessDown(machine, 0x5B);
        _ = ProcessDown(machine, 0x5C);
        var n1 = ProcessDown(machine, 0x61);

        Assert.Equal("Win+NumPad1", n1.RecognizedShortcutName);
    }

    [Fact]
    public void WindowsReleasedBeforePrimaryStillDrainsSuppressedKeyUp()
    {
        var machine = new WindowsShortcutCaptureStateMachine();

        _ = ProcessDown(machine, 0x5B);
        _ = ProcessDown(machine, 0x45);
        var winUp = ProcessUp(machine, 0x5B);
        var eUp = ProcessUp(machine, 0x45);

        Assert.True(winUp.ShouldSuppress);
        Assert.True(eUp.ShouldSuppress);
        Assert.Equal(ShortcutCaptureState.Idle, eUp.StateAfter);
    }

    [Fact]
    public void PrimaryReleasedBeforeWindowsStillSuppressesBothUps()
    {
        var machine = new WindowsShortcutCaptureStateMachine();

        _ = ProcessDown(machine, 0x5B);
        _ = ProcessDown(machine, 0x45);
        var eUp = ProcessUp(machine, 0x45);
        var winUp = ProcessUp(machine, 0x5B);

        Assert.True(eUp.ShouldSuppress);
        Assert.True(winUp.ShouldSuppress);
    }

    [Fact]
    public void ModifierReleasedAfterWindowsIsSuppressedIfCaptured()
    {
        var machine = new WindowsShortcutCaptureStateMachine();

        _ = ProcessDown(machine, 0x5B);
        _ = ProcessDown(machine, 0xA2);
        _ = ProcessDown(machine, 0x45);
        _ = ProcessUp(machine, 0x5B);
        var ctrlUp = ProcessUp(machine, 0xA2);

        Assert.True(ctrlUp.ShouldSuppress);
    }

    [Fact]
    public void EligibilityLossDuringCaptureStopsNewRecognitionAndDrainsUps()
    {
        var machine = new WindowsShortcutCaptureStateMachine();

        _ = ProcessDown(machine, 0x5B);
        _ = ProcessDown(machine, 0x45);
        var ineligibleKey = ProcessDown(machine, 0x46, eligible: false);
        var fUp = ProcessUp(machine, 0x46, eligible: false);

        Assert.False(ineligibleKey.ShouldSuppress);
        Assert.Equal(ShortcutCaptureState.Draining, ineligibleKey.StateAfter);
        Assert.False(fUp.ShouldSuppress);

        var eUp = ProcessUp(machine, 0x45, eligible: false);
        var winUp = ProcessUp(machine, 0x5B, eligible: false);
        Assert.True(eUp.ShouldSuppress);
        Assert.True(winUp.ShouldSuppress);
    }

    [Fact]
    public void CaptureDisabledDuringCaptureStopsNewRecognitionAndDrainsUps()
    {
        var machine = new WindowsShortcutCaptureStateMachine();

        _ = ProcessDown(machine, 0x5B);
        _ = ProcessDown(machine, 0x45);
        var disabledKey = ProcessDown(machine, 0x47, enabled: false);

        Assert.False(disabledKey.ShouldSuppress);
        Assert.Equal(ShortcutCaptureState.Draining, disabledKey.StateAfter);

        var eUp = ProcessUp(machine, 0x45, enabled: false);
        var winUp = ProcessUp(machine, 0x5B, enabled: false);
        Assert.True(eUp.ShouldSuppress);
        Assert.True(winUp.ShouldSuppress);
    }

    [Fact]
    public void IneligibleForegroundDoesNotStartCapture()
    {
        var machine = new WindowsShortcutCaptureStateMachine();

        var winDown = ProcessDown(machine, 0x5B, eligible: false);
        Assert.False(winDown.ShouldSuppress);
        Assert.Equal("CaptureIneligible", winDown.Reason);
    }

    [Fact]
    public void InjectedEventCannotStartCapture()
    {
        var machine = new WindowsShortcutCaptureStateMachine();

        var winDown = ProcessDown(machine, 0x5B, injected: true);
        Assert.False(winDown.ShouldSuppress);
        Assert.Equal("InjectedWinCannotStart", winDown.Reason);
    }

    [Fact]
    public void NumpadAndTopRowDigitsAreDistinct()
    {
        var machine = new WindowsShortcutCaptureStateMachine();

        _ = ProcessDown(machine, 0x5B);
        var topRow = ProcessDown(machine, 0x31);
        _ = ProcessUp(machine, 0x31);
        var numPad = ProcessDown(machine, 0x61);

        Assert.Equal("Win+1", topRow.RecognizedShortcutName);
        Assert.Equal("Win+NumPad1", numPad.RecognizedShortcutName);
    }

    [Fact]
    public void MediaKeysRemainIndependentAndDoNotAffectCaptureState()
    {
        var machine = new WindowsShortcutCaptureStateMachine();

        var mediaDown = machine.Process(new WindowsShortcutCaptureInput(
            VirtualKey: 0xAF,
            ScanCode: 0,
            IsExtended: false,
            IsInjected: false,
            IsKeyDown: true,
            IsKeyUp: false,
            CaptureEnabled: true,
            IsEligible: true,
            IsMediaVirtualKey: true));

        Assert.False(mediaDown.ShouldSuppress);
        Assert.Equal(ShortcutCaptureState.Idle, mediaDown.StateAfter);
    }

    [Fact]
    public void SnapshotReportsActiveCaptureAndSuppressedKeys()
    {
        var machine = new WindowsShortcutCaptureStateMachine();

        _ = ProcessDown(machine, 0x5B);
        _ = ProcessDown(machine, 0x45);
        var snapshot = machine.Snapshot;

        Assert.True(snapshot.HasSuppressedKeys);
        Assert.True(snapshot.IsCaptureActiveOrDraining);
    }

    [Fact]
    public void SnapshotClearsActiveFlagsAfterSuppressedReleasesDrain()
    {
        var machine = new WindowsShortcutCaptureStateMachine();

        _ = ProcessDown(machine, 0x5B);
        _ = ProcessDown(machine, 0x45);
        _ = ProcessUp(machine, 0x45);
        _ = ProcessUp(machine, 0x5B);

        var snapshot = machine.Snapshot;
        Assert.False(snapshot.HasSuppressedKeys);
        Assert.False(snapshot.IsCaptureActiveOrDraining);
        Assert.Equal(ShortcutCaptureState.Idle, snapshot.State);
    }

    private static WindowsShortcutCaptureResult ProcessDown(
        WindowsShortcutCaptureStateMachine machine,
        uint vk,
        bool eligible = true,
        bool enabled = true,
        bool injected = false,
        bool alreadyDown = false,
        uint scanCode = 0,
        bool isExtended = false)
    {
        if (alreadyDown)
        {
            _ = machine.Process(new WindowsShortcutCaptureInput(
                VirtualKey: vk,
                ScanCode: scanCode,
                IsExtended: isExtended,
                IsInjected: injected,
                IsKeyDown: true,
                IsKeyUp: false,
                CaptureEnabled: enabled,
                IsEligible: eligible,
                IsMediaVirtualKey: false));
        }

        return machine.Process(new WindowsShortcutCaptureInput(
            VirtualKey: vk,
            ScanCode: scanCode,
            IsExtended: isExtended,
            IsInjected: injected,
            IsKeyDown: true,
            IsKeyUp: false,
            CaptureEnabled: enabled,
            IsEligible: eligible,
            IsMediaVirtualKey: false));
    }

    private static WindowsShortcutCaptureResult ProcessUp(
        WindowsShortcutCaptureStateMachine machine,
        uint vk,
        bool eligible = true,
        bool enabled = true)
    {
        return machine.Process(new WindowsShortcutCaptureInput(
            VirtualKey: vk,
            ScanCode: 0,
            IsExtended: false,
            IsInjected: false,
            IsKeyDown: false,
            IsKeyUp: true,
            CaptureEnabled: enabled,
            IsEligible: eligible,
            IsMediaVirtualKey: false));
    }
}
