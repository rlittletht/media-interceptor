namespace LocalMediaController.Core;

public enum MediaAction
{
    Next,
    Previous,
    Stop,
    PlayPause,
    Mute,
    VolumeUp,
    VolumeDown
}

public static class KeyboardHookSuppressionPolicy
{
    public static SuppressionDecision Evaluate(
        bool suppressMediaKeys,
        bool rdpForegroundOnly,
        bool isTrackedMediaVirtualKey,
        string? foregroundProcessName)
    {
        if (!isTrackedMediaVirtualKey)
        {
            return new SuppressionDecision(false, "NotMediaVirtualKey", false);
        }

        if (!suppressMediaKeys)
        {
            return new SuppressionDecision(false, "SuppressionDisabled", IsRdpForegroundProcess(foregroundProcessName));
        }

        var isRdp = IsRdpForegroundProcess(foregroundProcessName);
        if (rdpForegroundOnly && !isRdp)
        {
            return new SuppressionDecision(false, "ForegroundNotRdpClient", false);
        }

        return new SuppressionDecision(true, rdpForegroundOnly ? "SuppressedRdpForeground" : "SuppressedGlobal", isRdp);
    }

    public static bool IsRdpForegroundProcess(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return false;
        }

        return processName.Equals("msrdc", StringComparison.OrdinalIgnoreCase) ||
               processName.Equals("msrdc.exe", StringComparison.OrdinalIgnoreCase) ||
               processName.Equals("mstsc", StringComparison.OrdinalIgnoreCase) ||
               processName.Equals("mstsc.exe", StringComparison.OrdinalIgnoreCase);
    }

    public readonly record struct SuppressionDecision(bool Suppress, string Reason, bool IsRdpForeground);
}

public static class ConsumerUsageMapper
{
    public static bool TryMap(ushort usagePage, ushort usage, out MediaAction action)
    {
        action = default;
        if (usagePage != 0x000C)
        {
            return false;
        }

        action = usage switch
        {
            0x00B5 => MediaAction.Next,
            0x00B6 => MediaAction.Previous,
            0x00B7 => MediaAction.Stop,
            0x00CD => MediaAction.PlayPause,
            0x00E2 => MediaAction.Mute,
            0x00E9 => MediaAction.VolumeUp,
            0x00EA => MediaAction.VolumeDown,
            _ => default
        };

        return usage is 0x00B5 or 0x00B6 or 0x00B7 or 0x00CD or 0x00E2 or 0x00E9 or 0x00EA;
    }
}

public static class KeyboardVirtualKeyMapper
{
    public static bool TryMap(ushort virtualKey, out MediaAction action)
    {
        action = virtualKey switch
        {
            0xB0 => MediaAction.Next,
            0xB1 => MediaAction.Previous,
            0xB2 => MediaAction.Stop,
            0xB3 => MediaAction.PlayPause,
            0xAD => MediaAction.Mute,
            0xAE => MediaAction.VolumeDown,
            0xAF => MediaAction.VolumeUp,
            _ => default
        };

        return virtualKey is 0xB0 or 0xB1 or 0xB2 or 0xB3 or 0xAD or 0xAE or 0xAF;
    }
}

public static class RawHidReportSpan
{
    public static bool TryGetReports(byte[] rawInput, int rawInputOffset, int rawInputLength, uint reportSize, uint reportCount, out (int Offset, int Length)[] reports)
    {
        reports = Array.Empty<(int, int)>();
        if (rawInputOffset < 0 || reportSize == 0 || reportCount == 0)
        {
            return false;
        }

        ulong total = (ulong)reportSize * reportCount;
        if (total > uint.MaxValue || rawInputOffset > rawInputLength || (ulong)(rawInputLength - rawInputOffset) < total)
        {
            return false;
        }

        var result = new (int Offset, int Length)[(int)reportCount];
        for (var index = 0; index < reportCount; index++)
        {
            result[index] = (rawInputOffset + checked(index * (int)reportSize), checked((int)reportSize));
        }

        reports = result;
        return true;
    }
}
