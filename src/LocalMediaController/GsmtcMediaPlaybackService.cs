using LocalMediaController.Core;
using Windows.Media.Control;

namespace LocalMediaController;

internal sealed class GsmtcMediaPlaybackService : ILocalMediaPlaybackService
{
    public async Task<OperationResult> ExecuteAsync(MediaAction action, CancellationToken cancellationToken)
    {
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = manager.GetCurrentSession();
            if (session is null)
            {
                return OperationResult.Fail("No active media session");
            }

            var controls = session.GetPlaybackInfo()?.Controls;
            if (controls is null)
            {
                return OperationResult.Fail("Media session controls unavailable");
            }

            return action switch
            {
                MediaAction.Next => await ExecuteOperationAsync(controls.IsNextEnabled, async () => await session.TrySkipNextAsync(), "Next"),
                MediaAction.Previous => await ExecuteOperationAsync(controls.IsPreviousEnabled, async () => await session.TrySkipPreviousAsync(), "Previous"),
                MediaAction.PlayPause => await ExecuteOperationAsync(controls.IsPlayPauseToggleEnabled, async () => await session.TryTogglePlayPauseAsync(), "PlayPause"),
                MediaAction.Stop => await ExecuteOperationAsync(controls.IsStopEnabled, async () => await session.TryStopAsync(), "Stop"),
                _ => OperationResult.Fail($"Unsupported media action {action}")
            };
        }
        catch (Exception exception)
        {
            return OperationResult.Fail($"Media action {action} failed: {exception.Message}");
        }
    }

    private static async Task<OperationResult> ExecuteOperationAsync(bool supported, Func<Task<bool>> operation, string actionName)
    {
        if (!supported)
        {
            return OperationResult.Fail($"{actionName} not supported by current session");
        }

        var result = await operation();
        return result
            ? OperationResult.Ok($"{actionName} executed")
            : OperationResult.Fail($"{actionName} rejected by current session");
    }
}
