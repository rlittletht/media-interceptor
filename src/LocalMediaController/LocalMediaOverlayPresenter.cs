using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using LocalMediaController.Core;

namespace LocalMediaController;

internal sealed class LocalMediaOverlayPresenter : IDisposable
{
    private const double OverlayWidthDip = 320d;
    private const double BottomMarginDip = 64d;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _hideTimer;
    private readonly Action<string>? _diagnostic;
    private readonly OverlayLifecycleController _lifecycleController = new();
    private bool _overlayAnimationsEnabled = true;
    private LocalMediaOverlayWindow? _window;

    public LocalMediaOverlayPresenter(Dispatcher dispatcher, Action<string>? diagnostic = null)
    {
        _dispatcher = dispatcher;
        _diagnostic = diagnostic;
        _hideTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(1400)
        };
        _hideTimer.Tick += HideTimer_Tick;
    }

    public void Show(LocalMediaOverlayDisplay display, nint targetWindowHandle)
    {
        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(() => Show(display, targetWindowHandle));
            return;
        }

        var window = EnsureWindow();
        var wasVisible = window.IsVisible;
        var presentation = _lifecycleController.OnPresentationRequested(wasVisible);

        Log($"presentation requested | generation={presentation.Generation} | wasVisible={wasVisible} | phaseAfter={presentation.PhaseAfterPresentation}");

        if (presentation.CancelFadeIn || presentation.CancelFadeOut)
        {
            window.CancelOpacityAnimations();
            Log($"animation cancelled | generation={presentation.Generation} | cancelFadeIn={presentation.CancelFadeIn} | cancelFadeOut={presentation.CancelFadeOut}");
        }

        window.PrepareForShow();
        window.ApplyDisplay(display);
        window.Width = OverlayWidthDip;
        window.UpdateLayout();

        PositionWindow(window, targetWindowHandle);

        var handle = new WindowInteropHelper(window).EnsureHandle();
        window.ApplyNativeStyles();

        if (!window.IsVisible)
        {
            window.Show();
        }

        var showWindowResult = RawInputInterop.ShowWindow(handle, RawInputInterop.SW_SHOWNOACTIVATE);
        var isVisibleAfterShow = RawInputInterop.IsWindowVisible(handle);
        Log($"ShowWindow invoked | generation={presentation.Generation} | return={showWindowResult} | isVisibleAfter={isVisibleAfterShow}");
        if (!OverlayNativeShowPolicy.ShouldContinueAfterShowWindow(showWindowResult, isVisibleAfterShow))
        {
            throw new InvalidOperationException("Overlay window did not become visible after ShowWindow.");
        }

        RawInputInterop.ThrowLastErrorIf(!RawInputInterop.SetWindowPos(
            handle,
            RawInputInterop.HWND_TOPMOST,
            0,
            0,
            0,
            0,
            RawInputInterop.SWP_NOMOVE | RawInputInterop.SWP_NOSIZE | RawInputInterop.SWP_NOACTIVATE | RawInputInterop.SWP_SHOWWINDOW), "SetWindowPos");

        if (presentation.StartFadeIn && _overlayAnimationsEnabled)
        {
            Log($"fade-in start | generation={presentation.Generation}");
            window.StartFadeIn(() =>
            {
                var completion = _lifecycleController.OnFadeInCompleted(presentation.Generation);
                Log($"fade-in completion | generation={presentation.Generation} | stale={completion.IsStale} | phase={completion.PhaseAfterCompletion}");
            });
        }
        else if (presentation.StartFadeIn)
        {
            window.CancelOpacityAnimations();
            window.Opacity = 1d;
            var completion = _lifecycleController.OnFadeInCompleted(presentation.Generation);
            Log($"fade-in completion | generation={presentation.Generation} | stale={completion.IsStale} | phase={completion.PhaseAfterCompletion} | reason=animationsDisabled");
        }

        RestartDismissTimer(presentation.Generation, "presentation");
        Log($"presentation completed | generation={presentation.Generation} | isVisibleBefore={wasVisible} | isVisibleAfter={window.IsVisible}");
    }

    public void SetOverlayAnimationsEnabled(bool enabled)
    {
        _overlayAnimationsEnabled = enabled;
        Log($"overlay animation option changed | enabled={enabled}");
    }

    private void PositionWindow(LocalMediaOverlayWindow window, nint targetWindowHandle)
    {
        var monitor = ResolveMonitorHandle(targetWindowHandle);
        var monitorInfo = new RawInputInterop.MonitorInfo
        {
            Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<RawInputInterop.MonitorInfo>()
        };

        if (!RawInputInterop.GetMonitorInfo(monitor, ref monitorInfo))
        {
            throw new Win32Exception(System.Runtime.InteropServices.Marshal.GetLastPInvokeError(), "GetMonitorInfo failed");
        }

        var dpi = ResolveDpi(targetWindowHandle);
        var scale = 96d / dpi;

        var workLeft = monitorInfo.Work.Left * scale;
        var workTop = monitorInfo.Work.Top * scale;
        var workRight = monitorInfo.Work.Right * scale;
        var workBottom = monitorInfo.Work.Bottom * scale;

        var width = Math.Max(window.Width, window.ActualWidth);
        var height = Math.Max(window.MinHeight, window.ActualHeight);

        var x = workLeft + ((workRight - workLeft) - width) / 2d;
        var y = workBottom - BottomMarginDip - height;

        x = Math.Clamp(x, workLeft, Math.Max(workLeft, workRight - width));
        y = Math.Clamp(y, workTop, Math.Max(workTop, workBottom - height));

        window.Left = x;
        window.Top = y;
    }

    private static double ResolveDpi(nint targetWindowHandle)
    {
        if (targetWindowHandle != 0)
        {
            var dpi = RawInputInterop.GetDpiForWindow((IntPtr)targetWindowHandle);
            if (dpi > 0)
            {
                return dpi;
            }
        }

        return 96d;
    }

    private static IntPtr ResolveMonitorHandle(nint targetWindowHandle)
    {
        if (targetWindowHandle != 0)
        {
            var monitor = RawInputInterop.MonitorFromWindow((IntPtr)targetWindowHandle, RawInputInterop.MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero)
            {
                return monitor;
            }
        }

        var foreground = RawInputInterop.GetForegroundWindow();
        if (foreground != IntPtr.Zero)
        {
            var monitor = RawInputInterop.MonitorFromWindow(foreground, RawInputInterop.MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero)
            {
                return monitor;
            }
        }

        var primary = RawInputInterop.MonitorFromWindow(IntPtr.Zero, RawInputInterop.MONITOR_DEFAULTTOPRIMARY);
        if (primary == IntPtr.Zero)
        {
            throw new InvalidOperationException("Unable to resolve monitor for local media overlay.");
        }

        return primary;
    }

    private LocalMediaOverlayWindow EnsureWindow()
    {
        if (_window is not null)
        {
            return _window;
        }

        _window = new LocalMediaOverlayWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Topmost = true
        };

        return _window;
    }

    private void HideTimer_Tick(object? sender, EventArgs e)
    {
        _hideTimer.Stop();
        Log("dismiss timer tick");

        if (_window is null)
        {
            return;
        }

        var animationsEnabled = _overlayAnimationsEnabled && SystemParameters.ClientAreaAnimation;
        var dismiss = _lifecycleController.OnDismissTimerTick(animationsEnabled);
        Log($"dismiss evaluation | generation={dismiss.Generation} | startFadeOut={dismiss.StartFadeOut} | hideImmediately={dismiss.HideImmediately}");

        if (dismiss.HideImmediately)
        {
            Log($"window hide | generation={dismiss.Generation} | reason=animationsDisabled");
            _window.HideOverlayWindow();
            _lifecycleController.OnWindowHidden();
            return;
        }

        if (!dismiss.StartFadeOut)
        {
            return;
        }

        Log($"fade-out start | generation={dismiss.Generation}");
        _window.StartFadeOut(() =>
        {
            var completion = _lifecycleController.OnFadeOutCompleted(dismiss.Generation);
            Log($"fade-out completion | generation={dismiss.Generation} | stale={completion.IsStale} | hide={completion.HideWindow} | phase={completion.PhaseAfterCompletion}");
            if (!completion.HideWindow)
            {
                return;
            }

            Log($"window hide | generation={dismiss.Generation} | reason=fadeOutCompleted");
            _window.HideOverlayWindow();
            _lifecycleController.OnWindowHidden();
        });
    }

    public void Dispose()
    {
        StopDismissTimer("dispose");
        _hideTimer.Stop();
        _hideTimer.Tick -= HideTimer_Tick;

        if (_window is null)
        {
            return;
        }

        _window.HideOverlayWindow();
        _lifecycleController.OnWindowHidden();
        _window.Close();
        _window = null;
    }

    private void RestartDismissTimer(long generation, string reason)
    {
        if (_hideTimer.IsEnabled)
        {
            _hideTimer.Stop();
            Log($"dismiss timer stop | generation={generation} | reason={reason}");
        }

        _hideTimer.Start();
        Log($"dismiss timer start | generation={generation} | reason={reason} | intervalMs={_hideTimer.Interval.TotalMilliseconds:0}");
    }

    private void StopDismissTimer(string reason)
    {
        if (!_hideTimer.IsEnabled)
        {
            return;
        }

        _hideTimer.Stop();
        Log($"dismiss timer stop | generation={_lifecycleController.GetSnapshot().CurrentGeneration} | reason={reason}");
    }

    private void Log(string message)
    {
        _diagnostic?.Invoke($"{DateTimeOffset.Now:O} | LocalOverlayLifecycle | {message}");
    }
}
