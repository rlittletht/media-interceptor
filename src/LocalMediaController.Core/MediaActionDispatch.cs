namespace LocalMediaController.Core;

public enum MediaCommandSource
{
    RawInput,
    KeyboardHook,
    DirectHid,
    Manual
}

public readonly record struct MediaActionRequest(
    MediaAction Action,
    bool IsRelease,
    MediaCommandSource Source,
    string Signature,
    DateTimeOffset Timestamp,
    nint ForegroundWindowHandle = 0);

public readonly record struct DispatchContext(
    bool EnableLocalMediaActions,
    bool SuppressionEnabled,
    bool IsRdpForeground,
    bool IsInterceptionEligible,
    string InterceptionReason);

public readonly record struct DispatchDecision(bool ShouldDispatch, string Reason);

public enum PlaybackBackendKind
{
    None,
    Gsmtc,
    PandoraHotKey
}

public enum PlaybackConfirmationKind
{
    None,
    RequestedOnly,
    Confirmed
}

public readonly record struct PlaybackExecutionDetails(
    PlaybackBackendKind Backend,
    string SelectionReason,
    string Command,
    bool CommandAttempted,
    bool CommandAccepted,
    PlaybackConfirmationKind Confirmation,
    string? SourceApplication,
    string? PlaybackState,
    string? MediaTitle,
    string? MediaArtist,
    string? MediaAlbum,
    int? GsmtcSessionCount,
    int? PandoraCandidateCount,
    nint? TargetWindowHandle,
    int? TargetProcessId,
    nint? WParam,
    nint? LParam,
    bool? PostMessageResult,
    int? NativeError);

public readonly record struct OperationResult(bool Success, string Message, PlaybackExecutionDetails? Playback = null)
{
    public static OperationResult Ok(string message) => new(true, message);

    public static OperationResult Ok(string message, PlaybackExecutionDetails playback) => new(true, message, playback);

    public static OperationResult Fail(string message) => new(false, message);

    public static OperationResult Fail(string message, PlaybackExecutionDetails playback) => new(false, message, playback);
}

public enum GsmtcDiscoveryState
{
    HasCurrentSession,
    SessionsWithoutCurrent,
    NoSessions,
    DiscoveryFailed
}

public readonly record struct GsmtcDiscoveryResult(
    GsmtcDiscoveryState State,
    int SessionCount,
    string? CurrentSessionAppId,
    string? ErrorMessage);

public readonly record struct VolumeState(bool Available, float Scalar, bool IsMuted, string Message);

public interface ILocalVolumeService
{
    Task<OperationResult> VolumeUpAsync(float stepScalar, CancellationToken cancellationToken);

    Task<OperationResult> VolumeDownAsync(float stepScalar, CancellationToken cancellationToken);

    Task<OperationResult> ToggleMuteAsync(CancellationToken cancellationToken);

    Task<VolumeState> GetStateAsync(CancellationToken cancellationToken);
}

public interface ILocalMediaPlaybackService
{
    Task<OperationResult> ExecuteAsync(MediaAction action, CancellationToken cancellationToken);
}

public interface IGsmtcPlaybackBackend
{
    Task<GsmtcDiscoveryResult> DiscoverAsync(CancellationToken cancellationToken);

    Task<OperationResult> ExecuteCurrentSessionAsync(MediaAction action, CancellationToken cancellationToken);
}

public interface IPandoraHotKeyPlaybackBackend
{
    Task<OperationResult> ExecuteAsync(MediaAction action, CancellationToken cancellationToken);
}

public sealed class ProductionPlaybackService : ILocalMediaPlaybackService
{
    private readonly IGsmtcPlaybackBackend _gsmtcBackend;
    private readonly Action<string>? _diagnostic;
    private readonly Func<MediaAction, CancellationToken, Task<OperationResult>> _pandoraExecutor;

    public ProductionPlaybackService(
        IGsmtcPlaybackBackend gsmtcBackend,
        IPandoraHotKeyPlaybackBackend pandoraBackend,
        Action<string>? diagnostic = null)
        : this(gsmtcBackend, pandoraBackend.ExecuteAsync, diagnostic)
    {
    }

    public ProductionPlaybackService(
        IGsmtcPlaybackBackend gsmtcBackend,
        Func<MediaAction, CancellationToken, Task<OperationResult>> pandoraExecutor,
        Action<string>? diagnostic = null)
    {
        _gsmtcBackend = gsmtcBackend;
        _pandoraExecutor = pandoraExecutor;
        _diagnostic = diagnostic;
    }

    public async Task<OperationResult> ExecuteAsync(MediaAction action, CancellationToken cancellationToken)
    {
        if (action is MediaAction.Next or MediaAction.Previous or MediaAction.PlayPause)
        {
            var discovery = await _gsmtcBackend.DiscoverAsync(cancellationToken);
            Log($"GsmtcDiscovery | action={action} | state={discovery.State} | sessionCount={discovery.SessionCount} | current={discovery.CurrentSessionAppId ?? "(null)"} | error={discovery.ErrorMessage ?? "(none)"}");

            if (discovery.State == GsmtcDiscoveryState.HasCurrentSession)
            {
                Log($"BackendSelected | action={action} | backend={PlaybackBackendKind.Gsmtc} | reason=CurrentSessionAvailable");
                var result = await _gsmtcBackend.ExecuteCurrentSessionAsync(action, cancellationToken);
                return WithSessionCount(result, discovery.SessionCount);
            }

            if (discovery.State == GsmtcDiscoveryState.SessionsWithoutCurrent)
            {
                return OperationResult.Fail(
                    "Registered media sessions exist but no current session is selected",
                    BuildSelectionOnlyDetails(
                        PlaybackBackendKind.Gsmtc,
                        "RegisteredSessionsWithoutCurrent",
                        action,
                        discovery.SessionCount,
                        null));
            }

            if (discovery.State == GsmtcDiscoveryState.DiscoveryFailed)
            {
                return OperationResult.Fail(
                    $"GSMTC discovery failed: {discovery.ErrorMessage}",
                    BuildSelectionOnlyDetails(
                        PlaybackBackendKind.Gsmtc,
                        "SessionDiscoveryFailed",
                        action,
                        discovery.SessionCount,
                        null));
            }

            Log($"BackendSelected | action={action} | backend={PlaybackBackendKind.PandoraHotKey} | reason=NoGsmtcSessions");
            var pandoraResult = await _pandoraExecutor(action, cancellationToken);
            return WithSessionCount(pandoraResult, discovery.SessionCount);
        }

        if (action == MediaAction.Stop)
        {
            var discovery = await _gsmtcBackend.DiscoverAsync(cancellationToken);
            Log($"GsmtcDiscovery | action={action} | state={discovery.State} | sessionCount={discovery.SessionCount} | current={discovery.CurrentSessionAppId ?? "(null)"} | error={discovery.ErrorMessage ?? "(none)"}");

            if (discovery.State == GsmtcDiscoveryState.HasCurrentSession)
            {
                Log($"BackendSelected | action={action} | backend={PlaybackBackendKind.Gsmtc} | reason=CurrentSessionAvailable");
                var result = await _gsmtcBackend.ExecuteCurrentSessionAsync(action, cancellationToken);
                return WithSessionCount(result, discovery.SessionCount);
            }

            if (discovery.State == GsmtcDiscoveryState.DiscoveryFailed)
            {
                return OperationResult.Fail(
                    $"GSMTC discovery failed: {discovery.ErrorMessage}",
                    BuildSelectionOnlyDetails(
                        PlaybackBackendKind.Gsmtc,
                        "SessionDiscoveryFailed",
                        action,
                        discovery.SessionCount,
                        null));
            }

            return OperationResult.Fail(
                "Stop requires an active GSMTC session",
                BuildSelectionOnlyDetails(
                    PlaybackBackendKind.Gsmtc,
                    discovery.State == GsmtcDiscoveryState.SessionsWithoutCurrent
                        ? "RegisteredSessionsWithoutCurrent"
                        : "NoRegisteredGsmtcSessions",
                    action,
                    discovery.SessionCount,
                    null));
        }

        return OperationResult.Fail(
            $"Unsupported media action {action}",
            BuildSelectionOnlyDetails(
                PlaybackBackendKind.None,
                "UnsupportedMediaAction",
                action,
                null,
                null));
    }

    private static PlaybackExecutionDetails BuildSelectionOnlyDetails(
        PlaybackBackendKind backend,
        string selectionReason,
        MediaAction action,
        int? gsmtcSessionCount,
        int? pandoraCandidateCount)
    {
        return new PlaybackExecutionDetails(
            backend,
            selectionReason,
            action.ToString(),
            false,
            false,
            PlaybackConfirmationKind.None,
            null,
            null,
            null,
            null,
            null,
            gsmtcSessionCount,
            pandoraCandidateCount,
            null,
            null,
            null,
            null,
            null,
            null);
    }

    private static OperationResult WithSessionCount(OperationResult result, int gsmtcSessionCount)
    {
        if (result.Playback is null)
        {
            return result;
        }

        var playback = result.Playback.Value;
        playback = playback with { GsmtcSessionCount = gsmtcSessionCount };
        return result with { Playback = playback };
    }

    private void Log(string message)
    {
        _diagnostic?.Invoke($"{DateTimeOffset.Now:O} | LocalPlayback | {message}");
    }
}

public interface ILocalMediaActionDispatcher
{
    Task<DispatchExecutionResult> DispatchAsync(MediaActionRequest request, DispatchContext context, CancellationToken cancellationToken);
}

public readonly record struct DispatchExecutionResult(
    bool Attempted,
    bool Executed,
    string Reason,
    OperationResult Result);

public static class MediaActionDispatchPolicy
{
    public static DispatchDecision Evaluate(MediaActionRequest request, DispatchContext context)
    {
        if (request.Source is MediaCommandSource.KeyboardHook or MediaCommandSource.DirectHid)
        {
            return new DispatchDecision(false, "DiagnosticSourceNotDispatchable");
        }

        if (!context.EnableLocalMediaActions)
        {
            return new DispatchDecision(false, "LocalActionsDisabled");
        }

        if (request.Source == MediaCommandSource.RawInput)
        {
            if (!context.SuppressionEnabled)
            {
                return new DispatchDecision(false, "SuppressionDisabled");
            }

            if (!context.IsRdpForeground)
            {
                return new DispatchDecision(false, "ForegroundNotRdp");
            }

            if (!context.IsInterceptionEligible)
            {
                return new DispatchDecision(false, $"InterceptionIneligible:{context.InterceptionReason}");
            }

            if (request.IsRelease)
            {
                return new DispatchDecision(false, "ReleaseReport");
            }
        }

        return new DispatchDecision(true, request.Source == MediaCommandSource.Manual ? "ManualDispatch" : "RawInputDispatch");
    }
}

public sealed class MediaActionDeduplicator
{
    private readonly TimeSpan _window;
    private string? _lastSignature;
    private MediaAction _lastAction;
    private DateTimeOffset _lastTimestamp;

    public MediaActionDeduplicator(TimeSpan window)
    {
        _window = window;
    }

    public bool IsDuplicate(MediaActionRequest request)
    {
        if (request.Action is MediaAction.VolumeUp or MediaAction.VolumeDown)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(request.Signature))
        {
            return false;
        }

        var isDuplicate =
            string.Equals(request.Signature, _lastSignature, StringComparison.Ordinal) &&
            request.Action == _lastAction &&
            request.Timestamp >= _lastTimestamp &&
            request.Timestamp - _lastTimestamp <= _window;

        _lastSignature = request.Signature;
        _lastAction = request.Action;
        _lastTimestamp = request.Timestamp;

        return isDuplicate;
    }
}

public static class VolumeMath
{
    public static float ClampScalar(float value)
    {
        return Math.Clamp(value, 0f, 1f);
    }

    public static float ClampStep(float value)
    {
        if (float.IsNaN(value) || float.IsInfinity(value) || value <= 0f)
        {
            return 0.02f;
        }

        return ClampScalar(value);
    }
}

public sealed class LocalMediaActionDispatcher : ILocalMediaActionDispatcher
{
    private readonly ILocalVolumeService _volumeService;
    private readonly ILocalMediaPlaybackService _mediaPlaybackService;
    private readonly MediaActionDeduplicator _deduplicator;
    private readonly float _defaultVolumeStep;

    public LocalMediaActionDispatcher(
        ILocalVolumeService volumeService,
        ILocalMediaPlaybackService mediaPlaybackService,
        MediaActionDeduplicator deduplicator,
        float defaultVolumeStep)
    {
        _volumeService = volumeService;
        _mediaPlaybackService = mediaPlaybackService;
        _deduplicator = deduplicator;
        _defaultVolumeStep = VolumeMath.ClampStep(defaultVolumeStep);
    }

    public async Task<DispatchExecutionResult> DispatchAsync(MediaActionRequest request, DispatchContext context, CancellationToken cancellationToken)
    {
        var decision = MediaActionDispatchPolicy.Evaluate(request, context);
        if (!decision.ShouldDispatch)
        {
            return new DispatchExecutionResult(false, false, decision.Reason, OperationResult.Fail(decision.Reason));
        }

        if (request.Source == MediaCommandSource.RawInput && _deduplicator.IsDuplicate(request))
        {
            return new DispatchExecutionResult(true, false, "DuplicateSkipped", OperationResult.Fail("DuplicateSkipped"));
        }

        var result = request.Action switch
        {
            MediaAction.VolumeUp => await _volumeService.VolumeUpAsync(_defaultVolumeStep, cancellationToken),
            MediaAction.VolumeDown => await _volumeService.VolumeDownAsync(_defaultVolumeStep, cancellationToken),
            MediaAction.Mute => await _volumeService.ToggleMuteAsync(cancellationToken),
            MediaAction.Next or MediaAction.Previous or MediaAction.PlayPause or MediaAction.Stop => await _mediaPlaybackService.ExecuteAsync(request.Action, cancellationToken),
            _ => OperationResult.Fail("UnsupportedAction")
        };

        return new DispatchExecutionResult(true, result.Success, result.Message, result);
    }
}
