using System.ComponentModel;
using System.Runtime.InteropServices;
using LocalMediaController.Core;

namespace LocalMediaController;

internal sealed class KeyboardHookDiagnostics : IDisposable
{
    private static readonly HashSet<uint> TrackedMediaVirtualKeys =
    [
        0xAD, // VK_VOLUME_MUTE
        0xAE, // VK_VOLUME_DOWN
        0xAF, // VK_VOLUME_UP
        0xB0, // VK_MEDIA_NEXT_TRACK
        0xB1, // VK_MEDIA_PREV_TRACK
        0xB2, // VK_MEDIA_STOP
        0xB3 // VK_MEDIA_PLAY_PAUSE
    ];

    private readonly Action<string> _status;
    private readonly Action<HookDiagnosticEvent> _diagnostic;
    private readonly Action<string> _lifecycleLog;
    private RawInputInterop.LowLevelKeyboardProc? _callback;
    private IntPtr _hookHandle;
    private long _callbackCount;
    private readonly Dictionary<uint, bool> _suppressedKeyDownState = new();
    private readonly object _shortcutGate = new();
    private readonly WindowsShortcutCaptureStateMachine _shortcutCapture = new();

    public KeyboardHookDiagnostics(Action<string> status, Action<HookDiagnosticEvent> diagnostic, Action<string> lifecycleLog)
    {
        _status = status;
        _diagnostic = diagnostic;
        _lifecycleLog = lifecycleLog;
    }

    public bool IsEnabled => _hookHandle != IntPtr.Zero;

    public long CallbackInvocationCount => Interlocked.Read(ref _callbackCount);

    public bool CaptureAllKeys { get; set; }

    public bool SuppressMediaKeys { get; set; }

    public bool RdpForegroundOnly { get; set; } = true;

    public bool RequireFullScreenRdpWindow { get; set; } = true;

    public bool CaptureWindowsKeyShortcuts { get; set; }

    public SyntheticMediaEventHandlingMode SyntheticMediaEventHandlingMode { get; set; } = SyntheticMediaEventHandlingMode.ApplyNormalSuppressionPolicy;

    public int SyntheticMarkerProcessId { get; set; } = Environment.ProcessId;

    public Func<RdpInterceptionSnapshot>? InterceptionSnapshotProvider { get; set; }

    public Func<bool>? ShortcutEligibilityProvider { get; set; }

    public event Action<WindowsShortcutCaptureSnapshot>? ShortcutCaptureSnapshotChanged;

    public WindowsShortcutCaptureSnapshot CurrentShortcutCaptureSnapshot
    {
        get
        {
            lock (_shortcutGate)
            {
                return _shortcutCapture.Snapshot;
            }
        }
    }

    public void Enable()
    {
        if (IsEnabled)
        {
            _lifecycleLog($"{DateTimeOffset.Now:O} | KeyboardHookLifecycle | stage=InstallSkipped | reason=AlreadyEnabled");
            return;
        }

        lock (_shortcutGate)
        {
            _shortcutCapture.Reset();
        }

        _lifecycleLog($"{DateTimeOffset.Now:O} | KeyboardHookLifecycle | stage=InstallRequested | mode=DirectEnable");
        _callback = HookProc;
        var moduleHandle = RawInputInterop.GetModuleHandle(null);
        _lifecycleLog($"{DateTimeOffset.Now:O} | KeyboardHookLifecycle | stage=SetWindowsHookExCalled | hmod=0x{moduleHandle.ToInt64():X} | thread=0");
        _hookHandle = RawInputInterop.SetWindowsHookEx(RawInputInterop.WH_KEYBOARD_LL, _callback, moduleHandle, 0);
        if (_hookHandle == IntPtr.Zero)
        {
            _callback = null;
            var error = Marshal.GetLastPInvokeError();
            _lifecycleLog($"{DateTimeOffset.Now:O} | KeyboardHookLifecycle | stage=InstallFailed | hmod=0x{moduleHandle.ToInt64():X} | hhook=0x0 | win32=0x{error:X8}");
            throw new Win32Exception(error, $"SetWindowsHookEx(WH_KEYBOARD_LL) failed with Win32 error {error}");
        }

        _lifecycleLog($"{DateTimeOffset.Now:O} | KeyboardHookLifecycle | stage=InstallSucceeded | hmod=0x{moduleHandle.ToInt64():X} | hhook=0x{_hookHandle.ToInt64():X}");
        _status($"KeyboardHook enabled (WH_KEYBOARD_LL); hmod=0x{moduleHandle.ToInt64():X}; hhook=0x{_hookHandle.ToInt64():X}");
    }

    public void Disable()
    {
        if (_hookHandle == IntPtr.Zero)
        {
            lock (_shortcutGate)
            {
                _shortcutCapture.Reset();
            }

            _callback = null;
            _lifecycleLog($"{DateTimeOffset.Now:O} | KeyboardHookLifecycle | stage=UninstallSkipped | reason=AlreadyDisabled");
            return;
        }

        var handle = _hookHandle;
        _lifecycleLog($"{DateTimeOffset.Now:O} | KeyboardHookLifecycle | stage=UninstallRequested | hhook=0x{handle.ToInt64():X}");
        _hookHandle = IntPtr.Zero;
        _callback = null;

        _lifecycleLog($"{DateTimeOffset.Now:O} | KeyboardHookLifecycle | stage=UnhookWindowsHookExCalled | hhook=0x{handle.ToInt64():X}");
        if (!RawInputInterop.UnhookWindowsHookEx(handle))
        {
            var error = Marshal.GetLastPInvokeError();
            _lifecycleLog($"{DateTimeOffset.Now:O} | KeyboardHookLifecycle | stage=UninstallFailed | hhook=0x{handle.ToInt64():X} | win32=0x{error:X8}");
            throw new Win32Exception(error, $"UnhookWindowsHookEx failed with Win32 error {error}");
        }

        lock (_shortcutGate)
        {
            _shortcutCapture.Reset();
        }

        lock (_suppressedKeyDownState)
        {
            _suppressedKeyDownState.Clear();
        }

        ShortcutCaptureSnapshotChanged?.Invoke(_shortcutCapture.Snapshot);

        _lifecycleLog($"{DateTimeOffset.Now:O} | KeyboardHookLifecycle | stage=UninstallSucceeded | hhook=0x{handle.ToInt64():X}");
        _status("KeyboardHook disabled");
    }

    public void Reinstall()
    {
        _lifecycleLog($"{DateTimeOffset.Now:O} | KeyboardHookLifecycle | stage=ReinstallRequested");
        Disable();
        Enable();
    }

    private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            Interlocked.Increment(ref _callbackCount);
        }

        if (nCode >= 0)
        {
            var message = wParam.ToInt32();
            if (message is RawInputInterop.WM_KEYDOWN or RawInputInterop.WM_KEYUP or RawInputInterop.WM_SYSKEYDOWN or RawInputInterop.WM_SYSKEYUP)
            {
                var data = Marshal.PtrToStructure<RawInputInterop.KbdLlHookStruct>(lParam);
                var isTrackedMediaKey = TrackedMediaVirtualKeys.Contains(data.VkCode);
                var isKeyDown = message is RawInputInterop.WM_KEYDOWN or RawInputInterop.WM_SYSKEYDOWN;
                var isKeyUp = message is RawInputInterop.WM_KEYUP or RawInputInterop.WM_SYSKEYUP;
                var isInjectedFlag = (data.Flags & RawInputInterop.LLKHF_INJECTED) != 0;
                var isExtended = (data.Flags & RawInputInterop.LLKHF_EXTENDED) != 0;
                var snapshot = InterceptionSnapshotProvider?.Invoke() ?? RdpInterceptionSnapshot.Empty;
                var foregroundProcess = isTrackedMediaKey ? snapshot.ForegroundProcessName : string.Empty;
                var decision = RdpInterceptionPolicy.Evaluate(
                    new RdpInterceptionPolicyInput(
                        SuppressMediaKeys,
                        RdpForegroundOnly,
                        RequireFullScreenRdpWindow,
                        isTrackedMediaKey,
                        snapshot));

                if (isTrackedMediaKey)
                {
                    lock (_suppressedKeyDownState)
                    {
                        if (isKeyDown)
                        {
                            _suppressedKeyDownState[data.VkCode] = decision.ShouldSuppress;
                        }
                        else if (isKeyUp && _suppressedKeyDownState.TryGetValue(data.VkCode, out var suppressedOnDown))
                        {
                            if (suppressedOnDown)
                            {
                                decision = decision with
                                {
                                    ShouldSuppress = true,
                                    SuppressionReason = "SuppressedMatchedKeyUp"
                                };
                            }

                            _suppressedKeyDownState.Remove(data.VkCode);
                        }
                    }
                }

                WindowsShortcutCaptureResult shortcutResult;
                lock (_shortcutGate)
                {
                    shortcutResult = _shortcutCapture.Process(new WindowsShortcutCaptureInput(
                        data.VkCode,
                        data.ScanCode,
                        isExtended,
                        isInjectedFlag,
                        isKeyDown,
                        isKeyUp,
                        CaptureWindowsKeyShortcuts,
                        ShortcutEligibilityProvider?.Invoke() ?? false,
                        isTrackedMediaKey));
                }

                if (shortcutResult.StateBefore != shortcutResult.StateAfter || shortcutResult.RecognizedShortcutName is not null)
                {
                    ShortcutCaptureSnapshotChanged?.Invoke(_shortcutCapture.Snapshot);
                }

                var shortcutSuppressed = shortcutResult.ShouldSuppress;
                var shortcutReason = shortcutResult.Reason;
                var recognizedShortcut = shortcutResult.RecognizedShortcutName;

                var extraInfo = unchecked((ulong)data.DwExtraInfo);
                var isApplicationGenerated = SyntheticMediaDiagnostics.IsApplicationGeneratedMarker(extraInfo, SyntheticMarkerProcessId);
                var syntheticDecision = SyntheticMediaDiagnostics.EvaluateSyntheticHookDecision(
                    SyntheticMediaEventHandlingMode,
                    isApplicationGenerated,
                    decision.ShouldSuppress,
                    decision.SuppressionReason);

                if (isTrackedMediaKey || CaptureAllKeys || recognizedShortcut is not null)
                {
                    var state = message is RawInputInterop.WM_KEYDOWN or RawInputInterop.WM_SYSKEYDOWN
                        ? "Down"
                        : "Up";
                    _diagnostic(new HookDiagnosticEvent(
                        DateTimeOffset.Now,
                        data.VkCode,
                        data.ScanCode,
                        data.Flags,
                        data.Time,
                        state,
                        isTrackedMediaKey,
                        syntheticDecision.Suppress || shortcutSuppressed,
                        $"{syntheticDecision.Reason}; Shortcut={shortcutReason}; Capture={shortcutResult.StateBefore}->{shortcutResult.StateAfter}; Modifiers={shortcutResult.ModifierState}; SuppressedKeys={shortcutResult.SuppressedKeys}; Recognized={recognizedShortcut ?? "(none)"}; Eligibility={snapshot.EligibilityReason}; FullScreen={snapshot.IsFullScreen}; FullScreenReason={snapshot.FullScreenReason}",
                        foregroundProcess,
                        extraInfo,
                        syntheticDecision.IsApplicationGenerated,
                        shortcutResult.StateBefore.ToString(),
                        shortcutResult.StateAfter.ToString(),
                        shortcutResult.ModifierState,
                        shortcutResult.SuppressedKeys,
                        recognizedShortcut,
                        shortcutResult.RecognitionCount,
                        isExtended,
                        isInjectedFlag));
                }

                if (isTrackedMediaKey && syntheticDecision.Suppress)
                {
                    return new IntPtr(1);
                }

                if (!isTrackedMediaKey && shortcutSuppressed)
                {
                    return new IntPtr(1);
                }
            }
        }

        return RawInputInterop.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hookHandle != IntPtr.Zero)
        {
            Disable();
        }
    }

    internal sealed record HookDiagnosticEvent(
        DateTimeOffset Timestamp,
        uint VirtualKey,
        uint ScanCode,
        uint Flags,
        uint TickTimestamp,
        string State,
        bool IsTrackedMediaKey,
        bool Suppressed,
        string SuppressionReason,
        string ForegroundProcessName,
        ulong ExtraInfo,
        bool IsApplicationGenerated,
        string CaptureStateBefore,
        string CaptureStateAfter,
        string ModifierState,
        string SuppressedKeys,
        string? RecognizedShortcut,
        long ShortcutRecognitionCount,
        bool IsExtended,
        bool IsInjectedFlag);

}
