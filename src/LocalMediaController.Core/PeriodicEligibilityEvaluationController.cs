namespace LocalMediaController.Core;

public sealed class PeriodicEligibilityEvaluationController(Action startTimer, Action stopTimer)
{
    private readonly Action _startTimer = startTimer ?? throw new ArgumentNullException(nameof(startTimer));
    private readonly Action _stopTimer = stopTimer ?? throw new ArgumentNullException(nameof(stopTimer));
    private bool _initialized;
    private bool _enabled;

    public bool IsEnabled => _enabled;

    public void Initialize(bool enabled)
    {
        if (_initialized)
        {
            SetEnabled(enabled);
            return;
        }

        _initialized = true;
        _enabled = enabled;

        if (enabled)
        {
            _startTimer();
        }
    }

    public void SetEnabled(bool enabled)
    {
        if (!_initialized)
        {
            Initialize(enabled);
            return;
        }

        if (_enabled == enabled)
        {
            return;
        }

        _enabled = enabled;
        if (enabled)
        {
            _startTimer();
        }
        else
        {
            _stopTimer();
        }
    }

    public void Stop()
    {
        if (_enabled)
        {
            _enabled = false;
            _stopTimer();
            return;
        }

        if (_initialized)
        {
            _stopTimer();
        }
    }
}
