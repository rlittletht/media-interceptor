using System.Diagnostics;
using LocalMediaController.Core;

namespace LocalMediaController;

internal sealed class RdpWindowStateMonitor
{
    private const int FullScreenTolerancePx = 2;

    public RdpInterceptionSnapshot CaptureSnapshot()
    {
        return CaptureSnapshot(IntPtr.Zero);
    }

    internal RdpInterceptionSnapshot CaptureSnapshot(IntPtr preferredForegroundWindow)
    {
        var foreground = preferredForegroundWindow == IntPtr.Zero
            ? RawInputInterop.GetForegroundWindow()
            : preferredForegroundWindow;
        if (foreground == IntPtr.Zero)
        {
            return RdpInterceptionSnapshot.Empty;
        }

        var root = ResolveRootWindow(foreground);
        var rootForEval = root == IntPtr.Zero ? foreground : root;

        var pid = 0;
        var processName = string.Empty;
        RawInputInterop.GetWindowThreadProcessId(foreground, out var processIdValue);
        pid = (int)processIdValue;
        processName = ResolveProcessName(pid);

        var className = ReadClassName(rootForEval);
        var style = unchecked((uint)RawInputInterop.GetWindowLongPtr(rootForEval, RawInputInterop.GWL_STYLE).ToInt64());
        var exStyle = unchecked((uint)RawInputInterop.GetWindowLongPtr(rootForEval, RawInputInterop.GWL_EXSTYLE).ToInt64());

        var isRdp = KeyboardHookSuppressionPolicy.IsRdpForegroundProcess(processName);
        var isIconic = RawInputInterop.IsIconic(rootForEval);
        var isZoomed = RawInputInterop.IsZoomed(rootForEval);

        var hasWindowRect = RawInputInterop.GetWindowRect(rootForEval, out var windowRect);
        var dwmStatus = RawInputInterop.DwmGetWindowAttribute(
            rootForEval,
            RawInputInterop.DWMWA_EXTENDED_FRAME_BOUNDS,
            out var extendedFrameRect,
            MarshalSizeOfRect());
        var hasExtendedFrameRect = dwmStatus == 0;

        var boundsForEvaluation = hasExtendedFrameRect
            ? extendedFrameRect
            : windowRect;

        var monitor = RawInputInterop.MonitorFromWindow(rootForEval, RawInputInterop.MONITOR_DEFAULTTONEAREST);
        var monitorInfo = new RawInputInterop.MonitorInfo
        {
            Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<RawInputInterop.MonitorInfo>()
        };

        var hasMonitor = monitor != IntPtr.Zero && RawInputInterop.GetMonitorInfo(monitor, ref monitorInfo);
        if (!hasMonitor)
        {
            monitorInfo.Monitor = default;
            monitorInfo.Work = default;
        }

        var virtualLeft = RawInputInterop.GetSystemMetrics(RawInputInterop.SM_XVIRTUALSCREEN);
        var virtualTop = RawInputInterop.GetSystemMetrics(RawInputInterop.SM_YVIRTUALSCREEN);
        var virtualWidth = RawInputInterop.GetSystemMetrics(RawInputInterop.SM_CXVIRTUALSCREEN);
        var virtualHeight = RawInputInterop.GetSystemMetrics(RawInputInterop.SM_CYVIRTUALSCREEN);
        var virtualRight = virtualLeft + virtualWidth;
        var virtualBottom = virtualTop + virtualHeight;

        var classification = RdpFullScreenClassifier.Classify(
            new FullScreenClassificationInput(
                isRdp,
                isIconic,
                isZoomed,
                hasWindowRect,
                new RectSnapshot(windowRect.Left, windowRect.Top, windowRect.Right, windowRect.Bottom),
                hasExtendedFrameRect,
                new RectSnapshot(extendedFrameRect.Left, extendedFrameRect.Top, extendedFrameRect.Right, extendedFrameRect.Bottom),
                hasMonitor,
                new RectSnapshot(monitorInfo.Monitor.Left, monitorInfo.Monitor.Top, monitorInfo.Monitor.Right, monitorInfo.Monitor.Bottom),
                new RectSnapshot(monitorInfo.Work.Left, monitorInfo.Work.Top, monitorInfo.Work.Right, monitorInfo.Work.Bottom),
                new RectSnapshot(virtualLeft, virtualTop, virtualRight, virtualBottom),
                FullScreenTolerancePx));

        var fullScreen = classification.IsFullScreen;
        var fullScreenReason = classification.Reason;
        var spansVirtual = classification.SpansVirtualDesktop;

        var eligible = isRdp && !isIconic && fullScreen;
        var eligibilityReason = eligible
            ? "EligibleRdpFullScreen"
            : !isRdp
                ? "ForegroundNotRdpClient"
                : isIconic
                    ? "WindowMinimized"
                    : $"FullScreenRequired:{fullScreenReason}";

        return new RdpInterceptionSnapshot(
            processName,
            pid,
            foreground,
            rootForEval,
            className,
            style,
            exStyle,
            isZoomed,
            isIconic,
            isRdp,
            fullScreen,
            fullScreenReason,
            eligible,
            eligibilityReason,
            hasWindowRect,
            windowRect.Left,
            windowRect.Top,
            windowRect.Right,
            windowRect.Bottom,
            hasExtendedFrameRect,
            extendedFrameRect.Left,
            extendedFrameRect.Top,
            extendedFrameRect.Right,
            extendedFrameRect.Bottom,
            monitorInfo.Monitor.Left,
            monitorInfo.Monitor.Top,
            monitorInfo.Monitor.Right,
            monitorInfo.Monitor.Bottom,
            monitorInfo.Work.Left,
            monitorInfo.Work.Top,
            monitorInfo.Work.Right,
            monitorInfo.Work.Bottom,
            spansVirtual,
            virtualLeft,
            virtualTop,
            virtualRight,
            virtualBottom);
    }

    private static IntPtr ResolveRootWindow(IntPtr hwnd)
    {
        var root = RawInputInterop.GetAncestor(hwnd, RawInputInterop.GA_ROOT);
        return root == IntPtr.Zero ? hwnd : root;
    }

    private static string ResolveProcessName(int processId)
    {
        if (processId <= 0)
        {
            return "(unknown)";
        }

        try
        {
            return Process.GetProcessById(processId).ProcessName;
        }
        catch
        {
            return "(unknown)";
        }
    }

    private static string ReadClassName(IntPtr hwnd)
    {
        var classBuffer = new char[256];
        var classLength = RawInputInterop.GetClassName(hwnd, classBuffer, classBuffer.Length);
        return classLength > 0
            ? new string(classBuffer, 0, classLength)
            : "(unknown)";
    }

    private static int MarshalSizeOfRect()
    {
        return System.Runtime.InteropServices.Marshal.SizeOf<RawInputInterop.Rect>();
    }

}
