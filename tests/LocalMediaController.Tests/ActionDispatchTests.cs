using LocalMediaController.Core;

namespace LocalMediaController.Tests;

public sealed class ActionDispatchTests
{
    [Fact]
    public void DispatchPolicyRejectsReleaseFromRawInput()
    {
        var request = new MediaActionRequest(MediaAction.VolumeUp, true, MediaCommandSource.RawInput, "sig", DateTimeOffset.UtcNow);
        var context = new DispatchContext(true, true, true, true, "EligibleRdpFullScreen");

        var decision = MediaActionDispatchPolicy.Evaluate(request, context);

        Assert.False(decision.ShouldDispatch);
        Assert.Equal("ReleaseReport", decision.Reason);
    }

    [Fact]
    public void DispatchPolicyRequiresSuppressionForRawInput()
    {
        var request = new MediaActionRequest(MediaAction.VolumeUp, false, MediaCommandSource.RawInput, "sig", DateTimeOffset.UtcNow);
        var context = new DispatchContext(true, false, true, true, "EligibleRdpFullScreen");

        var decision = MediaActionDispatchPolicy.Evaluate(request, context);

        Assert.False(decision.ShouldDispatch);
        Assert.Equal("SuppressionDisabled", decision.Reason);
    }

    [Fact]
    public void DispatchPolicyRejectsNonRdpForegroundForRawInput()
    {
        var request = new MediaActionRequest(MediaAction.VolumeUp, false, MediaCommandSource.RawInput, "sig", DateTimeOffset.UtcNow);
        var context = new DispatchContext(true, true, false, false, "ForegroundNotRdpClient");

        var decision = MediaActionDispatchPolicy.Evaluate(request, context);

        Assert.False(decision.ShouldDispatch);
        Assert.Equal("ForegroundNotRdp", decision.Reason);
    }

    [Fact]
    public void DispatchPolicyRejectsKeyboardHookSource()
    {
        var request = new MediaActionRequest(MediaAction.VolumeUp, false, MediaCommandSource.KeyboardHook, "sig", DateTimeOffset.UtcNow);
        var context = new DispatchContext(true, true, true, true, "EligibleRdpFullScreen");

        var decision = MediaActionDispatchPolicy.Evaluate(request, context);

        Assert.False(decision.ShouldDispatch);
        Assert.Equal("DiagnosticSourceNotDispatchable", decision.Reason);
    }

    [Fact]
    public void DispatchPolicyAllowsManualDispatchWhenEnabled()
    {
        var request = new MediaActionRequest(MediaAction.VolumeUp, true, MediaCommandSource.Manual, "sig", DateTimeOffset.UtcNow);
        var context = new DispatchContext(true, false, false, false, "SuppressionDisabled");

        var decision = MediaActionDispatchPolicy.Evaluate(request, context);

        Assert.True(decision.ShouldDispatch);
        Assert.Equal("ManualDispatch", decision.Reason);
    }

    [Fact]
    public void DispatchPolicyAllowsRawInputWhenAllRequiredInputsAreTrue()
    {
        var request = new MediaActionRequest(MediaAction.VolumeUp, false, MediaCommandSource.RawInput, "sig", DateTimeOffset.UtcNow);
        var context = new DispatchContext(true, true, true, true, "EligibleRdpFullScreen");

        var decision = MediaActionDispatchPolicy.Evaluate(request, context);

        Assert.True(decision.ShouldDispatch);
        Assert.Equal("RawInputDispatch", decision.Reason);
    }

    [Fact]
    public void DispatchPolicyRejectsIneligibleRdpWindow()
    {
        var request = new MediaActionRequest(MediaAction.VolumeUp, false, MediaCommandSource.RawInput, "sig", DateTimeOffset.UtcNow);
        var context = new DispatchContext(true, true, true, false, "RdpNotFullScreen");

        var decision = MediaActionDispatchPolicy.Evaluate(request, context);

        Assert.False(decision.ShouldDispatch);
        Assert.Equal("InterceptionIneligible:RdpNotFullScreen", decision.Reason);
    }

    [Fact]
    public async Task DispatcherSkipsDuplicateNonVolumeActions()
    {
        var volume = new FakeVolumeService();
        var media = new FakeMediaPlaybackService();
        var dispatcher = new LocalMediaActionDispatcher(volume, media, new MediaActionDeduplicator(TimeSpan.FromMilliseconds(250)), 0.02f);
        var context = new DispatchContext(true, true, true, true, "EligibleRdpFullScreen");
        var now = DateTimeOffset.UtcNow;

        var first = await dispatcher.DispatchAsync(new MediaActionRequest(MediaAction.PlayPause, false, MediaCommandSource.RawInput, "A", now), context, CancellationToken.None);
        var second = await dispatcher.DispatchAsync(new MediaActionRequest(MediaAction.PlayPause, false, MediaCommandSource.RawInput, "A", now.AddMilliseconds(10)), context, CancellationToken.None);

        Assert.True(first.Executed);
        Assert.False(second.Executed);
        Assert.Equal("DuplicateSkipped", second.Reason);
        Assert.Equal(1, media.CallCount);
    }

    [Fact]
    public async Task DispatcherAllowsRepeatedVolumeActions()
    {
        var volume = new FakeVolumeService();
        var media = new FakeMediaPlaybackService();
        var dispatcher = new LocalMediaActionDispatcher(volume, media, new MediaActionDeduplicator(TimeSpan.FromMilliseconds(250)), 0.02f);
        var context = new DispatchContext(true, true, true, true, "EligibleRdpFullScreen");
        var now = DateTimeOffset.UtcNow;

        var first = await dispatcher.DispatchAsync(new MediaActionRequest(MediaAction.VolumeUp, false, MediaCommandSource.RawInput, "A", now), context, CancellationToken.None);
        var second = await dispatcher.DispatchAsync(new MediaActionRequest(MediaAction.VolumeUp, false, MediaCommandSource.RawInput, "A", now.AddMilliseconds(10)), context, CancellationToken.None);

        Assert.True(first.Executed);
        Assert.True(second.Executed);
        Assert.Equal(2, volume.VolumeUpCalls);
    }

    [Fact]
    public void VolumeMathClampsRange()
    {
        Assert.Equal(0f, VolumeMath.ClampScalar(-0.2f));
        Assert.Equal(1f, VolumeMath.ClampScalar(2.5f));
        Assert.Equal(0.35f, VolumeMath.ClampScalar(0.35f));
    }

    [Fact]
    public void VolumeMathClampStepUsesDefaultForInvalid()
    {
        Assert.Equal(0.02f, VolumeMath.ClampStep(0f));
        Assert.Equal(0.02f, VolumeMath.ClampStep(float.NaN));
        Assert.Equal(0.5f, VolumeMath.ClampStep(0.5f));
        Assert.Equal(1f, VolumeMath.ClampStep(1.2f));
    }

    private sealed class FakeVolumeService : ILocalVolumeService
    {
        public int VolumeUpCalls { get; private set; }

        public Task<OperationResult> VolumeUpAsync(float stepScalar, CancellationToken cancellationToken)
        {
            VolumeUpCalls++;
            return Task.FromResult(OperationResult.Ok($"VolumeUp {stepScalar}"));
        }

        public Task<OperationResult> VolumeDownAsync(float stepScalar, CancellationToken cancellationToken)
        {
            return Task.FromResult(OperationResult.Ok($"VolumeDown {stepScalar}"));
        }

        public Task<OperationResult> ToggleMuteAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult(OperationResult.Ok("Mute"));
        }

        public Task<VolumeState> GetStateAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult(new VolumeState(true, 0.5f, false, "ok"));
        }
    }

    private sealed class FakeMediaPlaybackService : ILocalMediaPlaybackService
    {
        public int CallCount { get; private set; }

        public Task<OperationResult> ExecuteAsync(MediaAction action, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(OperationResult.Ok(action.ToString()));
        }
    }
}
