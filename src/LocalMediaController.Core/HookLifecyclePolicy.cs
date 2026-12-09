namespace LocalMediaController.Core;

public readonly record struct ForegroundSnapshot(string ProcessName, nint WindowHandle, bool IsInterceptionEligible, string EligibilityReason)
{
    public string Key => $"{ProcessName}:{WindowHandle:X}:eligible={IsInterceptionEligible}";

    public bool IsRdpClient => KeyboardHookSuppressionPolicy.IsRdpForegroundProcess(ProcessName);
}

public readonly record struct HookLifecycleDecision(
    bool ScheduleReinstall,
    bool CancelPendingReinstall,
    string Reason,
    ForegroundSnapshot Foreground,
    int DelayMilliseconds);

public sealed class HookLifecyclePolicyState
{
    private string? _lastForegroundKey;
    private bool _lastHookDemandEnabled;
    private bool _hasPending;
    private string? _pendingForegroundKey;

    public HookLifecycleDecision EvaluateForegroundChange(
        bool automaticManagementEnabled,
        bool keyboardHookEnabled,
        bool hookDemandEnabled,
        ForegroundSnapshot foreground,
        int delayMilliseconds)
    {
        var demandChanged = _lastHookDemandEnabled != hookDemandEnabled;
        _lastHookDemandEnabled = hookDemandEnabled;

        var isDuplicateForeground = string.Equals(_lastForegroundKey, foreground.Key, StringComparison.Ordinal);
        _lastForegroundKey = foreground.Key;

        if (!automaticManagementEnabled)
        {
            var hadPending = _hasPending;
            _hasPending = false;
            _pendingForegroundKey = null;
            return new HookLifecycleDecision(false, hadPending, "AutomaticManagementDisabled", foreground, delayMilliseconds);
        }

        if (!foreground.IsRdpClient)
        {
            var hadPending = _hasPending;
            _hasPending = false;
            _pendingForegroundKey = null;
            return new HookLifecycleDecision(false, hadPending, "ForegroundNotRdp", foreground, delayMilliseconds);
        }

        if (!foreground.IsInterceptionEligible)
        {
            var hadPending = _hasPending;
            _hasPending = false;
            _pendingForegroundKey = null;
            return new HookLifecycleDecision(false, hadPending, $"ForegroundIneligible:{foreground.EligibilityReason}", foreground, delayMilliseconds);
        }

        if (!hookDemandEnabled)
        {
            var hadPending = _hasPending;
            _hasPending = false;
            _pendingForegroundKey = null;
            return new HookLifecycleDecision(false, hadPending, "HookDemandDisabled", foreground, delayMilliseconds);
        }

        if (!keyboardHookEnabled)
        {
            return new HookLifecycleDecision(false, false, "KeyboardHookDisabled", foreground, delayMilliseconds);
        }

        if (demandChanged && isDuplicateForeground)
        {
            var hadPendingForDemandEnable = _hasPending;
            _hasPending = true;
            _pendingForegroundKey = foreground.Key;
            return new HookLifecycleDecision(
                true,
                hadPendingForDemandEnable,
                hadPendingForDemandEnable ? "RescheduledDemandEnabled" : "ScheduledDemandEnabled",
                foreground,
                delayMilliseconds);
        }

        if (isDuplicateForeground)
        {
            if (_hasPending && string.Equals(_pendingForegroundKey, foreground.Key, StringComparison.Ordinal))
            {
                return new HookLifecycleDecision(false, false, "CoalescedDuplicateForeground", foreground, delayMilliseconds);
            }

            return new HookLifecycleDecision(false, false, "CoalescedUnchangedForeground", foreground, delayMilliseconds);
        }

        var hadExistingPending = _hasPending;
        _hasPending = true;
        _pendingForegroundKey = foreground.Key;
        return new HookLifecycleDecision(
            true,
            hadExistingPending,
            hadExistingPending ? "RescheduledRdpForeground" : "ScheduledRdpForeground",
            foreground,
            delayMilliseconds);
    }

    public void MarkPendingConsumed()
    {
        _hasPending = false;
        _pendingForegroundKey = null;
    }
}
