namespace LocalMediaController.Tests;

public sealed class WinEventInteropTests
{
    [Fact]
    public void EventSystemForegroundConstantMatchesWin32()
    {
        Assert.Equal(0x0003u, RawInputInterop.EVENT_SYSTEM_FOREGROUND);
    }

    [Fact]
    public void EventObjectLocationChangeConstantMatchesWin32()
    {
        Assert.Equal(0x800Bu, RawInputInterop.EVENT_OBJECT_LOCATIONCHANGE);
    }

    [Fact]
    public void WinEventOutOfContextConstantMatchesWin32()
    {
        Assert.Equal(0x0000u, RawInputInterop.WINEVENT_OUTOFCONTEXT);
    }
}
