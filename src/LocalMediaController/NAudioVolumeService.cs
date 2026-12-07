using LocalMediaController.Core;
using NAudio.CoreAudioApi;

namespace LocalMediaController;

internal sealed class NAudioVolumeService : ILocalVolumeService
{
    public Task<OperationResult> VolumeUpAsync(float stepScalar, CancellationToken cancellationToken)
    {
        return AdjustVolumeAsync(Math.Abs(stepScalar), cancellationToken);
    }

    public Task<OperationResult> VolumeDownAsync(float stepScalar, CancellationToken cancellationToken)
    {
        return AdjustVolumeAsync(-Math.Abs(stepScalar), cancellationToken);
    }

    public Task<OperationResult> ToggleMuteAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var endpoint = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            endpoint.AudioEndpointVolume.Mute = !endpoint.AudioEndpointVolume.Mute;
            return Task.FromResult(OperationResult.Ok($"Mute toggled to {endpoint.AudioEndpointVolume.Mute}"));
        }
        catch (Exception exception)
        {
            return Task.FromResult(OperationResult.Fail($"ToggleMute failed: {exception.Message}"));
        }
    }

    public Task<VolumeState> GetStateAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var endpoint = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var scalar = VolumeMath.ClampScalar(endpoint.AudioEndpointVolume.MasterVolumeLevelScalar);
            var mute = endpoint.AudioEndpointVolume.Mute;
            return Task.FromResult(new VolumeState(true, scalar, mute, "OK"));
        }
        catch (Exception exception)
        {
            return Task.FromResult(new VolumeState(false, 0f, false, $"Audio endpoint unavailable: {exception.Message}"));
        }
    }

    private static Task<OperationResult> AdjustVolumeAsync(float delta, CancellationToken cancellationToken)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var endpoint = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var current = endpoint.AudioEndpointVolume.MasterVolumeLevelScalar;
            var next = VolumeMath.ClampScalar(current + delta);
            endpoint.AudioEndpointVolume.MasterVolumeLevelScalar = next;
            return Task.FromResult(OperationResult.Ok($"Volume set to {(int)Math.Round(next * 100f)}%"));
        }
        catch (Exception exception)
        {
            return Task.FromResult(OperationResult.Fail($"Volume adjustment failed: {exception.Message}"));
        }
    }
}
