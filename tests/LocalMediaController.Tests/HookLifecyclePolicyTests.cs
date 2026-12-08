using LocalMediaController.Core;

namespace LocalMediaController.Tests;

public sealed class HookLifecyclePolicyTests
{
    [Fact]
    public void SchedulesWhenRdpBecomesForeground()
    {
        var state = new HookLifecyclePolicyState();

        var decision = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            new ForegroundSnapshot("msrdc", (nint)0x100),
            delayMilliseconds: 250);

        Assert.True(decision.ScheduleReinstall);
        Assert.False(decision.CancelPendingReinstall);
        Assert.Equal("ScheduledRdpForeground", decision.Reason);
    }

    [Fact]
    public void CancelsPendingWhenForegroundMovesToNonRdp()
    {
        var state = new HookLifecyclePolicyState();
        _ = state.EvaluateForegroundChange(true, true, new ForegroundSnapshot("msrdc", (nint)0x100), 250);

        var decision = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            new ForegroundSnapshot("notepad", (nint)0x200),
            delayMilliseconds: 250);

        Assert.False(decision.ScheduleReinstall);
        Assert.True(decision.CancelPendingReinstall);
        Assert.Equal("ForegroundNotRdp", decision.Reason);
    }

    [Fact]
    public void CoalescesDuplicateForegroundNotifications()
    {
        var state = new HookLifecyclePolicyState();
        _ = state.EvaluateForegroundChange(true, true, new ForegroundSnapshot("mstsc", (nint)0x1234), 250);

        var decision = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            new ForegroundSnapshot("mstsc", (nint)0x1234),
            delayMilliseconds: 250);

        Assert.False(decision.ScheduleReinstall);
        Assert.False(decision.CancelPendingReinstall);
        Assert.Equal("CoalescedDuplicateForeground", decision.Reason);
    }

    [Fact]
    public void HandlesTransitionsBetweenDifferentRdpWindows()
    {
        var state = new HookLifecyclePolicyState();
        _ = state.EvaluateForegroundChange(true, true, new ForegroundSnapshot("mstsc", (nint)0x111), 250);

        var decision = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            new ForegroundSnapshot("mstsc", (nint)0x222),
            delayMilliseconds: 250);

        Assert.True(decision.ScheduleReinstall);
        Assert.True(decision.CancelPendingReinstall);
        Assert.Equal("RescheduledRdpForeground", decision.Reason);
    }

    [Fact]
    public void DisabledAutomaticManagementCancelsPending()
    {
        var state = new HookLifecyclePolicyState();
        _ = state.EvaluateForegroundChange(true, true, new ForegroundSnapshot("msrdc", (nint)0x100), 250);

        var decision = state.EvaluateForegroundChange(
            automaticManagementEnabled: false,
            keyboardHookEnabled: true,
            new ForegroundSnapshot("msrdc", (nint)0x100),
            delayMilliseconds: 250);

        Assert.False(decision.ScheduleReinstall);
        Assert.True(decision.CancelPendingReinstall);
        Assert.Equal("AutomaticManagementDisabled", decision.Reason);
    }

    [Fact]
    public void KeyboardHookDisabledSkipsScheduling()
    {
        var state = new HookLifecyclePolicyState();

        var decision = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: false,
            new ForegroundSnapshot("msrdc", (nint)0x100),
            delayMilliseconds: 250);

        Assert.False(decision.ScheduleReinstall);
        Assert.False(decision.CancelPendingReinstall);
        Assert.Equal("KeyboardHookDisabled", decision.Reason);
    }
}
