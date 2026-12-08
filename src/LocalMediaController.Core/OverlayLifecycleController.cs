namespace LocalMediaController.Core;

public enum OverlayVisibilityPhase
{
    Hidden,
    FadingIn,
    Visible,
    FadingOut
}

public static class OverlayNativeShowPolicy
{
    public static bool ShouldContinueAfterShowWindow(int showWindowReturnValue, bool isWindowVisibleAfterCall)
    {
        _ = showWindowReturnValue;
        return isWindowVisibleAfterCall;
    }
}

public readonly record struct OverlayPresentationDecision(
    long Generation,
    bool RestartDismissTimer,
    bool CancelFadeIn,
    bool CancelFadeOut,
    bool StartFadeIn,
    OverlayVisibilityPhase PhaseAfterPresentation);

public readonly record struct OverlayDismissDecision(
    bool StartFadeOut,
    bool HideImmediately,
    long Generation);

public readonly record struct OverlayFadeCompletionDecision(
    bool IsStale,
    bool HideWindow,
    OverlayVisibilityPhase PhaseAfterCompletion);

public readonly record struct OverlayLifecycleSnapshot(
    long CurrentGeneration,
    OverlayVisibilityPhase Phase,
    bool IsDismissTimerActive,
    long ActiveFadeInGeneration,
    long ActiveFadeOutGeneration);

public sealed class OverlayLifecycleController
{
    private long _generation;
    private OverlayVisibilityPhase _phase = OverlayVisibilityPhase.Hidden;
    private bool _dismissTimerActive;
    private long _fadeInGeneration;
    private long _fadeOutGeneration;

    public OverlayPresentationDecision OnPresentationRequested(bool isWindowVisible)
    {
        _generation++;

        var cancelFadeIn = _phase == OverlayVisibilityPhase.FadingIn;
        var cancelFadeOut = _phase == OverlayVisibilityPhase.FadingOut;

        _dismissTimerActive = true;
        _fadeOutGeneration = 0;

        var startFadeIn = !isWindowVisible;
        if (startFadeIn)
        {
            _phase = OverlayVisibilityPhase.FadingIn;
            _fadeInGeneration = _generation;
        }
        else
        {
            _phase = OverlayVisibilityPhase.Visible;
            _fadeInGeneration = 0;
        }

        return new OverlayPresentationDecision(
            _generation,
            RestartDismissTimer: true,
            CancelFadeIn: cancelFadeIn,
            CancelFadeOut: cancelFadeOut,
            StartFadeIn: startFadeIn,
            PhaseAfterPresentation: _phase);
    }

    public OverlayDismissDecision OnDismissTimerTick(bool animationsEnabled)
    {
        if (!_dismissTimerActive)
        {
            return new OverlayDismissDecision(false, false, _generation);
        }

        _dismissTimerActive = false;

        if (!animationsEnabled)
        {
            _phase = OverlayVisibilityPhase.Hidden;
            _fadeInGeneration = 0;
            _fadeOutGeneration = 0;
            return new OverlayDismissDecision(false, true, _generation);
        }

        _phase = OverlayVisibilityPhase.FadingOut;
        _fadeInGeneration = 0;
        _fadeOutGeneration = _generation;
        return new OverlayDismissDecision(true, false, _generation);
    }

    public OverlayFadeCompletionDecision OnFadeInCompleted(long generation)
    {
        var stale = generation != _generation || generation != _fadeInGeneration || _phase != OverlayVisibilityPhase.FadingIn;
        if (stale)
        {
            return new OverlayFadeCompletionDecision(true, false, _phase);
        }

        _phase = OverlayVisibilityPhase.Visible;
        _fadeInGeneration = 0;
        return new OverlayFadeCompletionDecision(false, false, _phase);
    }

    public OverlayFadeCompletionDecision OnFadeOutCompleted(long generation)
    {
        var stale = generation != _generation || generation != _fadeOutGeneration || _phase != OverlayVisibilityPhase.FadingOut;
        if (stale)
        {
            return new OverlayFadeCompletionDecision(true, false, _phase);
        }

        _phase = OverlayVisibilityPhase.Hidden;
        _fadeOutGeneration = 0;
        return new OverlayFadeCompletionDecision(false, true, _phase);
    }

    public void OnWindowHidden()
    {
        _dismissTimerActive = false;
        _phase = OverlayVisibilityPhase.Hidden;
        _fadeInGeneration = 0;
        _fadeOutGeneration = 0;
    }

    public OverlayLifecycleSnapshot GetSnapshot()
    {
        return new OverlayLifecycleSnapshot(
            _generation,
            _phase,
            _dismissTimerActive,
            _fadeInGeneration,
            _fadeOutGeneration);
    }
}
