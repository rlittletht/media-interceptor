using System.Collections.Immutable;

namespace LocalMediaController.Core;

public static class ShortcutMappingValidator
{
    public static ShortcutValidationResult Validate(IEnumerable<ShortcutMappingDraft> drafts)
    {
        var mappings = new List<ShortcutMapping>();
        var errors = new List<ShortcutValidationError>();

        foreach (var draft in drafts)
        {
            var shortcutText = draft.ShortcutText?.Trim() ?? string.Empty;
            var commandText = draft.CommandText?.Trim() ?? string.Empty;

            if (shortcutText.Length == 0)
            {
                errors.Add(new ShortcutValidationError(draft.RowIndex, "Shortcut is required."));
                continue;
            }

            if (commandText.Length == 0)
            {
                errors.Add(new ShortcutValidationError(draft.RowIndex, "Command is required."));
                continue;
            }

            if (!ShortcutDefinitionParser.TryParse(shortcutText, out var pattern, out var parseError))
            {
                errors.Add(new ShortcutValidationError(draft.RowIndex, parseError));
                continue;
            }

            mappings.Add(new ShortcutMapping(draft.RowIndex, draft.ShortcutText, draft.CommandText, pattern));
        }

        for (var index = 0; index < mappings.Count; index++)
        {
            for (var compare = index + 1; compare < mappings.Count; compare++)
            {
                if (!Overlaps(mappings[index].Pattern, mappings[compare].Pattern))
                {
                    continue;
                }

                errors.Add(new ShortcutValidationError(
                    mappings[compare].RowIndex,
                    $"Conflicts with row {mappings[index].RowIndex + 1}: '{mappings[index].ShortcutText}'."));
            }
        }

        return new ShortcutValidationResult(mappings.ToImmutableArray(), errors.ToImmutableArray());
    }

    public static bool Overlaps(ShortcutPattern left, ShortcutPattern right)
    {
        if (left.PrimaryVirtualKey != right.PrimaryVirtualKey)
        {
            return false;
        }

        return FamilyOverlaps(left.Ctrl, right.Ctrl)
               && FamilyOverlaps(left.Alt, right.Alt)
               && FamilyOverlaps(left.Shift, right.Shift);
    }

    public static bool Matches(ShortcutPattern pattern, uint primaryVirtualKey, PhysicalModifierState modifiers)
    {
        if (pattern.PrimaryVirtualKey != primaryVirtualKey)
        {
            return false;
        }

        return FamilyMatches(pattern.Ctrl, modifiers.LeftCtrl, modifiers.RightCtrl)
               && FamilyMatches(pattern.Alt, modifiers.LeftAlt, modifiers.RightAlt)
               && FamilyMatches(pattern.Shift, modifiers.LeftShift, modifiers.RightShift);
    }

    private static bool FamilyOverlaps(ModifierRequirement left, ModifierRequirement right)
    {
        if (!left.Required && !right.Required)
        {
            return true;
        }

        if (!left.Required || !right.Required)
        {
            return false;
        }

        return left.Side switch
        {
            ModifierSide.Any => true,
            ModifierSide.Left => right.Side is ModifierSide.Any or ModifierSide.Left,
            ModifierSide.Right => right.Side is ModifierSide.Any or ModifierSide.Right,
            _ => false
        };
    }

    private static bool FamilyMatches(ModifierRequirement requirement, bool leftDown, bool rightDown)
    {
        if (!requirement.Required)
        {
            return !leftDown && !rightDown;
        }

        return requirement.Side switch
        {
            ModifierSide.Any => leftDown || rightDown,
            ModifierSide.Left => leftDown,
            ModifierSide.Right => rightDown,
            _ => false
        };
    }
}
