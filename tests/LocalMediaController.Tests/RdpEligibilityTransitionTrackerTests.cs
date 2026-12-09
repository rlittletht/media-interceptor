using LocalMediaController.Core;

namespace LocalMediaController.Tests;

public sealed class RdpEligibilityTransitionTrackerTests
{
    [Fact]
    public void FullScreenEntryWithoutRootChangeIsTransition()
    {
        var previous = new RdpEligibilityTransitionState(
            RootWindowHandle: (nint)0x100,
            Eligible: false,
            IsFullScreen: false,
            EligibilityReason: "FullScreenRequired:MonitorBoundsMismatch",
            ForegroundProcessId: 1234);
        var current = new RdpEligibilityTransitionState(
            RootWindowHandle: (nint)0x100,
            Eligible: true,
            IsFullScreen: true,
            EligibilityReason: "EligibleRdpFullScreen",
            ForegroundProcessId: 1234);

        Assert.True(RdpEligibilityTransitionTracker.IsTransition(previous.Key, current));
    }

    [Fact]
    public void FullScreenExitWithoutRootChangeIsTransition()
    {
        var previous = new RdpEligibilityTransitionState(
            RootWindowHandle: (nint)0x100,
            Eligible: true,
            IsFullScreen: true,
            EligibilityReason: "EligibleRdpFullScreen",
            ForegroundProcessId: 1234);
        var current = new RdpEligibilityTransitionState(
            RootWindowHandle: (nint)0x100,
            Eligible: false,
            IsFullScreen: false,
            EligibilityReason: "FullScreenRequired:MonitorBoundsMismatch",
            ForegroundProcessId: 1234);

        Assert.True(RdpEligibilityTransitionTracker.IsTransition(previous.Key, current));
    }

    [Fact]
    public void UnchangedEligibilityStateIsNotTransition()
    {
        var state = new RdpEligibilityTransitionState(
            RootWindowHandle: (nint)0x100,
            Eligible: true,
            IsFullScreen: true,
            EligibilityReason: "EligibleRdpFullScreen",
            ForegroundProcessId: 1234);

        Assert.False(RdpEligibilityTransitionTracker.IsTransition(state.Key, state));
    }

    [Fact]
    public void ProcessIdentityChangeIsTransition()
    {
        var previous = new RdpEligibilityTransitionState(
            RootWindowHandle: (nint)0x100,
            Eligible: true,
            IsFullScreen: true,
            EligibilityReason: "EligibleRdpFullScreen",
            ForegroundProcessId: 1234);
        var current = previous with { ForegroundProcessId = 9999 };

        Assert.True(RdpEligibilityTransitionTracker.IsTransition(previous.Key, current));
    }
}
