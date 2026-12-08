using LocalMediaController.Core;

namespace LocalMediaController.Tests;

public sealed class RdpInterceptionPolicyTests
{
    [Fact]
    public void NonRdpForegroundIsIneligible()
    {
        var snapshot = CreateSnapshot(isRdp: false, isFullScreen: false, isIconic: false, fullScreenReason: "ForegroundNotRdpClient");
        var decision = Evaluate(snapshot, requireFullScreen: true);

        Assert.False(decision.ShouldSuppress);
        Assert.False(decision.ShouldDispatch);
        Assert.False(decision.IsEligible);
        Assert.Equal("ForegroundNotRdpClient", decision.SuppressionReason);
    }

    [Fact]
    public void NormalRdpWindowIsIneligible()
    {
        var snapshot = CreateSnapshot(isRdp: true, isFullScreen: false, isIconic: false, fullScreenReason: "BoundsDoNotMatchMonitor");
        var decision = Evaluate(snapshot, requireFullScreen: true);

        Assert.False(decision.ShouldSuppress);
        Assert.False(decision.ShouldDispatch);
        Assert.False(decision.IsEligible);
        Assert.StartsWith("RdpNotFullScreen", decision.SuppressionReason, StringComparison.Ordinal);
    }

    [Fact]
    public void MaximizedRdpWindowIsIneligible()
    {
        var snapshot = CreateSnapshot(isRdp: true, isFullScreen: false, isIconic: false, fullScreenReason: "ZoomedWithWorkAreaMatchingMonitor");
        var decision = Evaluate(snapshot, requireFullScreen: true);

        Assert.False(decision.ShouldSuppress);
        Assert.False(decision.ShouldDispatch);
        Assert.False(decision.IsEligible);
    }

    [Fact]
    public void MinimizedRdpWindowIsIneligible()
    {
        var snapshot = CreateSnapshot(isRdp: true, isFullScreen: false, isIconic: true, fullScreenReason: "WindowMinimized");
        var decision = Evaluate(snapshot, requireFullScreen: true);

        Assert.False(decision.ShouldSuppress);
        Assert.False(decision.ShouldDispatch);
        Assert.False(decision.IsEligible);
    }

    [Fact]
    public void FullScreenRdpWindowIsEligible()
    {
        var snapshot = CreateSnapshot(isRdp: true, isFullScreen: true, isIconic: false, fullScreenReason: "MatchesMonitorBoundsExtendedFrame");
        var decision = Evaluate(snapshot, requireFullScreen: true);

        Assert.True(decision.ShouldSuppress);
        Assert.True(decision.ShouldDispatch);
        Assert.True(decision.IsEligible);
        Assert.Equal("SuppressedRdpFullScreen", decision.SuppressionReason);
    }

    [Fact]
    public void FullScreenRequirementDisabledUsesForegroundOnlyBehavior()
    {
        var snapshot = CreateSnapshot(isRdp: true, isFullScreen: false, isIconic: false, fullScreenReason: "BoundsDoNotMatchMonitor");
        var decision = Evaluate(snapshot, requireFullScreen: false);

        Assert.True(decision.ShouldSuppress);
        Assert.True(decision.ShouldDispatch);
        Assert.True(decision.IsEligible);
        Assert.Equal("SuppressedRdpForeground", decision.SuppressionReason);
    }

    [Fact]
    public void FullScreenTransitionsChangeEligibilityWithoutForegroundChange()
    {
        var sameWindowNormal = CreateSnapshot(isRdp: true, isFullScreen: false, isIconic: false, fullScreenReason: "BoundsDoNotMatchMonitor");
        var sameWindowFullScreen = sameWindowNormal with
        {
            IsFullScreen = true,
            FullScreenReason = "MatchesMonitorBoundsExtendedFrame",
            Eligible = true,
            EligibilityReason = "EligibleRdpFullScreen"
        };

        var first = Evaluate(sameWindowNormal, requireFullScreen: true);
        var second = Evaluate(sameWindowFullScreen, requireFullScreen: true);

        Assert.False(first.ShouldSuppress);
        Assert.True(second.ShouldSuppress);
    }

    [Fact]
    public void SuppressionDisabledAlwaysDisablesInterception()
    {
        var snapshot = CreateSnapshot(isRdp: true, isFullScreen: true, isIconic: false, fullScreenReason: "MatchesMonitorBoundsExtendedFrame");
        var decision = RdpInterceptionPolicy.Evaluate(
            new RdpInterceptionPolicyInput(
                SuppressMediaKeysEnabled: false,
                RdpForegroundOnly: true,
                RequireFullScreenRdpWindow: true,
                IsTrackedMediaVirtualKey: true,
                Snapshot: snapshot));

        Assert.False(decision.ShouldSuppress);
        Assert.False(decision.ShouldDispatch);
        Assert.Equal("SuppressionDisabled", decision.SuppressionReason);
    }

    private static RdpInterceptionDecision Evaluate(RdpInterceptionSnapshot snapshot, bool requireFullScreen)
    {
        return RdpInterceptionPolicy.Evaluate(
            new RdpInterceptionPolicyInput(
                SuppressMediaKeysEnabled: true,
                RdpForegroundOnly: true,
                RequireFullScreenRdpWindow: requireFullScreen,
                IsTrackedMediaVirtualKey: true,
                Snapshot: snapshot));
    }

    private static RdpInterceptionSnapshot CreateSnapshot(bool isRdp, bool isFullScreen, bool isIconic, string fullScreenReason)
    {
        return new RdpInterceptionSnapshot(
            isRdp ? "msrdc" : "notepad",
            100,
            (nint)0x111,
            (nint)0x111,
            "Chrome_WidgetWin_0",
            0,
            0,
            false,
            isIconic,
            isRdp,
            isFullScreen,
            fullScreenReason,
            isRdp && !isIconic && isFullScreen,
            isRdp && !isIconic && isFullScreen ? "EligibleRdpFullScreen" : "Ineligible",
            true,
            0,
            0,
            100,
            100,
            true,
            0,
            0,
            100,
            100,
            0,
            0,
            100,
            100,
            0,
            0,
            100,
            90,
            false,
            0,
            0,
            100,
            100);
    }
}
