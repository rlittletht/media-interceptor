namespace LocalMediaController.Core;

public static class ShortcutRecognizer
{
    public static bool TryCreatePhysicalState(string modifierStateText, out PhysicalModifierState state)
    {
        state = new PhysicalModifierState(false, false, false, false, false, false);
        if (string.IsNullOrWhiteSpace(modifierStateText) || modifierStateText == "(none)")
        {
            return true;
        }

        var leftCtrl = false;
        var rightCtrl = false;
        var leftAlt = false;
        var rightAlt = false;
        var leftShift = false;
        var rightShift = false;

        foreach (var token in modifierStateText.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (token)
            {
                case "LWin":
                case "RWin":
                    break;
                case "LCtrl":
                    leftCtrl = true;
                    break;
                case "RCtrl":
                    rightCtrl = true;
                    break;
                case "LAlt":
                    leftAlt = true;
                    break;
                case "RAlt":
                    rightAlt = true;
                    break;
                case "LShift":
                    leftShift = true;
                    break;
                case "RShift":
                    rightShift = true;
                    break;
                default:
                    return false;
            }
        }

        state = new PhysicalModifierState(leftCtrl, rightCtrl, leftAlt, rightAlt, leftShift, rightShift);
        return true;
    }

    public static bool TryGetPrimaryVirtualKey(string recognizedShortcut, out uint virtualKey)
    {
        virtualKey = 0;
        if (string.IsNullOrWhiteSpace(recognizedShortcut))
        {
            return false;
        }

        var token = recognizedShortcut.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        return ShortcutDefinitionParser.TryParse(token, out var pattern, out _) && (virtualKey = pattern.PrimaryVirtualKey) != 0;
    }
}
