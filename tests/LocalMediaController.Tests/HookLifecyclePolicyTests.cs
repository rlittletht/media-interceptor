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
            hookDemandEnabled: true,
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
        _ = state.EvaluateForegroundChange(true, true, true, new ForegroundSnapshot("msrdc", (nint)0x100, true, "EligibleRdpFullScreen"), 250);

        var decision = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            hookDemandEnabled: true,
            new ForegroundSnapshot("notepad", (nint)0x200, false, "ForegroundNotRdpClient"),
            delayMilliseconds: 250);

        Assert.False(decision.ScheduleReinstall);
        Assert.True(decision.CancelPendingReinstall);
        Assert.Equal("ForegroundNotRdp", decision.Reason);
    }

    [Fact]
    public void CancelsPendingWhenForegroundMovesToLocalMediaController()
    {
        var state = new HookLifecyclePolicyState();
        _ = state.EvaluateForegroundChange(true, true, true, new ForegroundSnapshot("msrdc", (nint)0x100, true, "EligibleRdpFullScreen"), 250);

        var decision = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            hookDemandEnabled: true,
            new ForegroundSnapshot("LocalMediaController", (nint)0x200, false, "ForegroundNotRdpClient"),
            delayMilliseconds: 250);

        Assert.False(decision.ScheduleReinstall);
        Assert.True(decision.CancelPendingReinstall);
        Assert.Equal("ForegroundNotRdp", decision.Reason);
    }

    [Fact]
    public void CoalescesDuplicateForegroundNotifications()
    {
        var state = new HookLifecyclePolicyState();
        _ = state.EvaluateForegroundChange(true, true, true, new ForegroundSnapshot("mstsc", (nint)0x1234, true, "EligibleRdpFullScreen"), 250);

        var decision = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            hookDemandEnabled: true,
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
        _ = state.EvaluateForegroundChange(true, true, true, new ForegroundSnapshot("mstsc", (nint)0x1234, true, "EligibleRdpFullScreen"), 250);
        state.MarkPendingConsumed();

        var decision = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            hookDemandEnabled: true,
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
        _ = state.EvaluateForegroundChange(true, true, true, new ForegroundSnapshot("mstsc", (nint)0x111, true, "EligibleRdpFullScreen"), 250);

        var decision = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            hookDemandEnabled: true,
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
        _ = state.EvaluateForegroundChange(true, true, true, new ForegroundSnapshot("msrdc", (nint)0x100, true, "EligibleRdpFullScreen"), 250);

        var decision = state.EvaluateForegroundChange(
            automaticManagementEnabled: false,
            keyboardHookEnabled: true,
            hookDemandEnabled: true,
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
            hookDemandEnabled: true,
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
            hookDemandEnabled: true,
            new ForegroundSnapshot("msrdc", (nint)0x100, false, "RdpNotFullScreen"),
            delayMilliseconds: 250);

        Assert.False(decision.ScheduleReinstall);
        Assert.False(decision.CancelPendingReinstall);
        Assert.Equal("ForegroundIneligible:RdpNotFullScreen", decision.Reason);
    }

    [Fact]
    public void HookDemandDisabledSkipsScheduling()
    {
        var state = new HookLifecyclePolicyState();

        var decision = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            hookDemandEnabled: false,
            new ForegroundSnapshot("msrdc", (nint)0x100, true, "EligibleRdpFullScreen"),
            delayMilliseconds: 250);

        Assert.False(decision.ScheduleReinstall);
        Assert.False(decision.CancelPendingReinstall);
        Assert.Equal("HookDemandDisabled", decision.Reason);
    }

    [Fact]
    public void HookDemandEnablingOnUnchangedEligibleForegroundSchedules()
    {
        var state = new HookLifecyclePolicyState();

        _ = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            hookDemandEnabled: false,
            new ForegroundSnapshot("msrdc", (nint)0x100, true, "EligibleRdpFullScreen"),
            delayMilliseconds: 250);

        var decision = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            hookDemandEnabled: true,
            new ForegroundSnapshot("msrdc", (nint)0x100, true, "EligibleRdpFullScreen"),
            delayMilliseconds: 250);

        Assert.True(decision.ScheduleReinstall);
        Assert.Equal("ScheduledDemandEnabled", decision.Reason);
    }

    [Fact]
    public void HookDemandDisablingCancelsPending()
    {
        var state = new HookLifecyclePolicyState();

        _ = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            hookDemandEnabled: true,
            new ForegroundSnapshot("msrdc", (nint)0x100, true, "EligibleRdpFullScreen"),
            delayMilliseconds: 250);

        var decision = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            hookDemandEnabled: false,
            new ForegroundSnapshot("msrdc", (nint)0x100, true, "EligibleRdpFullScreen"),
            delayMilliseconds: 250);

        Assert.False(decision.ScheduleReinstall);
        Assert.True(decision.CancelPendingReinstall);
        Assert.Equal("HookDemandDisabled", decision.Reason);
    }

    [Fact]
    public void IneligibleTransitionCancelsPending()
    {
        var state = new HookLifecyclePolicyState();

        _ = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            hookDemandEnabled: true,
            new ForegroundSnapshot("msrdc", (nint)0x100, true, "EligibleRdpFullScreen"),
            delayMilliseconds: 250);

        var decision = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            hookDemandEnabled: true,
            new ForegroundSnapshot("msrdc", (nint)0x100, false, "FullScreenRequired:MonitorBoundsMismatch"),
            delayMilliseconds: 250);

        Assert.False(decision.ScheduleReinstall);
        Assert.True(decision.CancelPendingReinstall);
        Assert.StartsWith("ForegroundIneligible:", decision.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void RepeatedUnchangedIneligibleStateDoesNotRepeatedlyCancel()
    {
        var state = new HookLifecyclePolicyState();

        _ = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            hookDemandEnabled: true,
            new ForegroundSnapshot("msrdc", (nint)0x100, true, "EligibleRdpFullScreen"),
            delayMilliseconds: 250);

        var first = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            hookDemandEnabled: true,
            new ForegroundSnapshot("msrdc", (nint)0x100, false, "FullScreenRequired:MonitorBoundsMismatch"),
            delayMilliseconds: 250);

        var second = state.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            hookDemandEnabled: true,
            new ForegroundSnapshot("msrdc", (nint)0x100, false, "FullScreenRequired:MonitorBoundsMismatch"),
            delayMilliseconds: 250);

        Assert.True(first.CancelPendingReinstall);
        Assert.False(second.CancelPendingReinstall);
        Assert.False(second.ScheduleReinstall);
    }
}
