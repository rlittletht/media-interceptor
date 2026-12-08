namespace LocalMediaController.Core;

public readonly record struct RectSnapshot(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

public readonly record struct FullScreenClassificationInput(
    bool IsRdpProcess,
    bool IsIconic,
    bool IsZoomed,
    bool HasWindowBounds,
    RectSnapshot WindowBounds,
    bool HasExtendedFrameBounds,
    RectSnapshot ExtendedFrameBounds,
    bool HasMonitorBounds,
    RectSnapshot MonitorBounds,
    RectSnapshot MonitorWorkBounds,
    RectSnapshot VirtualBounds,
    int TolerancePixels);

public readonly record struct FullScreenClassificationResult(
    bool IsFullScreen,
    bool SpansVirtualDesktop,
    string Reason);

public static class RdpFullScreenClassifier
{
    public static FullScreenClassificationResult Classify(FullScreenClassificationInput input)
    {
        if (!input.IsRdpProcess)
        {
            return new FullScreenClassificationResult(false, false, "ForegroundNotRdpClient");
        }

        if (input.IsIconic)
        {
            return new FullScreenClassificationResult(false, false, "WindowMinimized");
        }

        if (!input.HasWindowBounds)
        {
            return new FullScreenClassificationResult(false, false, "WindowRectUnavailable");
        }

        var target = input.HasExtendedFrameBounds ? input.ExtendedFrameBounds : input.WindowBounds;

        if (!input.HasMonitorBounds)
        {
            return new FullScreenClassificationResult(false, false, "MonitorBoundsUnavailable");
        }

        var monitorMatch =
            IsNear(target.Left, input.MonitorBounds.Left, input.TolerancePixels) &&
            IsNear(target.Top, input.MonitorBounds.Top, input.TolerancePixels) &&
            IsNear(target.Right, input.MonitorBounds.Right, input.TolerancePixels) &&
            IsNear(target.Bottom, input.MonitorBounds.Bottom, input.TolerancePixels);

        var spansVirtual = input.VirtualBounds.Width > 0 &&
                           input.VirtualBounds.Height > 0 &&
                           IsNear(target.Left, input.VirtualBounds.Left, input.TolerancePixels) &&
                           IsNear(target.Top, input.VirtualBounds.Top, input.TolerancePixels) &&
                           IsNear(target.Right, input.VirtualBounds.Right, input.TolerancePixels) &&
                           IsNear(target.Bottom, input.VirtualBounds.Bottom, input.TolerancePixels);

        if (!monitorMatch)
        {
            if (spansVirtual)
            {
                return new FullScreenClassificationResult(true, true, "MatchesVirtualDesktopBounds");
            }

            return new FullScreenClassificationResult(false, false, "BoundsDoNotMatchMonitor");
        }

        var workEqualsMonitor =
            input.MonitorWorkBounds.Left == input.MonitorBounds.Left &&
            input.MonitorWorkBounds.Top == input.MonitorBounds.Top &&
            input.MonitorWorkBounds.Right == input.MonitorBounds.Right &&
            input.MonitorWorkBounds.Bottom == input.MonitorBounds.Bottom;

        if (input.IsZoomed && workEqualsMonitor)
        {
            return new FullScreenClassificationResult(false, false, "ZoomedWithWorkAreaMatchingMonitor");
        }

        return new FullScreenClassificationResult(
            true,
            false,
            input.HasExtendedFrameBounds
                ? "MatchesMonitorBoundsExtendedFrame"
                : "MatchesMonitorBoundsWindowRectFallback");
    }

    private static bool IsNear(int a, int b, int tolerance)
    {
        return Math.Abs(a - b) <= tolerance;
    }
}
