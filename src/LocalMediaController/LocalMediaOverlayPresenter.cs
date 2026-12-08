using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace LocalMediaController;

internal sealed class LocalMediaOverlayPresenter : IDisposable
{
    private const double OverlayWidthDip = 320d;
    private const double BottomMarginDip = 64d;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _hideTimer;
    private LocalMediaOverlayWindow? _window;

    public LocalMediaOverlayPresenter(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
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

        RawInputInterop.ThrowLastErrorIf(!RawInputInterop.ShowWindow(handle, RawInputInterop.SW_SHOWNOACTIVATE), "ShowWindow");
        RawInputInterop.ThrowLastErrorIf(!RawInputInterop.SetWindowPos(
            handle,
            RawInputInterop.HWND_TOPMOST,
            0,
            0,
            0,
            0,
            RawInputInterop.SWP_NOMOVE | RawInputInterop.SWP_NOSIZE | RawInputInterop.SWP_NOACTIVATE | RawInputInterop.SWP_SHOWWINDOW), "SetWindowPos");

        _hideTimer.Stop();
        _hideTimer.Start();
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
        _window?.Dismiss();
    }

    public void Dispose()
    {
        _hideTimer.Stop();
        _hideTimer.Tick -= HideTimer_Tick;

        if (_window is null)
        {
            return;
        }

        _window.HideOverlayWindow();
        _window.Close();
        _window = null;
    }
}
