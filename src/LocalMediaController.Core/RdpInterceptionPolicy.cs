namespace LocalMediaController.Core;

public readonly record struct RdpInterceptionSnapshot(
    string ForegroundProcessName,
    int ForegroundProcessId,
    nint ForegroundWindowHandle,
    nint RootWindowHandle,
    string RootClassName,
    uint WindowStyle,
    uint WindowExStyle,
    bool IsZoomed,
    bool IsIconic,
    bool IsRdpProcess,
    bool IsFullScreen,
    string FullScreenReason,
    bool Eligible,
    string EligibilityReason,
    bool HasWindowBounds,
    int WindowLeft,
    int WindowTop,
    int WindowRight,
    int WindowBottom,
    bool HasExtendedFrameBounds,
    int ExtendedFrameLeft,
    int ExtendedFrameTop,
    int ExtendedFrameRight,
    int ExtendedFrameBottom,
    int MonitorLeft,
    int MonitorTop,
    int MonitorRight,
    int MonitorBottom,
    int MonitorWorkLeft,
    int MonitorWorkTop,
    int MonitorWorkRight,
    int MonitorWorkBottom,
    bool SpansMultipleMonitors,
    int VirtualLeft,
    int VirtualTop,
    int VirtualRight,
    int VirtualBottom)
{
    public static readonly RdpInterceptionSnapshot Empty = new(
        string.Empty,
        0,
        0,
        0,
        string.Empty,
        0,
        0,
        false,
        false,
        false,
        false,
        "NoForegroundWindow",
        false,
        "NoForegroundWindow",
        false,
        0,
        0,
        0,
        0,
        false,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        false,
        0,
        0,
        0,
        0);
}

public readonly record struct RdpInterceptionPolicyInput(
    bool SuppressMediaKeysEnabled,
    bool RdpForegroundOnly,
    bool RequireFullScreenRdpWindow,
    bool IsTrackedMediaVirtualKey,
    RdpInterceptionSnapshot Snapshot);

public readonly record struct RdpInterceptionDecision(
    bool ShouldSuppress,
    bool ShouldDispatch,
    bool IsRdpForeground,
    bool IsEligible,
    string SuppressionReason,
    string DispatchReason);

public static class RdpInterceptionPolicy
{
    public static RdpInterceptionDecision Evaluate(RdpInterceptionPolicyInput input)
    {
        if (!input.IsTrackedMediaVirtualKey)
        {
            return new RdpInterceptionDecision(
                false,
                false,
                input.Snapshot.IsRdpProcess,
                input.Snapshot.Eligible,
                "NotMediaVirtualKey",
                "NotMediaVirtualKey");
        }

        if (!input.SuppressMediaKeysEnabled)
        {
            return new RdpInterceptionDecision(
                false,
                false,
                input.Snapshot.IsRdpProcess,
                input.Snapshot.Eligible,
                "SuppressionDisabled",
                "SuppressionDisabled");
        }

        if (!input.RdpForegroundOnly)
        {
            return new RdpInterceptionDecision(
                true,
                true,
                input.Snapshot.IsRdpProcess,
                true,
                "SuppressedGlobal",
                "DispatchGlobal");
        }

        if (!input.Snapshot.IsRdpProcess)
        {
            return new RdpInterceptionDecision(
                false,
                false,
                false,
                false,
                "ForegroundNotRdpClient",
                "ForegroundNotRdpClient");
        }

        if (!input.RequireFullScreenRdpWindow)
        {
            return new RdpInterceptionDecision(
                true,
                true,
                true,
                true,
                "SuppressedRdpForeground",
                "DispatchRdpForeground");
        }

        if (!input.Snapshot.IsFullScreen)
        {
            return new RdpInterceptionDecision(
                false,
                false,
                true,
                false,
                $"RdpNotFullScreen:{input.Snapshot.FullScreenReason}",
                $"RdpNotFullScreen:{input.Snapshot.FullScreenReason}");
        }

        if (!input.Snapshot.Eligible)
        {
            return new RdpInterceptionDecision(
                false,
                false,
                true,
                false,
                input.Snapshot.EligibilityReason,
                input.Snapshot.EligibilityReason);
        }

        return new RdpInterceptionDecision(
            true,
            true,
            true,
            true,
            "SuppressedRdpFullScreen",
            "DispatchRdpFullScreen");
    }
}
