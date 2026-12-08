namespace LocalMediaController.Core;

public enum SyntheticMediaEventHandlingMode
{
    ApplyNormalSuppressionPolicy,
    AlwaysPassThrough,
    AlwaysSuppress
}

public readonly record struct SyntheticMediaMarker(ulong Value)
{
    public bool IsValid => Value != 0;
}

public readonly record struct SyntheticHookDecision(
    bool IsApplicationGenerated,
    bool Suppress,
    string Reason);

public static class SyntheticMediaDiagnostics
{
    public static SyntheticMediaMarker CreateMarker(int processId)
    {
        var upper = (ulong)(uint)processId << 32;
        const ulong signature = 0x4C4D4301UL; // "LMC" + version tag
        var marker = upper | signature;
        return new SyntheticMediaMarker(marker == 0 ? 1UL : marker);
    }

    public static bool IsApplicationGeneratedMarker(ulong markerValue, int processId)
    {
        if (markerValue == 0)
        {
            return false;
        }

        var markerProcessId = (uint)(markerValue >> 32);
        var signature = (uint)(markerValue & 0xFFFFFFFFUL);
        return markerProcessId == (uint)processId && signature == 0x4C4D4301U;
    }

    public static SyntheticHookDecision EvaluateSyntheticHookDecision(
        SyntheticMediaEventHandlingMode mode,
        bool isApplicationGenerated,
        bool normalSuppressionDecision,
        string normalReason)
    {
        if (!isApplicationGenerated)
        {
            return new SyntheticHookDecision(false, normalSuppressionDecision, normalReason);
        }

        return mode switch
        {
            SyntheticMediaEventHandlingMode.AlwaysPassThrough => new SyntheticHookDecision(true, false, "SyntheticPassThrough"),
            SyntheticMediaEventHandlingMode.AlwaysSuppress => new SyntheticHookDecision(true, true, "SyntheticForcedSuppress"),
            _ => new SyntheticHookDecision(true, normalSuppressionDecision, $"SyntheticNormalPolicy:{normalReason}")
        };
    }

    public static ushort GetVirtualKeyForCommand(AppMediaCommand command)
    {
        return command switch
        {
            AppMediaCommand.PlayPause => 0xB3,
            AppMediaCommand.NextTrack => 0xB0,
            AppMediaCommand.PreviousTrack => 0xB1,
            AppMediaCommand.Stop => 0xB2,
            _ => 0
        };
    }
}
