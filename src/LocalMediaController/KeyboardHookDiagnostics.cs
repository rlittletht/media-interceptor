using System.ComponentModel;
using System.Diagnostics;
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

    public SyntheticMediaEventHandlingMode SyntheticMediaEventHandlingMode { get; set; } = SyntheticMediaEventHandlingMode.ApplyNormalSuppressionPolicy;

    public int SyntheticMarkerProcessId { get; set; } = Environment.ProcessId;

    public void Enable()
    {
        if (IsEnabled)
        {
            return;
        }

        _callback = HookProc;
        var moduleHandle = RawInputInterop.GetModuleHandle(null);
        _hookHandle = RawInputInterop.SetWindowsHookEx(RawInputInterop.WH_KEYBOARD_LL, _callback, moduleHandle, 0);
        if (_hookHandle == IntPtr.Zero)
        {
            _callback = null;
            var error = Marshal.GetLastPInvokeError();
            _lifecycleLog($"{DateTimeOffset.Now:O} | KeyboardHookLifecycle | install failed | hmod=0x{moduleHandle.ToInt64():X} | hhook=0x0 | win32=0x{error:X8}");
            throw new Win32Exception(error, $"SetWindowsHookEx(WH_KEYBOARD_LL) failed with Win32 error {error}");
        }

        _lifecycleLog($"{DateTimeOffset.Now:O} | KeyboardHookLifecycle | installed | hmod=0x{moduleHandle.ToInt64():X} | hhook=0x{_hookHandle.ToInt64():X}");
        _status($"KeyboardHook enabled (WH_KEYBOARD_LL); hmod=0x{moduleHandle.ToInt64():X}; hhook=0x{_hookHandle.ToInt64():X}");
    }

    public void Disable()
    {
        if (_hookHandle == IntPtr.Zero)
        {
            _callback = null;
            return;
        }

        var handle = _hookHandle;
        _hookHandle = IntPtr.Zero;
        _callback = null;

        if (!RawInputInterop.UnhookWindowsHookEx(handle))
        {
            var error = Marshal.GetLastPInvokeError();
            _lifecycleLog($"{DateTimeOffset.Now:O} | KeyboardHookLifecycle | uninstall failed | hhook=0x{handle.ToInt64():X} | win32=0x{error:X8}");
            throw new Win32Exception(error, $"UnhookWindowsHookEx failed with Win32 error {error}");
        }

        _lifecycleLog($"{DateTimeOffset.Now:O} | KeyboardHookLifecycle | uninstalled | hhook=0x{handle.ToInt64():X}");
        _status("KeyboardHook disabled");
    }

    public void Reinstall()
    {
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
                var foregroundProcess = isTrackedMediaKey ? GetForegroundProcessName() : string.Empty;
                var decision = KeyboardHookSuppressionPolicy.Evaluate(
                    SuppressMediaKeys,
                    RdpForegroundOnly,
                    isTrackedMediaKey,
                    foregroundProcess);

                var extraInfo = unchecked((ulong)data.DwExtraInfo);
                var isApplicationGenerated = SyntheticMediaDiagnostics.IsApplicationGeneratedMarker(extraInfo, SyntheticMarkerProcessId);
                var syntheticDecision = SyntheticMediaDiagnostics.EvaluateSyntheticHookDecision(
                    SyntheticMediaEventHandlingMode,
                    isApplicationGenerated,
                    decision.Suppress,
                    decision.Reason);

                if (isTrackedMediaKey || CaptureAllKeys)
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
                        syntheticDecision.Suppress,
                        syntheticDecision.Reason,
                        foregroundProcess,
                        extraInfo,
                        syntheticDecision.IsApplicationGenerated));
                }

                if (isTrackedMediaKey && syntheticDecision.Suppress)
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
        bool IsApplicationGenerated);

    private static string GetForegroundProcessName()
    {
        try
        {
            var foreground = RawInputInterop.GetForegroundWindow();
            if (foreground == IntPtr.Zero)
            {
                return string.Empty;
            }

            RawInputInterop.GetWindowThreadProcessId(foreground, out var processId);
            if (processId == 0)
            {
                return string.Empty;
            }

            return Process.GetProcessById((int)processId).ProcessName;
        }
        catch
        {
            return string.Empty;
        }
    }
}
