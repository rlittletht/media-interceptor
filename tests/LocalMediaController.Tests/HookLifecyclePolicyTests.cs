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
            new ForegroundSnapshot("msrdc", (nint)0x100, true, "EligibleRdpFullScreen"),
            delayMilliseconds: 250);

        Assert.True(decision.ScheduleReinstall);
        Assert.False(decision.CancelPendingReinstall);
        Assert.Equal("ScheduledRdpForeground", decision.Reason);
    }

    [Fact]
    public void CancelsPendingWhenForegroundMovesToNonRdp()
    {
        var state = new HookLifecyclePolicyState();
        _ = state.EvaluateForegroundChange(true, true, new ForegroundSnapshot("msrdc", (nint)0x100, true, "EligibleRdpFullScreen"), 250);

        var decision = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            new ForegroundSnapshot("notepad", (nint)0x200, false, "ForegroundNotRdpClient"),
            delayMilliseconds: 250);

        Assert.False(decision.ScheduleReinstall);
        Assert.True(decision.CancelPendingReinstall);
        Assert.Equal("ForegroundNotRdp", decision.Reason);
    }

    [Fact]
    public void CoalescesDuplicateForegroundNotifications()
    {
        var state = new HookLifecyclePolicyState();
        _ = state.EvaluateForegroundChange(true, true, new ForegroundSnapshot("mstsc", (nint)0x1234, true, "EligibleRdpFullScreen"), 250);

        var decision = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            new ForegroundSnapshot("mstsc", (nint)0x1234, true, "EligibleRdpFullScreen"),
            delayMilliseconds: 250);

        Assert.False(decision.ScheduleReinstall);
        Assert.False(decision.CancelPendingReinstall);
        Assert.Equal("CoalescedDuplicateForeground", decision.Reason);
    }

    [Fact]
    public void CoalescesUnchangedForegroundAfterPendingConsumed()
    {
        var state = new HookLifecyclePolicyState();
        _ = state.EvaluateForegroundChange(true, true, new ForegroundSnapshot("mstsc", (nint)0x1234, true, "EligibleRdpFullScreen"), 250);
        state.MarkPendingConsumed();

        var decision = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            new ForegroundSnapshot("mstsc", (nint)0x1234, true, "EligibleRdpFullScreen"),
            delayMilliseconds: 250);

        Assert.False(decision.ScheduleReinstall);
        Assert.False(decision.CancelPendingReinstall);
        Assert.Equal("CoalescedUnchangedForeground", decision.Reason);
    }

    [Fact]
    public void HandlesTransitionsBetweenDifferentRdpWindows()
    {
        var state = new HookLifecyclePolicyState();
        _ = state.EvaluateForegroundChange(true, true, new ForegroundSnapshot("mstsc", (nint)0x111, true, "EligibleRdpFullScreen"), 250);

        var decision = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            new ForegroundSnapshot("mstsc", (nint)0x222, true, "EligibleRdpFullScreen"),
            delayMilliseconds: 250);

        Assert.True(decision.ScheduleReinstall);
        Assert.True(decision.CancelPendingReinstall);
        Assert.Equal("RescheduledRdpForeground", decision.Reason);
    }

    [Fact]
    public void DisabledAutomaticManagementCancelsPending()
    {
        var state = new HookLifecyclePolicyState();
        _ = state.EvaluateForegroundChange(true, true, new ForegroundSnapshot("msrdc", (nint)0x100, true, "EligibleRdpFullScreen"), 250);

        var decision = state.EvaluateForegroundChange(
            automaticManagementEnabled: false,
            keyboardHookEnabled: true,
            new ForegroundSnapshot("msrdc", (nint)0x100, true, "EligibleRdpFullScreen"),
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
            new ForegroundSnapshot("msrdc", (nint)0x100, true, "EligibleRdpFullScreen"),
            delayMilliseconds: 250);

        Assert.False(decision.ScheduleReinstall);
        Assert.False(decision.CancelPendingReinstall);
        Assert.Equal("KeyboardHookDisabled", decision.Reason);
    }

    [Fact]
    public void IneligibleRdpWindowDoesNotSchedule()
    {
        var state = new HookLifecyclePolicyState();

        var decision = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            new ForegroundSnapshot("msrdc", (nint)0x100, false, "RdpNotFullScreen"),
            delayMilliseconds: 250);

        Assert.False(decision.ScheduleReinstall);
        Assert.False(decision.CancelPendingReinstall);
        Assert.Equal("ForegroundIneligible:RdpNotFullScreen", decision.Reason);
    }
}
