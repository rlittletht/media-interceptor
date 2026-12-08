using LocalMediaController.Core;

namespace LocalMediaController.Tests;

public sealed class RdpFullScreenClassifierTests
{
    [Fact]
    public void NonRdpIsNotFullScreen()
    {
        var result = RdpFullScreenClassifier.Classify(CreateInput(isRdp: false, isIconic: false, isZoomed: false));

        Assert.False(result.IsFullScreen);
        Assert.Equal("ForegroundNotRdpClient", result.Reason);
    }

    [Fact]
    public void MinimizedRdpIsNotFullScreen()
    {
        var result = RdpFullScreenClassifier.Classify(CreateInput(isRdp: true, isIconic: true, isZoomed: false));

        Assert.False(result.IsFullScreen);
        Assert.Equal("WindowMinimized", result.Reason);
    }

    [Fact]
    public void FullScreenRdpByMonitorBoundsIsEligible()
    {
        var input = CreateInput(isRdp: true, isIconic: false, isZoomed: false) with
        {
            ExtendedFrameBounds = new RectSnapshot(0, 0, 1920, 1080),
            MonitorBounds = new RectSnapshot(0, 0, 1920, 1080),
            MonitorWorkBounds = new RectSnapshot(0, 0, 1920, 1040)
        };

        var result = RdpFullScreenClassifier.Classify(input);

        Assert.True(result.IsFullScreen);
        Assert.Equal("MatchesMonitorBoundsExtendedFrame", result.Reason);
    }

    [Fact]
    public void FullScreenRdpNotZoomedCanStillBeEligible()
    {
        var input = CreateInput(isRdp: true, isIconic: false, isZoomed: false) with
        {
            ExtendedFrameBounds = new RectSnapshot(0, 0, 1920, 1080),
            MonitorBounds = new RectSnapshot(0, 0, 1920, 1080),
            MonitorWorkBounds = new RectSnapshot(0, 0, 1920, 1080)
        };

        var result = RdpFullScreenClassifier.Classify(input);

        Assert.True(result.IsFullScreen);
    }

    [Fact]
    public void MaximizedAutoHideTaskbarCaseIsNotMisclassified()
    {
        var input = CreateInput(isRdp: true, isIconic: false, isZoomed: true) with
        {
            ExtendedFrameBounds = new RectSnapshot(0, 0, 1920, 1080),
            MonitorBounds = new RectSnapshot(0, 0, 1920, 1080),
            MonitorWorkBounds = new RectSnapshot(0, 0, 1920, 1080)
        };

        var result = RdpFullScreenClassifier.Classify(input);

        Assert.False(result.IsFullScreen);
        Assert.Equal("ZoomedWithWorkAreaMatchingMonitor", result.Reason);
    }

    [Fact]
    public void MultiMonitorSpanningFullScreenIsEligible()
    {
        var input = CreateInput(isRdp: true, isIconic: false, isZoomed: false) with
        {
            ExtendedFrameBounds = new RectSnapshot(-1920, 0, 1920, 1080),
            VirtualBounds = new RectSnapshot(-1920, 0, 1920, 1080),
            MonitorBounds = new RectSnapshot(-1920, 0, 0, 1080)
        };

        var result = RdpFullScreenClassifier.Classify(input);

        Assert.True(result.IsFullScreen);
        Assert.True(result.SpansVirtualDesktop);
        Assert.Equal("MatchesVirtualDesktopBounds", result.Reason);
    }

    private static FullScreenClassificationInput CreateInput(bool isRdp, bool isIconic, bool isZoomed)
    {
        return new FullScreenClassificationInput(
            IsRdpProcess: isRdp,
            IsIconic: isIconic,
            IsZoomed: isZoomed,
            HasWindowBounds: true,
            WindowBounds: new RectSnapshot(10, 10, 1910, 1060),
            HasExtendedFrameBounds: true,
            ExtendedFrameBounds: new RectSnapshot(10, 10, 1910, 1060),
            HasMonitorBounds: true,
            MonitorBounds: new RectSnapshot(0, 0, 1920, 1080),
            MonitorWorkBounds: new RectSnapshot(0, 0, 1920, 1040),
            VirtualBounds: new RectSnapshot(0, 0, 1920, 1080),
            TolerancePixels: 2);
    }
}
