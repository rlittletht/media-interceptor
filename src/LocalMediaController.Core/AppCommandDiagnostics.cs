using System;
using System.Collections.Generic;
using System.Linq;

namespace LocalMediaController.Core;

public enum AppMediaCommand
{
    PlayPause = 14,
    Stop = 13,
    Play = 46,
    Pause = 47,
    NextTrack = 11,
    PreviousTrack = 12
}

public enum AppCommandDeliveryState
{
    Delivered,
    TimedOut,
    Failed
}

public readonly record struct AppCommandDeliveryResult(
    AppCommandDeliveryState State,
    bool SendMessageTimeoutReturned,
    int NativeError,
    nuint MessageResult)
{
    public bool Delivered => State == AppCommandDeliveryState.Delivered;
}

public readonly record struct PandoraWindowMatchInput(
    string ProcessName,
    string ClassName,
    string Caption,
    bool HasOwner,
    bool HasChild,
    uint Style,
    uint ExStyle);

public readonly record struct PandoraWindowMatchResult(bool IsMatch, string Reason);

public static class AppCommandDiagnostics
{
    private const int ErrorTimeout = 1460;
    public const uint WsCaption = 0x00C00000;
    public const uint WsPopup = 0x80000000;
    public const uint WsExToolWindow = 0x00000080;

    public static nint EncodeAppCommandLParam(AppMediaCommand command)
    {
        return (nint)((int)command << 16);
    }

    public static AppCommandDeliveryResult InterpretSendResult(bool sendMessageTimeoutReturned, int nativeError, nuint messageResult)
    {
        if (sendMessageTimeoutReturned)
        {
            return new AppCommandDeliveryResult(
                AppCommandDeliveryState.Delivered,
                true,
                0,
                messageResult);
        }

        if (nativeError == ErrorTimeout)
        {
            return new AppCommandDeliveryResult(
                AppCommandDeliveryState.TimedOut,
                false,
                nativeError,
                messageResult);
        }

        return new AppCommandDeliveryResult(
            AppCommandDeliveryState.Failed,
            false,
            nativeError,
            messageResult);
    }

    public static nint EncodeHotKeyWParam(int hotKeyId)
    {
        return (nint)hotKeyId;
    }

    public static nint EncodeHotKeyLParam(ushort modifiers, ushort virtualKey)
    {
        return (nint)((virtualKey << 16) | modifiers);
    }

    public static bool TryGetPandoraHotKeyCommand(MediaAction action, out int hotKeyId, out ushort virtualKey, out nint lParam)
    {
        switch (action)
        {
            case MediaAction.PlayPause:
                hotKeyId = 0;
                virtualKey = 0x00B3;
                lParam = EncodeHotKeyLParam(0, virtualKey);
                return true;
            case MediaAction.Next:
                hotKeyId = 1;
                virtualKey = 0x00B0;
                lParam = EncodeHotKeyLParam(0, virtualKey);
                return true;
            case MediaAction.Previous:
                hotKeyId = 2;
                virtualKey = 0x00B1;
                lParam = EncodeHotKeyLParam(0, virtualKey);
                return true;
            default:
                hotKeyId = default;
                virtualKey = default;
                lParam = default;
                return false;
        }
    }

    public static PandoraWindowMatchResult EvaluatePandoraHotKeyWindowCandidate(PandoraWindowMatchInput input)
    {
        if (!string.Equals(input.ProcessName, "Pandora", StringComparison.OrdinalIgnoreCase))
        {
            return new PandoraWindowMatchResult(false, "Rejected:ProcessNameMismatch");
        }

        if (!string.Equals(input.ClassName, "Chrome_WidgetWin_0", StringComparison.Ordinal))
        {
            return new PandoraWindowMatchResult(false, "Rejected:ClassNameMismatch");
        }

        if (!string.IsNullOrWhiteSpace(input.Caption))
        {
            return new PandoraWindowMatchResult(false, "Rejected:CaptionNotEmpty");
        }

        if (input.HasOwner)
        {
            return new PandoraWindowMatchResult(false, "Rejected:HasOwner");
        }

        if (input.HasChild)
        {
            return new PandoraWindowMatchResult(false, "Rejected:HasChild");
        }

        if ((input.Style & WsCaption) != WsCaption)
        {
            return new PandoraWindowMatchResult(false, "Rejected:MissingWsCaption");
        }

        if ((input.Style & WsPopup) != 0)
        {
            return new PandoraWindowMatchResult(false, "Rejected:HasWsPopup");
        }

        if ((input.ExStyle & WsExToolWindow) != 0)
        {
            return new PandoraWindowMatchResult(false, "Rejected:HasWsExToolWindow");
        }

        return new PandoraWindowMatchResult(true, "Accepted");
    }

    public static IReadOnlyList<T> SelectPandoraHotKeyWindowCandidates<T>(
        IEnumerable<T> windows,
        Func<T, PandoraWindowMatchInput> projector)
    {
        return windows
            .Where(window => EvaluatePandoraHotKeyWindowCandidate(projector(window)).IsMatch)
            .ToList();
    }
}
