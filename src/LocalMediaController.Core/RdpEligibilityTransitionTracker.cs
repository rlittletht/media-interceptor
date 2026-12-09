namespace LocalMediaController.Core;

public readonly record struct RdpEligibilityTransitionState(
    nint RootWindowHandle,
    bool Eligible,
    bool IsFullScreen,
    string EligibilityReason,
    int ForegroundProcessId)
{
    public string Key => $"root=0x{RootWindowHandle:X};eligible={Eligible};fs={IsFullScreen};reason={EligibilityReason};pid={ForegroundProcessId}";
}

public static class RdpEligibilityTransitionTracker
{
    public static bool IsTransition(string? previousKey, RdpEligibilityTransitionState current)
    {
        return !string.Equals(previousKey, current.Key, StringComparison.Ordinal);
    }
}
