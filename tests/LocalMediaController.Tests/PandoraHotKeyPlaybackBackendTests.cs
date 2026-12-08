using LocalMediaController.Core;

namespace LocalMediaController.Tests;

public sealed class PandoraHotKeyPlaybackBackendTests
{
    [Fact]
    public async Task DiscoveryWithNoCandidatesReturnsFailure()
    {
        var backend = new PandoraHotKeyPlaybackBackend(
            _ => Array.Empty<PandoraWindowEvaluation>(),
            _ => true,
            (_, _, _, _) => (true, 0));

        var result = await backend.ExecuteAsync(MediaAction.PlayPause, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("NoPandoraCandidates", result.Playback?.SelectionReason);
        Assert.Equal(0, result.Playback?.PandoraCandidateCount);
    }

    [Fact]
    public async Task DiscoveryWithMultipleCandidatesReturnsAmbiguousFailure()
    {
        var candidates = new[]
        {
            CreateMatch(0x71994, 1001),
            CreateMatch(0x71995, 1002)
        };

        var backend = new PandoraHotKeyPlaybackBackend(
            _ => candidates,
            _ => true,
            (_, _, _, _) => (true, 0));

        var result = await backend.ExecuteAsync(MediaAction.Next, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("MultiplePandoraCandidates", result.Playback?.SelectionReason);
        Assert.Equal(2, result.Playback?.PandoraCandidateCount);
    }

    [Fact]
    public async Task PostMessageFailureIsReported()
    {
        var backend = new PandoraHotKeyPlaybackBackend(
            _ => new[] { CreateMatch(0x71994, 1001) },
            _ => true,
            (_, _, _, _) => (false, 5));

        var result = await backend.ExecuteAsync(MediaAction.Previous, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("PostMessageFailed", result.Playback?.SelectionReason);
        Assert.Equal(false, result.Playback?.PostMessageResult);
        Assert.Equal(5, result.Playback?.NativeError);
    }

    [Fact]
    public async Task UnsupportedActionFailsWithoutPosting()
    {
        var posted = false;
        var backend = new PandoraHotKeyPlaybackBackend(
            _ => new[] { CreateMatch(0x71994, 1001) },
            _ => true,
            (_, _, _, _) =>
            {
                posted = true;
                return (true, 0);
            });

        var result = await backend.ExecuteAsync(MediaAction.Stop, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("UnsupportedPandoraAction", result.Playback?.SelectionReason);
        Assert.False(posted);
    }

    private static PandoraWindowEvaluation CreateMatch(long hwnd, int pid)
    {
        var candidate = new PandoraWindowCandidate(
            new IntPtr(hwnd),
            string.Empty,
            "Pandora",
            pid,
            1,
            "Chrome_WidgetWin_0",
            false,
            IntPtr.Zero,
            IntPtr.Zero,
            IntPtr.Zero,
            0x06CF0000,
            0x00000100);

        return new PandoraWindowEvaluation(candidate, new PandoraWindowMatchResult(true, "Accepted"));
    }
}
