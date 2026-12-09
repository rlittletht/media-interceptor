using System.Collections.Immutable;

namespace LocalMediaController.Core;

public enum ModifierSide
{
    Any,
    Left,
    Right
}

public readonly record struct ModifierRequirement(bool Required, ModifierSide Side)
{
    public static ModifierRequirement None => new(false, ModifierSide.Any);
    public static ModifierRequirement Any => new(true, ModifierSide.Any);
    public static ModifierRequirement Left => new(true, ModifierSide.Left);
    public static ModifierRequirement Right => new(true, ModifierSide.Right);
}

public readonly record struct ShortcutPattern(
    uint PrimaryVirtualKey,
    ModifierRequirement Ctrl,
    ModifierRequirement Alt,
    ModifierRequirement Shift)
{
    public string ToCanonicalString()
    {
        var parts = new List<string>(4);
        Append(parts, Ctrl, '^');
        Append(parts, Alt, '!');
        Append(parts, Shift, '+');
        parts.Add(KeyboardShortcutFormatter.Format(new KeyboardShortcut(true, Ctrl.Required, Alt.Required, Shift.Required, PrimaryVirtualKey, 0, false)).Split('+').Last());
        return string.Concat(parts);
    }

    private static void Append(List<string> parts, ModifierRequirement requirement, char symbol)
    {
        if (!requirement.Required)
        {
            return;
        }

        parts.Add(requirement.Side switch
        {
            ModifierSide.Left => $"<{symbol}",
            ModifierSide.Right => $">{symbol}",
            _ => symbol.ToString()
        });
    }
}

public readonly record struct ShortcutMappingDraft(int RowIndex, string ShortcutText, string CommandText);

public sealed record ShortcutMapping(int RowIndex, string ShortcutText, string CommandText, ShortcutPattern Pattern);

public sealed record ShortcutValidationError(int RowIndex, string Message);

public sealed record ShortcutValidationResult(
    ImmutableArray<ShortcutMapping> ValidMappings,
    ImmutableArray<ShortcutValidationError> Errors)
{
    public bool IsValid => Errors.IsDefaultOrEmpty;
}

public readonly record struct PhysicalModifierState(
    bool LeftCtrl,
    bool RightCtrl,
    bool LeftAlt,
    bool RightAlt,
    bool LeftShift,
    bool RightShift)
{
    public bool AnyCtrl => LeftCtrl || RightCtrl;
    public bool AnyAlt => LeftAlt || RightAlt;
    public bool AnyShift => LeftShift || RightShift;
}
