using LocalMediaController.Core;

namespace LocalMediaController.Tests;

public sealed class ShortcutDefinitionParserTests
{
    [Fact]
    public void TryParse_ParsesSimpleShortcut()
    {
        var parsed = ShortcutDefinitionParser.TryParse("^A", out var pattern, out var error);

        Assert.True(parsed);
        Assert.Equal(string.Empty, error);
        Assert.Equal((uint)0x41, pattern.PrimaryVirtualKey);
        Assert.True(pattern.Ctrl.Required);
        Assert.Equal(ModifierSide.Any, pattern.Ctrl.Side);
        Assert.False(pattern.Alt.Required);
        Assert.False(pattern.Shift.Required);
    }

    [Fact]
    public void TryParse_ParsesSideSpecificModifiers()
    {
        var parsed = ShortcutDefinitionParser.TryParse("<^>!F3", out var pattern, out var error);

        Assert.True(parsed);
        Assert.Equal(string.Empty, error);
        Assert.Equal((uint)0x72, pattern.PrimaryVirtualKey);
        Assert.Equal(ModifierSide.Left, pattern.Ctrl.Side);
        Assert.Equal(ModifierSide.Right, pattern.Alt.Side);
    }

    [Fact]
    public void TryParse_RejectsWindowsModifierToken()
    {
        var parsed = ShortcutDefinitionParser.TryParse("#^A", out _, out var error);

        Assert.False(parsed);
        Assert.Contains("Windows key is implicit", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryParse_RejectsUnsupportedSyntax()
    {
        var parsed = ShortcutDefinitionParser.TryParse("*^A", out _, out var error);

        Assert.False(parsed);
        Assert.Contains("Unsupported AutoHotkey syntax", error, StringComparison.OrdinalIgnoreCase);
    }
}
