using LocalMediaController.Core;

namespace LocalMediaController.Tests;

public sealed class ProductionPlaybackServiceTests
{
    [Fact]
    public async Task GsmtcTakesPrecedenceWhenPandoraAlsoAvailable()
    {
        var gsmtc = new FakeGsmtcBackend
        {
            DiscoveryResult = new GsmtcDiscoveryResult(GsmtcDiscoveryState.HasCurrentSession, 1, "Spotify", null),
            ExecutionResult = OperationResult.Ok(
                "PlayPause executed",
                new PlaybackExecutionDetails(
                    PlaybackBackendKind.Gsmtc,
                    "CurrentSessionAvailable",
                    "PlayPause",
                    true,
                    true,
                    PlaybackConfirmationKind.Confirmed,
                    "Spotify",
                    "Playing",
                    null,
                    null,
                    null,
                    1,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null))
        };
        var pandora = new FakePandoraBackend
        {
            Result = OperationResult.Ok("Pandora PlayPause requested")
        };
        var service = new ProductionPlaybackService(gsmtc, pandora);

        var result = await service.ExecuteAsync(MediaAction.PlayPause, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(1, gsmtc.DiscoverCallCount);
        Assert.Equal(1, gsmtc.ExecuteCallCount);
        Assert.Equal(0, pandora.ExecuteCallCount);
        Assert.Equal(PlaybackBackendKind.Gsmtc, result.Playback?.Backend);
    }

    [Fact]
    public async Task PandoraSelectedWhenNoGsmtcSessionsExist()
    {
        var gsmtc = new FakeGsmtcBackend
        {
            DiscoveryResult = new GsmtcDiscoveryResult(GsmtcDiscoveryState.NoSessions, 0, null, null)
        };
        var pandora = new FakePandoraBackend
        {
            Result = OperationResult.Ok(
                "Pandora NextTrack requested",
                new PlaybackExecutionDetails(
                    PlaybackBackendKind.PandoraHotKey,
                    "PandoraWindowMatched",
                    "Next",
                    true,
                    true,
                    PlaybackConfirmationKind.RequestedOnly,
                    "Pandora",
                    null,
                    null,
                    null,
                    null,
                    0,
                    1,
                    (nint)0x71994,
                    1234,
                    (nint)1,
                    (nint)0x00B00000,
                    true,
                    0))
        };
        var service = new ProductionPlaybackService(gsmtc, pandora);

        var result = await service.ExecuteAsync(MediaAction.Next, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(1, pandora.ExecuteCallCount);
        Assert.Equal(PlaybackBackendKind.PandoraHotKey, result.Playback?.Backend);
    }

    [Fact]
    public async Task SessionsWithoutCurrentDoNotFallbackToPandora()
    {
        var gsmtc = new FakeGsmtcBackend
        {
            DiscoveryResult = new GsmtcDiscoveryResult(GsmtcDiscoveryState.SessionsWithoutCurrent, 2, null, null)
        };
        var pandora = new FakePandoraBackend();
        var service = new ProductionPlaybackService(gsmtc, pandora);

        var result = await service.ExecuteAsync(MediaAction.Previous, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(0, pandora.ExecuteCallCount);
        Assert.Equal("RegisteredSessionsWithoutCurrent", result.Playback?.SelectionReason);
    }

    [Fact]
    public async Task DiscoveryFailureDoesNotFallbackToPandora()
    {
        var gsmtc = new FakeGsmtcBackend
        {
            DiscoveryResult = new GsmtcDiscoveryResult(GsmtcDiscoveryState.DiscoveryFailed, 0, null, "denied")
        };
        var pandora = new FakePandoraBackend();
        var service = new ProductionPlaybackService(gsmtc, pandora);

        var result = await service.ExecuteAsync(MediaAction.PlayPause, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(0, pandora.ExecuteCallCount);
        Assert.Equal("SessionDiscoveryFailed", result.Playback?.SelectionReason);
    }

    [Fact]
    public async Task GsmtcRejectionDoesNotFallbackToPandora()
    {
        var gsmtc = new FakeGsmtcBackend
        {
            DiscoveryResult = new GsmtcDiscoveryResult(GsmtcDiscoveryState.HasCurrentSession, 1, "Spotify", null),
            ExecutionResult = OperationResult.Fail(
                "Next rejected by selected session",
                new PlaybackExecutionDetails(
                    PlaybackBackendKind.Gsmtc,
                    "CurrentSessionRejectedAction",
                    "Next",
                    true,
                    false,
                    PlaybackConfirmationKind.None,
                    "Spotify",
                    null,
                    null,
                    null,
                    null,
                    1,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null))
        };
        var pandora = new FakePandoraBackend();
        var service = new ProductionPlaybackService(gsmtc, pandora);

        var result = await service.ExecuteAsync(MediaAction.Next, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(0, pandora.ExecuteCallCount);
        Assert.Equal(1, gsmtc.ExecuteCallCount);
    }

    [Fact]
    public async Task StopUsesGsmtcOnly()
    {
        var gsmtc = new FakeGsmtcBackend
        {
            DiscoveryResult = new GsmtcDiscoveryResult(GsmtcDiscoveryState.NoSessions, 0, null, null)
        };
        var pandora = new FakePandoraBackend();
        var service = new ProductionPlaybackService(gsmtc, pandora);

        var result = await service.ExecuteAsync(MediaAction.Stop, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(0, pandora.ExecuteCallCount);
        Assert.Equal(0, gsmtc.ExecuteCallCount);
    }

    private sealed class FakeGsmtcBackend : IGsmtcPlaybackBackend
    {
        public GsmtcDiscoveryResult DiscoveryResult { get; set; }
        public OperationResult ExecutionResult { get; set; } = OperationResult.Ok("ok");
        public int DiscoverCallCount { get; private set; }
        public int ExecuteCallCount { get; private set; }

        public Task<GsmtcDiscoveryResult> DiscoverAsync(CancellationToken cancellationToken)
        {
            DiscoverCallCount++;
            return Task.FromResult(DiscoveryResult);
        }

        public Task<OperationResult> ExecuteCurrentSessionAsync(MediaAction action, CancellationToken cancellationToken)
        {
            ExecuteCallCount++;
            return Task.FromResult(ExecutionResult);
        }
    }

    private sealed class FakePandoraBackend : IPandoraHotKeyPlaybackBackend
    {
        public OperationResult Result { get; set; } = OperationResult.Ok("ok");
        public int ExecuteCallCount { get; private set; }

        public Task<OperationResult> ExecuteAsync(MediaAction action, CancellationToken cancellationToken)
        {
            ExecuteCallCount++;
            return Task.FromResult(Result);
        }
    }
}
