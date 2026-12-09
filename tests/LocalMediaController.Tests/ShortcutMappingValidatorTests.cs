using LocalMediaController.Core;

namespace LocalMediaController.Tests;

public sealed class ShortcutMappingValidatorTests
{
    [Fact]
    public void Validate_FindsOverlappingMappings()
    {
        var result = ShortcutMappingValidator.Validate(
        [
            new ShortcutMappingDraft(0, "^A", "notepad.exe"),
            new ShortcutMappingDraft(1, "<^A", "calc.exe")
        ]);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.RowIndex == 1 && error.Message.Contains("Conflicts with row 1", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_AllowsNonOverlappingSideSpecificMappings()
    {
        var result = ShortcutMappingValidator.Validate(
        [
            new ShortcutMappingDraft(0, "<^A", "notepad.exe"),
            new ShortcutMappingDraft(1, ">^A", "calc.exe")
        ]);

        Assert.True(result.IsValid);
        Assert.Equal(2, result.ValidMappings.Length);
    }

    [Fact]
    public void Matches_RequiresExactUnspecifiedModifierState()
    {
        var parsed = ShortcutDefinitionParser.TryParse("A", out var pattern, out _);
        Assert.True(parsed);

        var noModifiers = new PhysicalModifierState(false, false, false, false, false, false);
        var withCtrl = new PhysicalModifierState(true, false, false, false, false, false);

        Assert.True(ShortcutMappingValidator.Matches(pattern, 0x41, noModifiers));
        Assert.False(ShortcutMappingValidator.Matches(pattern, 0x41, withCtrl));
    }
}
