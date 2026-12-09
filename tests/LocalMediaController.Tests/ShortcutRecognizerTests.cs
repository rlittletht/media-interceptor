using LocalMediaController.Core;

namespace LocalMediaController.Tests;

public sealed class ShortcutRecognizerTests
{
    [Fact]
    public void TryCreatePhysicalState_IgnoresWindowsModifiers()
    {
        var parsed = ShortcutRecognizer.TryCreatePhysicalState("LWin+LCtrl", out var state);

        Assert.True(parsed);
        Assert.True(state.LeftCtrl);
        Assert.False(state.RightCtrl);
        Assert.False(state.LeftAlt);
        Assert.False(state.RightAlt);
        Assert.False(state.LeftShift);
        Assert.False(state.RightShift);
    }

    [Fact]
    public void TryGetPrimaryVirtualKey_ParsesRecognizedWinE()
    {
        var parsed = ShortcutRecognizer.TryGetPrimaryVirtualKey("Win+E", out var vk);

        Assert.True(parsed);
        Assert.Equal((uint)0x45, vk);
    }

    [Fact]
    public void TryGetPrimaryVirtualKey_ParsesRecognizedWinCtrl1()
    {
        var parsed = ShortcutRecognizer.TryGetPrimaryVirtualKey("Win+Ctrl+1", out var vk);

        Assert.True(parsed);
        Assert.Equal((uint)0x31, vk);
    }
}
