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
    bool IsRdpForeground);

public readonly record struct DispatchDecision(bool ShouldDispatch, string Reason);

public readonly record struct OperationResult(bool Success, string Message)
{
    public static OperationResult Ok(string message) => new(true, message);

    public static OperationResult Fail(string message) => new(false, message);
}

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
