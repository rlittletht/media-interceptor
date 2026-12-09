namespace LocalMediaController.Core;

public enum ShortcutCaptureState
{
    Idle,
    Capturing,
    Draining
}

public readonly record struct KeyboardShortcut(
    bool Windows,
    bool Ctrl,
    bool Alt,
    bool Shift,
    uint PrimaryVirtualKey,
    uint PrimaryScanCode,
    bool PrimaryExtended)
{
    public string DisplayName => KeyboardShortcutFormatter.Format(this);
}

public readonly record struct WindowsShortcutCaptureInput(
    uint VirtualKey,
    uint ScanCode,
    bool IsExtended,
    bool IsInjected,
    bool IsKeyDown,
    bool IsKeyUp,
    bool CaptureEnabled,
    bool IsEligible,
    bool IsMediaVirtualKey);

public readonly record struct WindowsShortcutCaptureResult(
    bool ShouldSuppress,
    string Reason,
    ShortcutCaptureState StateBefore,
    ShortcutCaptureState StateAfter,
    KeyboardShortcut? RecognizedShortcut,
    string? RecognizedShortcutName,
    string ModifierState,
    string SuppressedKeys,
    long RecognitionCount);

public readonly record struct WindowsShortcutCaptureSnapshot(
    ShortcutCaptureState State,
    string ModifierState,
    string SuppressedKeys,
    long RecognitionCount,
    string? LastRecognizedShortcut)
{
    public bool HasSuppressedKeys => !string.Equals(SuppressedKeys, "(none)", StringComparison.Ordinal);

    public bool IsCaptureActiveOrDraining => State is ShortcutCaptureState.Capturing or ShortcutCaptureState.Draining || HasSuppressedKeys;
}

public sealed class WindowsShortcutCaptureStateMachine
{
    private const uint VkLWin = 0x5B;
    private const uint VkRWin = 0x5C;
    private const uint VkLShift = 0xA0;
    private const uint VkRShift = 0xA1;
    private const uint VkLControl = 0xA2;
    private const uint VkRControl = 0xA3;
    private const uint VkLMenu = 0xA4;
    private const uint VkRMenu = 0xA5;

    private readonly HashSet<uint> _physicalDown = [];
    private readonly HashSet<uint> _suppressedDown = [];
    private readonly HashSet<uint> _recognizedPrimaryDown = [];
    private ShortcutCaptureState _state;
    private long _recognitionCount;
    private string? _lastRecognizedShortcut;

    public WindowsShortcutCaptureSnapshot Snapshot => new(
        _state,
        BuildModifierState(),
        BuildSuppressedState(),
        _recognitionCount,
        _lastRecognizedShortcut);

    public void Reset()
    {
        _physicalDown.Clear();
        _suppressedDown.Clear();
        _recognizedPrimaryDown.Clear();
        _state = ShortcutCaptureState.Idle;
        _recognitionCount = 0;
        _lastRecognizedShortcut = null;
    }

    public WindowsShortcutCaptureResult Process(WindowsShortcutCaptureInput input)
    {
        var stateBefore = _state;
        var reason = "PassThrough";
        var shouldSuppress = false;
        KeyboardShortcut? recognizedShortcut = null;
        string? recognizedShortcutName = null;

        var wasDown = _physicalDown.Contains(input.VirtualKey);
        var nonWindowsHeldBeforeWinDown = input.IsKeyDown && IsWindowsKey(input.VirtualKey) && HasNonWindowsKeysDown();

        if (input.IsKeyDown && !wasDown)
        {
            _physicalDown.Add(input.VirtualKey);
        }

        if (_state == ShortcutCaptureState.Capturing && (!input.CaptureEnabled || !input.IsEligible))
        {
            _state = ShortcutCaptureState.Draining;
            reason = input.CaptureEnabled ? "EligibilityLostDraining" : "CaptureDisabledDraining";
        }

        if (!input.IsMediaVirtualKey)
        {
            if (input.IsKeyDown)
            {
                if (_state == ShortcutCaptureState.Idle)
                {
                    if (IsWindowsKey(input.VirtualKey) && !wasDown)
                    {
                        if (input.IsInjected)
                        {
                            reason = "InjectedWinCannotStart";
                        }
                        else if (!input.CaptureEnabled)
                        {
                            reason = "CaptureDisabled";
                        }
                        else if (!input.IsEligible)
                        {
                            reason = "CaptureIneligible";
                        }
                        else if (nonWindowsHeldBeforeWinDown)
                        {
                            reason = "WindowsKeyNotFirst";
                        }
                        else
                        {
                            _state = ShortcutCaptureState.Capturing;
                            _suppressedDown.Add(input.VirtualKey);
                            shouldSuppress = true;
                            reason = "CaptureStartedWinDown";
                        }
                    }
                }
                else if (_state == ShortcutCaptureState.Capturing)
                {
                    if (_suppressedDown.Contains(input.VirtualKey) && wasDown)
                    {
                        shouldSuppress = true;
                        reason = "SuppressedRepeat";
                    }
                    else if (IsModifierKey(input.VirtualKey) || IsWindowsKey(input.VirtualKey))
                    {
                        if (!wasDown)
                        {
                            _suppressedDown.Add(input.VirtualKey);
                        }

                        shouldSuppress = true;
                        reason = IsWindowsKey(input.VirtualKey) ? "CaptureWindowsKeyDown" : "CaptureModifierDown";
                    }
                    else
                    {
                        if (!wasDown)
                        {
                            _suppressedDown.Add(input.VirtualKey);
                        }

                        shouldSuppress = true;
                        if (_recognizedPrimaryDown.Contains(input.VirtualKey) || wasDown)
                        {
                            reason = "PrimaryRepeatSuppressed";
                        }
                        else
                        {
                            var shortcut = BuildShortcut(input);
                            _recognizedPrimaryDown.Add(input.VirtualKey);
                            _recognitionCount++;
                            recognizedShortcut = shortcut;
                            recognizedShortcutName = shortcut.DisplayName;
                            _lastRecognizedShortcut = recognizedShortcutName;
                            reason = "ShortcutRecognized";
                        }
                    }
                }
                else if (_state == ShortcutCaptureState.Draining)
                {
                    if (_suppressedDown.Contains(input.VirtualKey))
                    {
                        shouldSuppress = true;
                        reason = "DrainingSuppressedRepeat";
                    }
                    else if (!string.Equals(reason, "EligibilityLostDraining", StringComparison.Ordinal) &&
                             !string.Equals(reason, "CaptureDisabledDraining", StringComparison.Ordinal))
                    {
                        reason = "DrainingPassThrough";
                    }
                }
            }
            else if (input.IsKeyUp)
            {
                _physicalDown.Remove(input.VirtualKey);
                _recognizedPrimaryDown.Remove(input.VirtualKey);

                if (_suppressedDown.Remove(input.VirtualKey))
                {
                    shouldSuppress = true;
                    reason = "SuppressedMatchedKeyUp";
                }

                if (_state == ShortcutCaptureState.Capturing && !AnyWindowsKeyDown())
                {
                    _state = _suppressedDown.Count == 0 ? ShortcutCaptureState.Idle : ShortcutCaptureState.Draining;
                    if (!shouldSuppress)
                    {
                        reason = "CaptureCompleted";
                    }
                }
                else if (_state == ShortcutCaptureState.Draining && _suppressedDown.Count == 0)
                {
                    _state = ShortcutCaptureState.Idle;
                    if (!shouldSuppress)
                    {
                        reason = "DrainingCompleted";
                    }
                }
            }
        }
        else if (input.IsKeyUp)
        {
            _physicalDown.Remove(input.VirtualKey);
            _recognizedPrimaryDown.Remove(input.VirtualKey);
        }

        return new WindowsShortcutCaptureResult(
            shouldSuppress,
            reason,
            stateBefore,
            _state,
            recognizedShortcut,
            recognizedShortcutName,
            BuildModifierState(),
            BuildSuppressedState(),
            _recognitionCount);
    }

    private KeyboardShortcut BuildShortcut(WindowsShortcutCaptureInput input)
    {
        return new KeyboardShortcut(
            Windows: true,
            Ctrl: IsAnyDown(VkLControl, VkRControl),
            Alt: IsAnyDown(VkLMenu, VkRMenu),
            Shift: IsAnyDown(VkLShift, VkRShift),
            PrimaryVirtualKey: input.VirtualKey,
            PrimaryScanCode: input.ScanCode,
            PrimaryExtended: input.IsExtended);
    }

    private bool IsAnyDown(uint left, uint right)
    {
        return _physicalDown.Contains(left) || _physicalDown.Contains(right);
    }

    private bool AnyWindowsKeyDown()
    {
        return IsAnyDown(VkLWin, VkRWin);
    }

    private bool HasNonWindowsKeysDown()
    {
        foreach (var key in _physicalDown)
        {
            if (!IsWindowsKey(key))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsWindowsKey(uint key)
    {
        return key is VkLWin or VkRWin;
    }

    private static bool IsModifierKey(uint key)
    {
        return key is VkLShift or VkRShift or VkLControl or VkRControl or VkLMenu or VkRMenu;
    }

    private string BuildModifierState()
    {
        var parts = new List<string>(4);
        if (_physicalDown.Contains(VkLWin)) parts.Add("LWin");
        if (_physicalDown.Contains(VkRWin)) parts.Add("RWin");
        if (_physicalDown.Contains(VkLControl)) parts.Add("LCtrl");
        if (_physicalDown.Contains(VkRControl)) parts.Add("RCtrl");
        if (_physicalDown.Contains(VkLMenu)) parts.Add("LAlt");
        if (_physicalDown.Contains(VkRMenu)) parts.Add("RAlt");
        if (_physicalDown.Contains(VkLShift)) parts.Add("LShift");
        if (_physicalDown.Contains(VkRShift)) parts.Add("RShift");
        return parts.Count == 0 ? "(none)" : string.Join('+', parts);
    }

    private string BuildSuppressedState()
    {
        if (_suppressedDown.Count == 0)
        {
            return "(none)";
        }

        return string.Join(",", _suppressedDown.OrderBy(value => value).Select(value => $"0x{value:X2}"));
    }
}

public static class KeyboardShortcutFormatter
{
    public static string Format(KeyboardShortcut shortcut)
    {
        var parts = new List<string>(5);
        if (shortcut.Windows)
        {
            parts.Add("Win");
        }

        if (shortcut.Ctrl)
        {
            parts.Add("Ctrl");
        }

        if (shortcut.Alt)
        {
            parts.Add("Alt");
        }

        if (shortcut.Shift)
        {
            parts.Add("Shift");
        }

        parts.Add(FormatPrimaryVirtualKey(shortcut.PrimaryVirtualKey));
        return string.Join('+', parts);
    }

    private static string FormatPrimaryVirtualKey(uint key)
    {
        if (key is >= 0x41 and <= 0x5A)
        {
            return ((char)key).ToString();
        }

        if (key is >= 0x30 and <= 0x39)
        {
            return ((char)key).ToString();
        }

        if (key is >= 0x60 and <= 0x69)
        {
            return $"NumPad{key - 0x60}";
        }

        if (key is >= 0x70 and <= 0x87)
        {
            return $"F{key - 0x6F}";
        }

        return key switch
        {
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x2E => "Delete",
            0x2D => "Insert",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x24 => "Home",
            0x23 => "End",
            0x09 => "Tab",
            0x20 => "Space",
            0x0D => "Enter",
            0x1B => "Esc",
            0x6A => "NumPad*",
            0x6B => "NumPad+",
            0x6D => "NumPad-",
            0x6E => "NumPad.",
            0x6F => "NumPad/",
            _ => $"VK(0x{key:X2})"
        };
    }
}
