using LocalMediaController.Core;

namespace LocalMediaController.Tests;

public sealed class OverlayLifecycleControllerTests
{
    [Fact]
    public void HiddenShowThenTimeoutFadesAndHides()
    {
        var controller = new OverlayLifecycleController();

        var present = controller.OnPresentationRequested(isWindowVisible: false);
        Assert.True(present.RestartDismissTimer);
        Assert.True(present.StartFadeIn);

        var fadeInComplete = controller.OnFadeInCompleted(present.Generation);
        Assert.False(fadeInComplete.IsStale);

        var dismiss = controller.OnDismissTimerTick(animationsEnabled: true);
        Assert.True(dismiss.StartFadeOut);
        Assert.False(dismiss.HideImmediately);

        var fadeOutComplete = controller.OnFadeOutCompleted(dismiss.Generation);
        Assert.False(fadeOutComplete.IsStale);
        Assert.True(fadeOutComplete.HideWindow);
    }

    [Fact]
    public void VisibleUpdateThenTimeoutFadesAndHides()
    {
        var controller = new OverlayLifecycleController();
        var first = controller.OnPresentationRequested(isWindowVisible: false);
        controller.OnFadeInCompleted(first.Generation);

        var update = controller.OnPresentationRequested(isWindowVisible: true);
        Assert.True(update.RestartDismissTimer);
        Assert.False(update.StartFadeIn);

        var dismiss = controller.OnDismissTimerTick(animationsEnabled: true);
        Assert.True(dismiss.StartFadeOut);

        var fadeOutComplete = controller.OnFadeOutCompleted(dismiss.Generation);
        Assert.True(fadeOutComplete.HideWindow);
    }

    [Fact]
    public void RepeatedHiddenShowHideCyclesRemainStable()
    {
        var controller = new OverlayLifecycleController();

        for (var i = 0; i < 4; i++)
        {
            var present = controller.OnPresentationRequested(isWindowVisible: false);
            controller.OnFadeInCompleted(present.Generation);
            var dismiss = controller.OnDismissTimerTick(animationsEnabled: true);
            controller.OnFadeOutCompleted(dismiss.Generation);
            var snapshot = controller.GetSnapshot();
            Assert.Equal(OverlayVisibilityPhase.Hidden, snapshot.Phase);
            Assert.False(snapshot.IsDismissTimerActive);
        }
    }

    [Fact]
    public void NewPresentationDuringFadeInInvalidatesStaleFadeInCompletion()
    {
        var controller = new OverlayLifecycleController();

        var first = controller.OnPresentationRequested(isWindowVisible: false);
        var second = controller.OnPresentationRequested(isWindowVisible: true);

        var staleCompletion = controller.OnFadeInCompleted(first.Generation);
        Assert.True(staleCompletion.IsStale);

        var snapshot = controller.GetSnapshot();
        Assert.Equal(second.Generation, snapshot.CurrentGeneration);
        Assert.Equal(OverlayVisibilityPhase.Visible, snapshot.Phase);
    }

    [Fact]
    public void NewPresentationDuringFadeOutInvalidatesStaleFadeOutCompletion()
    {
        var controller = new OverlayLifecycleController();

        var first = controller.OnPresentationRequested(isWindowVisible: false);
        controller.OnFadeInCompleted(first.Generation);
        var dismiss = controller.OnDismissTimerTick(animationsEnabled: true);

        var second = controller.OnPresentationRequested(isWindowVisible: false);

        var staleFadeOut = controller.OnFadeOutCompleted(dismiss.Generation);
        Assert.True(staleFadeOut.IsStale);

        var snapshot = controller.GetSnapshot();
        Assert.Equal(second.Generation, snapshot.CurrentGeneration);
        Assert.NotEqual(OverlayVisibilityPhase.Hidden, snapshot.Phase);
    }

    [Fact]
    public void RepeatedPresentationRequestsKeepTimerActiveUntilSingleDismiss()
    {
        var controller = new OverlayLifecycleController();

        controller.OnPresentationRequested(isWindowVisible: false);
        controller.OnPresentationRequested(isWindowVisible: true);
        controller.OnPresentationRequested(isWindowVisible: true);

        var snapshotBeforeDismiss = controller.GetSnapshot();
        Assert.True(snapshotBeforeDismiss.IsDismissTimerActive);

        var dismiss = controller.OnDismissTimerTick(animationsEnabled: true);
        Assert.True(dismiss.StartFadeOut);

        var snapshotAfterDismiss = controller.GetSnapshot();
        Assert.False(snapshotAfterDismiss.IsDismissTimerActive);
    }

    [Fact]
    public void TimeoutWithAnimationsDisabledHidesImmediately()
    {
        var controller = new OverlayLifecycleController();
        var present = controller.OnPresentationRequested(isWindowVisible: false);
        controller.OnFadeInCompleted(present.Generation);

        var dismiss = controller.OnDismissTimerTick(animationsEnabled: false);
        Assert.False(dismiss.StartFadeOut);
        Assert.True(dismiss.HideImmediately);

        var snapshot = controller.GetSnapshot();
        Assert.Equal(OverlayVisibilityPhase.Hidden, snapshot.Phase);
        Assert.False(snapshot.IsDismissTimerActive);
    }
}
