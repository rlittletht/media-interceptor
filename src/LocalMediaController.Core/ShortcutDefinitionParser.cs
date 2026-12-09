namespace LocalMediaController.Core;

public static class ShortcutDefinitionParser
{
    private static readonly Dictionary<string, uint> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = 0x20,
        ["Tab"] = 0x09,
        ["Enter"] = 0x0D,
        ["Esc"] = 0x1B,
        ["Escape"] = 0x1B,
        ["Backspace"] = 0x08,
        ["Left"] = 0x25,
        ["Up"] = 0x26,
        ["Right"] = 0x27,
        ["Down"] = 0x28,
        ["Insert"] = 0x2D,
        ["Ins"] = 0x2D,
        ["Delete"] = 0x2E,
        ["Del"] = 0x2E,
        ["Home"] = 0x24,
        ["End"] = 0x23,
        ["PageUp"] = 0x21,
        ["PgUp"] = 0x21,
        ["PageDown"] = 0x22,
        ["PgDn"] = 0x22,
        ["NumpadAdd"] = 0x6B,
        ["NumpadSub"] = 0x6D,
        ["NumpadDot"] = 0x6E,
        ["NumpadDecimal"] = 0x6E,
        ["NumpadDiv"] = 0x6F,
        ["NumpadMult"] = 0x6A
    };

    public static bool TryParse(string? text, out ShortcutPattern pattern, out string error)
    {
        pattern = default;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = "Shortcut cannot be empty.";
            return false;
        }

        var input = text.Trim();
        if (input.Contains('#'))
        {
            error = "Do not include #. The Windows key is implicit.";
            return false;
        }

        if (input.IndexOfAny(['*', '~', '$', '&']) >= 0 || input.Contains("::", StringComparison.Ordinal))
        {
            error = "Unsupported AutoHotkey syntax in shortcut definition.";
            return false;
        }

        var index = 0;
        var ctrl = ModifierRequirement.None;
        var alt = ModifierRequirement.None;
        var shift = ModifierRequirement.None;

        while (index < input.Length)
        {
            var side = ModifierSide.Any;
            if (input[index] is '<' or '>')
            {
                side = input[index] == '<' ? ModifierSide.Left : ModifierSide.Right;
                index++;
                if (index >= input.Length)
                {
                    error = "Side qualifier must be followed by ^, ! or +.";
                    return false;
                }
            }

            var symbol = input[index];
            if (symbol is not ('^' or '!' or '+'))
            {
                if (side != ModifierSide.Any)
                {
                    error = "Side qualifier must apply to ^, ! or +.";
                    return false;
                }

                break;
            }

            switch (symbol)
            {
                case '^':
                    if (ctrl.Required)
                    {
                        error = "Control modifier specified more than once.";
                        return false;
                    }

                    ctrl = side switch
                    {
                        ModifierSide.Left => ModifierRequirement.Left,
                        ModifierSide.Right => ModifierRequirement.Right,
                        _ => ModifierRequirement.Any
                    };
                    break;
                case '!':
                    if (alt.Required)
                    {
                        error = "Alt modifier specified more than once.";
                        return false;
                    }

                    alt = side switch
                    {
                        ModifierSide.Left => ModifierRequirement.Left,
                        ModifierSide.Right => ModifierRequirement.Right,
                        _ => ModifierRequirement.Any
                    };
                    break;
                case '+':
                    if (shift.Required)
                    {
                        error = "Shift modifier specified more than once.";
                        return false;
                    }

                    shift = side switch
                    {
                        ModifierSide.Left => ModifierRequirement.Left,
                        ModifierSide.Right => ModifierRequirement.Right,
                        _ => ModifierRequirement.Any
                    };
                    break;
            }

            index++;
        }

        var keyToken = input[index..].Trim();
        if (keyToken.Length == 0)
        {
            error = "Shortcut must include a primary key.";
            return false;
        }

        if (!TryParsePrimaryKey(keyToken, out var primaryVirtualKey))
        {
            error = $"Unsupported primary key '{keyToken}'.";
            return false;
        }

        pattern = new ShortcutPattern(primaryVirtualKey, ctrl, alt, shift);
        return true;
    }

    private static bool TryParsePrimaryKey(string token, out uint virtualKey)
    {
        virtualKey = 0;

        if (token.Length == 1)
        {
            var c = token[0];
            if (char.IsLetter(c))
            {
                virtualKey = (uint)char.ToUpperInvariant(c);
                return true;
            }

            if (char.IsDigit(c))
            {
                virtualKey = (uint)c;
                return true;
            }
        }

        if (token.StartsWith("Numpad", StringComparison.OrdinalIgnoreCase) && token.Length == 7 && char.IsDigit(token[^1]))
        {
            virtualKey = (uint)(0x60 + (token[^1] - '0'));
            return true;
        }

        if (token.StartsWith("F", StringComparison.OrdinalIgnoreCase) && int.TryParse(token[1..], out var functionIndex) && functionIndex is >= 1 and <= 24)
        {
            virtualKey = (uint)(0x6F + functionIndex);
            return true;
        }

        return NamedKeys.TryGetValue(token, out virtualKey);
    }
}
