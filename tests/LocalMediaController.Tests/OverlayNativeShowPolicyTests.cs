using LocalMediaController.Core;

namespace LocalMediaController.Tests;

public sealed class OverlayNativeShowPolicyTests
{
    [Fact]
    public void ShowWindowZeroReturnStillContinuesWhenWindowVisible()
    {
        var shouldContinue = OverlayNativeShowPolicy.ShouldContinueAfterShowWindow(0, isWindowVisibleAfterCall: true);

        Assert.True(shouldContinue);
    }

    [Fact]
    public void ShowWindowNonZeroReturnContinuesWhenWindowVisible()
    {
        var shouldContinue = OverlayNativeShowPolicy.ShouldContinueAfterShowWindow(1, isWindowVisibleAfterCall: true);

        Assert.True(shouldContinue);
    }

    [Fact]
    public void ShowWindowAnyReturnDoesNotContinueWhenWindowNotVisible()
    {
        Assert.False(OverlayNativeShowPolicy.ShouldContinueAfterShowWindow(0, isWindowVisibleAfterCall: false));
        Assert.False(OverlayNativeShowPolicy.ShouldContinueAfterShowWindow(1, isWindowVisibleAfterCall: false));
    }
}
