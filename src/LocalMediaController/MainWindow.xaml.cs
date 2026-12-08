using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using LocalMediaController.Core;

namespace LocalMediaController;

public partial class MainWindow : Window
{
    private readonly BoundedLog _boundedLog = new(500);
    private readonly Queue<string> _pendingEntries = new();
    private readonly DispatcherTimer _batchTimer;
    private RawInputManager? _rawInputManager;
    private readonly KeyboardHookDiagnostics _keyboardHookDiagnostics;
    private readonly DirectHidDiagnostics _directHidDiagnostics;
    private readonly ILocalVolumeService _volumeService;
    private readonly ILocalMediaPlaybackService _mediaPlaybackService;
    private readonly ILocalMediaSessionDiagnostics _localMediaSessionDiagnostics;
    private readonly ILocalMediaActionDispatcher _localActionDispatcher;
    private readonly MediaActionDispatchWorker _dispatchWorker;
    private readonly LocalMediaOverlayPresenter _overlayPresenter;
    private readonly HookLifecyclePolicyState _hookLifecyclePolicyState = new();
    private DispatcherTimer? _keyboardHookReinstallTimer;
    private DispatcherTimer? _automaticHookReinstallTimer;
    private RawInputInterop.WinEventProc? _foregroundEventCallback;
    private IntPtr _foregroundEventHook;
    private ForegroundSnapshot? _pendingAutomaticReinstallTarget;
    private bool _initializingUi;
    private volatile bool _localActionsEnabledSnapshot;
    private volatile bool _suppressionEnabledSnapshot;

    public MainWindow()
    {
        _initializingUi = true;
        InitializeComponent();
        _keyboardHookDiagnostics = new KeyboardHookDiagnostics(SetStatus, AddKeyboardHookDiagnostic, AddKeyboardHookLifecycleLog);
        _directHidDiagnostics = new DirectHidDiagnostics(SetStatus, AddDirectHidDiagnostic);
        _volumeService = new NAudioVolumeService();
        _mediaPlaybackService = new GsmtcMediaPlaybackService(QueueDispatchDiagnostic);
        _localMediaSessionDiagnostics = (ILocalMediaSessionDiagnostics)_mediaPlaybackService;
        _localActionDispatcher = new LocalMediaActionDispatcher(
            _volumeService,
            _mediaPlaybackService,
            new MediaActionDeduplicator(TimeSpan.FromMilliseconds(250)),
            ParseVolumeStepScalar());
        _overlayPresenter = new LocalMediaOverlayPresenter(Dispatcher, QueueDispatchDiagnostic);
        _overlayPresenter.SetOverlayAnimationsEnabled(EnableOverlayAnimationsCheckBox.IsChecked != false);
        _dispatchWorker = new MediaActionDispatchWorker(
            _localActionDispatcher,
            BuildDispatchContext,
            SetStatus,
            QueueDispatchDiagnostic,
            HandleDispatchExecutionCompleted);
        ApplyKeyboardHookOptions();
        UpdateDispatchConfigurationSnapshot();
        _batchTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _batchTimer.Tick += BatchTimer_Tick;
        _batchTimer.Start();
        RefreshDirectHidDevices();
        _ = RefreshVolumeStateAsync();
        _localMediaSessionDiagnostics.SessionsChanged += LocalMediaSessionDiagnostics_SessionsChanged;
        _ = RefreshLocalMediaSessionsAsync("Startup");
        _initializingUi = false;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        try
        {
            var source = PresentationSource.FromVisual(this) as HwndSource;
            if (source is null)
            {
                throw new InvalidOperationException("Unable to resolve HwndSource from visual during SourceInitialized.");
            }

            if (source.Handle == IntPtr.Zero)
            {
                throw new InvalidOperationException("Window handle is not available during SourceInitialized.");
            }

            var manager = new RawInputManager(SetStatus, AddRawInputDiagnostic, HandleRawInputMediaActionRequest);
            manager.Attach(source);
            manager.Register(source.Handle);
            _rawInputManager = manager;
            RefreshDeviceList();
        }
        catch (Exception exception)
        {
            SetStatus($"Registration or initialization error: {exception.Message}");
        }
    }

    private void HandleDispatchExecutionCompleted(MediaActionRequest request, DispatchContext context, DispatchExecutionResult execution)
    {
        if (request.Source != MediaCommandSource.RawInput)
        {
            return;
        }

        if (!execution.Attempted || !execution.Executed)
        {
            return;
        }

        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(() => HandleDispatchExecutionCompleted(request, context, execution));
            return;
        }

        _ = ShowLocalOverlayForExecutedActionAsync(request, execution);
    }

    private async Task ShowLocalOverlayForExecutedActionAsync(MediaActionRequest request, DispatchExecutionResult execution)
    {
        try
        {
            if (request.Action is MediaAction.VolumeUp or MediaAction.VolumeDown or MediaAction.Mute)
            {
                var state = await _volumeService.GetStateAsync(CancellationToken.None);
                if (!state.Available)
                {
                    QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | LocalOverlay | stage=Skipped | reason=VolumeStateUnavailable | message={state.Message}");
                    return;
                }

                var percent = Math.Clamp(state.Scalar * 100f, 0f, 100f);
                var muteText = state.IsMuted ? "Muted" : "Unmuted";
                var icon = state.IsMuted
                    ? OverlayIconKind.VolumeMuted
                    : percent < 34f
                        ? OverlayIconKind.VolumeLow
                        : percent < 67f
                            ? OverlayIconKind.VolumeMedium
                            : OverlayIconKind.VolumeHigh;

                _overlayPresenter.Show(
                    new LocalMediaOverlayDisplay(
                        "Local volume",
                        $"{Math.Round(percent)}%",
                        muteText,
                        icon,
                        true,
                        percent),
                    request.ForegroundWindowHandle);

                QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | LocalOverlay | stage=Shown | action={request.Action} | targetHwnd=0x{request.ForegroundWindowHandle:X} | volume={Math.Round(percent)} | muted={state.IsMuted}");
                return;
            }

            var (primary, secondary, actionIcon) = request.Action switch
            {
                MediaAction.Next => ("Next track", execution.Result.Message, OverlayIconKind.Next),
                MediaAction.Previous => ("Previous track", execution.Result.Message, OverlayIconKind.Previous),
                MediaAction.PlayPause => BuildPlayPauseOverlay(execution.Result.Message),
                MediaAction.Stop => ("Stop", execution.Result.Message, OverlayIconKind.Stop),
                _ => (request.Action.ToString(), execution.Result.Message, OverlayIconKind.Play)
            };

            _overlayPresenter.Show(
                new LocalMediaOverlayDisplay(
                    "Local media",
                    primary,
                    secondary,
                    actionIcon,
                    false,
                    0d),
                request.ForegroundWindowHandle);

            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | LocalOverlay | stage=Shown | action={request.Action} | targetHwnd=0x{request.ForegroundWindowHandle:X}");
        }
        catch (Exception exception)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | LocalOverlay | stage=Error | action={request.Action} | message={exception.Message}");
        }
    }

    private static (string Primary, string Secondary, OverlayIconKind Icon) BuildPlayPauseOverlay(string message)
    {
        if (message.Contains("Paused", StringComparison.OrdinalIgnoreCase))
        {
            return ("Paused", message, OverlayIconKind.Pause);
        }

        if (message.Contains("Playing", StringComparison.OrdinalIgnoreCase))
        {
            return ("Playing", message, OverlayIconKind.Play);
        }

        return ("Play/Pause", message, OverlayIconKind.Play);
    }

    private void SetStatus(string status)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => SetStatus(status));
            return;
        }

        StatusText.Text = status;
    }

    private void AddRawInputDiagnostic(RawInputManager.RawInputDiagnostic diagnostic)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => AddRawInputDiagnostic(diagnostic));
            return;
        }

        if (RawInputEnabledCheckBox.IsChecked != true)
        {
            return;
        }

        var isMediaCandidate =
            diagnostic.Details.Contains("Candidate=", StringComparison.Ordinal) ||
            diagnostic.Kind is "Consumer/HID";
        var ordinaryKeyboard =
            diagnostic.Kind == "Keyboard" &&
            !diagnostic.Details.Contains("Candidate=", StringComparison.Ordinal);

        if (MediaOnlyCheckBox.IsChecked == true)
        {
            if (!isMediaCandidate)
            {
                return;
            }
        }
        else if (ordinaryKeyboard && KeyboardCheckBox.IsChecked != true)
        {
            return;
        }

        var filter = FilterTextBox.Text.Trim();
        var identity = $"{diagnostic.Device.DeviceHandle}; {diagnostic.Device.Type}; {diagnostic.Device.Path}";
        if (!string.IsNullOrWhiteSpace(filter) &&
            !identity.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
            !diagnostic.Kind.Contains(filter, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var foreground = GetForegroundWindowSummary();

        var line =
            $"{diagnostic.Timestamp:O} | RawInput | Foreground={foreground} | {diagnostic.Delivery} | {diagnostic.Device.Type} " +
            $"HDevice=0x{diagnostic.Device.DeviceHandle.ToInt64():X} | {diagnostic.Device.VendorId} {diagnostic.Device.ProductId} " +
            $"| {diagnostic.Kind} | {diagnostic.State} | {diagnostic.Details} | HEX={diagnostic.ReportHex}";
        QueueDiagnostic(line);
    }

    private void HandleRawInputMediaActionRequest(MediaActionRequest request)
    {
        QueueDispatchDiagnostic(
            $"{DateTimeOffset.Now:O} | LocalActionDispatch | stage=CandidateMapped | action={request.Action} | release={request.IsRelease} | source={request.Source} | signature={request.Signature}");

        if (!_dispatchWorker.TryEnqueue(request))
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | LocalActionDispatch | stage=QueueRejected | action={request.Action} | reason=WriterRejected");
            SetStatus($"Failed to queue local action request {request.Action}");
        }
        else
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | LocalActionDispatch | stage=QueueAccepted | action={request.Action} | release={request.IsRelease}");
        }
    }

    private DispatchContext BuildDispatchContext()
    {
        var foregroundProcess = GetForegroundProcessName();
        var localEnabled = Volatile.Read(ref _localActionsEnabledSnapshot);
        var suppressionEnabled = Volatile.Read(ref _suppressionEnabledSnapshot);
        var isRdp = KeyboardHookSuppressionPolicy.IsRdpForegroundProcess(foregroundProcess);

        QueueDispatchDiagnostic(
            $"{DateTimeOffset.Now:O} | LocalActionDispatch | stage=PolicyInputs | localEnabled={localEnabled} | suppressionEnabled={suppressionEnabled} | foregroundProcess={foregroundProcess} | isRdp={isRdp}");

        return new DispatchContext(
            localEnabled,
            suppressionEnabled,
            isRdp);
    }

    private float ParseVolumeStepScalar()
    {
        if (!float.TryParse(VolumeStepPercentTextBox.Text.Trim(), out var percent))
        {
            return 0.02f;
        }

        return VolumeMath.ClampStep(percent / 100f);
    }

    private void UpdateDispatchConfigurationSnapshot()
    {
        Volatile.Write(ref _localActionsEnabledSnapshot, EnableLocalMediaActionsCheckBox.IsChecked == true);
        Volatile.Write(ref _suppressionEnabledSnapshot, SuppressMediaKeysCheckBox.IsChecked == true);
    }

    private void ApplyKeyboardHookOptions()
    {
        _keyboardHookDiagnostics.CaptureAllKeys = KeyboardHookAllKeysCheckBox.IsChecked == true;
        _keyboardHookDiagnostics.SuppressMediaKeys = SuppressMediaKeysCheckBox.IsChecked == true;
        _keyboardHookDiagnostics.RdpForegroundOnly = RdpForegroundOnlyCheckBox.IsChecked != false;
    }

    private void ReinstallKeyboardHook_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(KeyboardHookReinstallDelaySecondsTextBox.Text.Trim(), out var delaySeconds) || delaySeconds < 0)
        {
            SetStatus("KeyboardHook reinstall delay must be a non-negative integer number of seconds");
            return;
        }

        if (KeyboardHookEnabledCheckBox.IsChecked != true)
        {
            SetStatus("Enable KeyboardHook before scheduling reinstall");
            return;
        }

        _keyboardHookReinstallTimer?.Stop();
        _keyboardHookReinstallTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(delaySeconds)
        };
        _keyboardHookReinstallTimer.Tick += KeyboardHookReinstallTimer_Tick;
        _keyboardHookReinstallTimer.Start();

        var foreground = GetForegroundWindowSummary();
        QueueDiagnostic($"{DateTimeOffset.Now:O} | KeyboardHookLifecycle | reinstall scheduled | delay={delaySeconds}s | foreground={foreground}");
        SetStatus($"KeyboardHook reinstall scheduled in {delaySeconds} second(s)");
    }

    private void KeyboardHookReinstallTimer_Tick(object? sender, EventArgs e)
    {
        if (_keyboardHookReinstallTimer is null)
        {
            return;
        }

        _keyboardHookReinstallTimer.Stop();
        _keyboardHookReinstallTimer.Tick -= KeyboardHookReinstallTimer_Tick;
        _keyboardHookReinstallTimer = null;

        var foreground = GetForegroundWindowSummary();
        QueueDiagnostic($"{DateTimeOffset.Now:O} | KeyboardHookLifecycle | reinstall starting | foreground={foreground}");

        try
        {
            _keyboardHookDiagnostics.Reinstall();
            SetStatus("KeyboardHook reinstalled");
        }
        catch (Exception exception)
        {
            QueueDiagnostic($"{DateTimeOffset.Now:O} | KeyboardHookLifecycle | reinstall failed | error={exception.Message}");
            SetStatus($"KeyboardHook reinstall failed: {exception.Message}");
        }
    }

    private void AddKeyboardHookDiagnostic(KeyboardHookDiagnostics.HookDiagnosticEvent diagnostic)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => AddKeyboardHookDiagnostic(diagnostic));
            return;
        }

        if (KeyboardHookEnabledCheckBox.IsChecked != true)
        {
            return;
        }

        var classification = diagnostic.IsTrackedMediaKey ? "TrackedMediaVk" : "NonMediaVk";
        var suppression = diagnostic.Suppressed ? "Suppressed" : "Passed";
        var reason = string.IsNullOrWhiteSpace(diagnostic.SuppressionReason)
            ? "Unspecified"
            : diagnostic.SuppressionReason;
        var decision = diagnostic.IsTrackedMediaKey
            ? $"Decision={suppression}; Reason={reason}; HookForeground={diagnostic.ForegroundProcessName ?? "(unknown)"}"
            : "Decision=Passed; Reason=NotMediaVirtualKey";
        var foreground = GetForegroundWindowSummary();
        var line =
            $"{diagnostic.Timestamp:O} | KeyboardHook | Foreground={foreground} | VK=0x{diagnostic.VirtualKey:X2} " +
            $"| Scan=0x{diagnostic.ScanCode:X2} | Flags=0x{diagnostic.Flags:X8} | Tick={diagnostic.TickTimestamp} | {classification} | {decision} | {diagnostic.State}";
        QueueDiagnostic(line);
    }

    private void AddDirectHidDiagnostic(DirectHidDiagnostics.DirectHidDiagnosticEvent diagnostic)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => AddDirectHidDiagnostic(diagnostic));
            return;
        }

        if (DirectHidEnabledCheckBox.IsChecked != true)
        {
            return;
        }

        var foreground = GetForegroundWindowSummary();
        var usageText = diagnostic.Usages.Count == 0
            ? "DecodedUsage=unavailable"
            : string.Join(", ", diagnostic.Usages.Select(usage => $"0x{usage.UsagePage:X4}/0x{usage.Usage:X4}={usage.LogicalValue}"));

        var line =
            $"{diagnostic.Timestamp:O} | DirectHid | Foreground={foreground} | VID=0x{diagnostic.Device.VendorId:X4} PID=0x{diagnostic.Device.ProductId:X4} " +
            $"| {diagnostic.Device.DisplayName} | {usageText} | HEX={Convert.ToHexString(diagnostic.Report)}";
        QueueDiagnostic(line);
    }

    private void AddKeyboardHookLifecycleLog(string line)
    {
        QueueDiagnostic(line);
    }

    private void BatchTimer_Tick(object? sender, EventArgs e)
    {
        KeyboardHookCallbackCountText.Text = $"Hook callbacks={_keyboardHookDiagnostics.CallbackInvocationCount}";

        var count = Math.Min(_pendingEntries.Count, 100);
        for (var index = 0; index < count && _pendingEntries.TryDequeue(out var entry); index++)
        {
            DiagnosticList.Items.Insert(0, entry);
        }

        while (DiagnosticList.Items.Count > 500)
        {
            DiagnosticList.Items.RemoveAt(DiagnosticList.Items.Count - 1);
        }
    }

    private void DirectHidRefresh_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            RefreshDirectHidDevices();
        }
        catch (Exception exception)
        {
            SetStatus($"DirectHid refresh failed: {exception.Message}");
        }
    }

    private void DirectHidOpen_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (DirectHidDeviceComboBox.SelectedValue is not string devicePath || string.IsNullOrWhiteSpace(devicePath))
            {
                SetStatus("Select a DirectHid device before opening");
                return;
            }

            _directHidDiagnostics.StartReading(devicePath);
            DirectHidEnabledCheckBox.IsChecked = true;
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 5)
        {
            DirectHidEnabledCheckBox.IsChecked = false;
            SetStatus($"DirectHid access denied: {exception.Message}");
        }
        catch (Exception exception)
        {
            DirectHidEnabledCheckBox.IsChecked = false;
            SetStatus($"DirectHid open failed: {exception.Message}");
        }
    }

    private void DirectHidClose_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _directHidDiagnostics.StopReading();
            DirectHidEnabledCheckBox.IsChecked = false;
        }
        catch (Exception exception)
        {
            SetStatus($"DirectHid close failed: {exception.Message}");
        }
    }

    private void RawInputEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_initializingUi)
        {
            return;
        }

        SetStatus(RawInputEnabledCheckBox.IsChecked == true ? "RawInput diagnostics enabled" : "RawInput diagnostics disabled");
    }

    private void KeyboardHookEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_initializingUi)
        {
            return;
        }

        try
        {
            ApplyKeyboardHookOptions();
            if (KeyboardHookEnabledCheckBox.IsChecked == true)
            {
                _keyboardHookDiagnostics.Enable();
            }
            else
            {
                _keyboardHookDiagnostics.Disable();
            }
        }
        catch (Exception exception)
        {
            KeyboardHookEnabledCheckBox.IsChecked = false;
            SetStatus($"KeyboardHook error: {exception.Message}");
        }
    }

    private void KeyboardHookAllKeysChanged(object sender, RoutedEventArgs e)
    {
        if (_initializingUi)
        {
            return;
        }

        ApplyKeyboardHookOptions();
        SetStatus(_keyboardHookDiagnostics.CaptureAllKeys
            ? "KeyboardHook capture-all mode enabled for diagnostics"
            : "KeyboardHook capture-all mode disabled (media VK only)");
    }

    private void SuppressionOptionsChanged(object sender, RoutedEventArgs e)
    {
        if (_initializingUi)
        {
            return;
        }

        ApplyKeyboardHookOptions();
        UpdateDispatchConfigurationSnapshot();
        SetStatus(
            $"KeyboardHook suppression {(SuppressMediaKeysCheckBox.IsChecked == true ? "enabled" : "disabled")}; " +
            $"RDP foreground only {(RdpForegroundOnlyCheckBox.IsChecked == true ? "enabled" : "disabled")}");
    }

    private void EnableLocalMediaActionsChanged(object sender, RoutedEventArgs e)
    {
        if (_initializingUi)
        {
            return;
        }

        UpdateDispatchConfigurationSnapshot();
        SetStatus(EnableLocalMediaActionsCheckBox.IsChecked == true
            ? "Local media actions enabled"
            : "Local media actions disabled");
    }

    private void OverlayAnimationsChanged(object sender, RoutedEventArgs e)
    {
        if (_initializingUi)
        {
            return;
        }

        var enabled = EnableOverlayAnimationsCheckBox.IsChecked != false;
        _overlayPresenter.SetOverlayAnimationsEnabled(enabled);
        SetStatus(enabled ? "Overlay animations enabled" : "Overlay animations disabled");
    }

    private void AutomaticHookManagementChanged(object sender, RoutedEventArgs e)
    {
        if (_initializingUi)
        {
            return;
        }

        if (EnableAutomaticHookManagementCheckBox.IsChecked == true)
        {
            StartAutomaticHookManagement();
        }
        else
        {
            StopAutomaticHookManagement("AutomaticManagementDisabledByUser");
        }
    }

    private void StartAutomaticHookManagement()
    {
        if (_foregroundEventHook != IntPtr.Zero)
        {
            return;
        }

        _foregroundEventCallback = ForegroundWinEventCallback;
        _foregroundEventHook = RawInputInterop.SetWinEventHook(
            RawInputInterop.EVENT_SYSTEM_FOREGROUND,
            RawInputInterop.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            _foregroundEventCallback,
            0,
            0,
            RawInputInterop.WINEVENT_OUTOFCONTEXT | RawInputInterop.WINEVENT_SKIPOWNPROCESS);

        if (_foregroundEventHook == IntPtr.Zero)
        {
            var error = Marshal.GetLastPInvokeError();
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=HookInstallFailed | win32=0x{error:X8}");
            SetStatus($"Automatic hook management failed to start (Win32 {error})");
            _foregroundEventCallback = null;
            return;
        }

        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=HookInstalled | handle=0x{_foregroundEventHook.ToInt64():X}");
        SetStatus("Automatic hook management enabled");
    }

    private void StopAutomaticHookManagement(string reason)
    {
        CancelAutomaticReinstall($"Cancelled:{reason}");

        if (_foregroundEventHook != IntPtr.Zero)
        {
            var hook = _foregroundEventHook;
            _foregroundEventHook = IntPtr.Zero;
            if (!RawInputInterop.UnhookWinEvent(hook))
            {
                var error = Marshal.GetLastPInvokeError();
                QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=HookUninstallFailed | handle=0x{hook.ToInt64():X} | win32=0x{error:X8}");
            }
            else
            {
                QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=HookUninstalled | handle=0x{hook.ToInt64():X}");
            }
        }

        _foregroundEventCallback = null;
        SetStatus("Automatic hook management disabled");
    }

    private void ForegroundWinEventCallback(
        IntPtr winEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint eventThread,
        uint eventTime)
    {
        if (eventType != RawInputInterop.EVENT_SYSTEM_FOREGROUND)
        {
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => HandleForegroundChanged(hwnd));
    }

    private void HandleForegroundChanged(IntPtr hwnd)
    {
        if (!TryCreateForegroundSnapshot(hwnd, out var snapshot))
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ForegroundIgnored | reason=ProcessUnavailable");
            return;
        }

        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ForegroundChanged | process={snapshot.ProcessName} | hwnd=0x{snapshot.WindowHandle:X} | isRdp={snapshot.IsRdpClient}");

        var decision = _hookLifecyclePolicyState.EvaluateForegroundChange(
            EnableAutomaticHookManagementCheckBox.IsChecked == true,
            KeyboardHookEnabledCheckBox.IsChecked == true,
            snapshot,
            ParseAutomaticHookDelayMilliseconds());

        if (decision.CancelPendingReinstall)
        {
            CancelAutomaticReinstall($"Policy:{decision.Reason}");
        }

        if (decision.ScheduleReinstall)
        {
            ScheduleAutomaticReinstall(decision);
        }
        else if (decision.Reason == "CoalescedDuplicateForeground")
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ForegroundCoalesced | key={snapshot.Key}");
        }
    }

    private void ScheduleAutomaticReinstall(HookLifecycleDecision decision)
    {
        CancelAutomaticReinstall("Reschedule");

        _pendingAutomaticReinstallTarget = decision.Foreground;
        _automaticHookReinstallTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(Math.Max(0, decision.DelayMilliseconds))
        };
        _automaticHookReinstallTimer.Tick += AutomaticHookReinstallTimer_Tick;
        _automaticHookReinstallTimer.Start();

        QueueDispatchDiagnostic(
            $"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ReinstallScheduled | reason={decision.Reason} | delayMs={decision.DelayMilliseconds} | process={decision.Foreground.ProcessName} | hwnd=0x{decision.Foreground.WindowHandle:X}");
    }

    private void CancelAutomaticReinstall(string reason)
    {
        if (_automaticHookReinstallTimer is null)
        {
            return;
        }

        _automaticHookReinstallTimer.Stop();
        _automaticHookReinstallTimer.Tick -= AutomaticHookReinstallTimer_Tick;
        _automaticHookReinstallTimer = null;
        _pendingAutomaticReinstallTarget = null;
        _hookLifecyclePolicyState.MarkPendingConsumed();

        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ReinstallCancelled | reason={reason}");
    }

    private void AutomaticHookReinstallTimer_Tick(object? sender, EventArgs e)
    {
        if (_automaticHookReinstallTimer is null)
        {
            return;
        }

        _automaticHookReinstallTimer.Stop();
        _automaticHookReinstallTimer.Tick -= AutomaticHookReinstallTimer_Tick;
        _automaticHookReinstallTimer = null;

        var target = _pendingAutomaticReinstallTarget;
        _pendingAutomaticReinstallTarget = null;
        _hookLifecyclePolicyState.MarkPendingConsumed();

        if (target is null)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ReinstallSkipped | reason=NoPendingTarget");
            return;
        }

        if (!TryCreateForegroundSnapshot(RawInputInterop.GetForegroundWindow(), out var currentForeground))
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ReinstallSkipped | reason=CurrentForegroundUnavailable");
            return;
        }

        if (!currentForeground.IsRdpClient)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ReinstallSkipped | reason=ForegroundNoLongerRdp | process={currentForeground.ProcessName}");
            return;
        }

        if (currentForeground.Key != target.Value.Key)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ReinstallSkipped | reason=ForegroundChanged | expected={target.Value.Key} | actual={currentForeground.Key}");
            return;
        }

        if (KeyboardHookEnabledCheckBox.IsChecked != true)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ReinstallSkipped | reason=KeyboardHookDisabled");
            return;
        }

        try
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ReinstallStarting | process={currentForeground.ProcessName} | hwnd=0x{currentForeground.WindowHandle:X}");
            _keyboardHookDiagnostics.Reinstall();
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ReinstallCompleted | process={currentForeground.ProcessName} | hwnd=0x{currentForeground.WindowHandle:X}");
        }
        catch (Exception exception)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ReinstallFailed | error={exception.Message}");
            SetStatus($"Automatic hook reinstall failed: {exception.Message}");
        }
    }

    private int ParseAutomaticHookDelayMilliseconds()
    {
        if (!int.TryParse(AutomaticHookReinstallDelayMsTextBox.Text.Trim(), out var delay) || delay < 0)
        {
            return 250;
        }

        return delay;
    }

    private bool TryCreateForegroundSnapshot(IntPtr hwnd, out ForegroundSnapshot snapshot)
    {
        snapshot = default;
        var handle = hwnd == IntPtr.Zero ? RawInputInterop.GetForegroundWindow() : hwnd;
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        RawInputInterop.GetWindowThreadProcessId(handle, out var processId);
        if (processId == 0)
        {
            return false;
        }

        try
        {
            var processName = Process.GetProcessById((int)processId).ProcessName;
            snapshot = new ForegroundSnapshot(processName, handle);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void DirectHidEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_initializingUi)
        {
            return;
        }

        if (DirectHidEnabledCheckBox.IsChecked == true)
        {
            if (_directHidDiagnostics.IsReading)
            {
                return;
            }

            DirectHidOpen_Click(sender, e);
            return;
        }

        _directHidDiagnostics.StopReading();
    }

    private void RefreshDirectHidDevices()
    {
        _directHidDiagnostics.RefreshDevices();
        DirectHidDeviceComboBox.ItemsSource = _directHidDiagnostics.Devices;
        if (_directHidDiagnostics.Devices.Count > 0)
        {
            DirectHidDeviceComboBox.SelectedIndex = 0;
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _rawInputManager?.RefreshDevices();
            RefreshDeviceList();
        }
        catch (Exception exception)
        {
            SetStatus($"Device refresh failed: {exception.Message}");
        }
    }

    private void RefreshDeviceList()
    {
        if (_rawInputManager is null)
        {
            return;
        }

        DeviceList.Items.Clear();
        foreach (var device in _rawInputManager.Devices)
        {
            DeviceList.Items.Add(
                $"HDevice=0x{device.DeviceHandle.ToInt64():X} | {device.Type} | {device.VendorId} {device.ProductId} | {device.Path}");
        }
    }

    private async void RefreshVolumeState_Click(object sender, RoutedEventArgs e)
    {
        await RefreshVolumeStateAsync();
    }

    private async Task RefreshVolumeStateAsync()
    {
        var state = await _volumeService.GetStateAsync(CancellationToken.None);
        if (!state.Available)
        {
            LocalVolumeStateText.Text = state.Message;
            return;
        }

        LocalVolumeStateText.Text = $"Local volume {(int)Math.Round(state.Scalar * 100f)}% | Mute={state.IsMuted}";
    }

    private async void RefreshMediaSessions_Click(object sender, RoutedEventArgs e)
    {
        await RefreshLocalMediaSessionsAsync("ManualRefresh");
    }

    private async Task RefreshLocalMediaSessionsAsync(string reason)
    {
        try
        {
            var snapshots = await _localMediaSessionDiagnostics.GetSessionsAsync(CancellationToken.None);

            if (!Dispatcher.CheckAccess())
            {
                await Dispatcher.BeginInvoke(() => RenderLocalMediaSessions(snapshots, reason));
                return;
            }

            RenderLocalMediaSessions(snapshots, reason);
        }
        catch (Exception exception)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | LocalMediaSessions | RefreshFailed | reason={reason} | error={exception.Message}");
            if (Dispatcher.CheckAccess())
            {
                LocalMediaSessionsList.Items.Clear();
                LocalMediaSessionsList.Items.Add($"(refresh failed) {exception.Message}");
            }
        }
    }

    private void RenderLocalMediaSessions(IReadOnlyList<LocalMediaSessionSnapshot> snapshots, string reason)
    {
        LocalMediaSessionsList.Items.Clear();
        if (snapshots.Count == 0)
        {
            LocalMediaSessionsList.Items.Add("(no registered media sessions)");
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | LocalMediaSessions | PanelUpdated | reason={reason} | count=0");
            return;
        }

        foreach (var session in snapshots)
        {
            var currentMark = session.IsCurrent ? "[Current]" : "[ ]";
            LocalMediaSessionsList.Items.Add(
                $"{currentMark} {session.SourceAppUserModelId} | Status={session.PlaybackStatus} | " +
                $"Actions={session.SupportedActions} | Title='{session.Title}' | Artist='{session.Artist}' | Album='{session.Album}'");
        }

        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | LocalMediaSessions | PanelUpdated | reason={reason} | count={snapshots.Count}");
    }

    private async void LocalMediaSessionDiagnostics_SessionsChanged(object? sender, LocalMediaSessionsChangedEventArgs e)
    {
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | LocalMediaSessions | Notification | type={e.Reason}");
        await RefreshLocalMediaSessionsAsync(e.Reason);
    }

    private async Task ExecuteManualActionAsync(MediaAction action)
    {
        var request = new MediaActionRequest(
            action,
            false,
            MediaCommandSource.Manual,
            $"manual:{action}:{DateTimeOffset.Now:O}",
            DateTimeOffset.Now,
            RawInputInterop.GetForegroundWindow());

        var execution = await _localActionDispatcher.DispatchAsync(
            request,
            BuildDispatchContext(),
            CancellationToken.None);

        QueueDiagnostic($"{DateTimeOffset.Now:O} | LocalActionManual | Action={action} | Executed={execution.Executed} | Reason={execution.Reason} | Result={execution.Result.Message}");
        SetStatus($"Manual action {action}: {execution.Result.Message}");
        await RefreshVolumeStateAsync();
    }

    private async void ManualVolumeUp_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteManualActionAsync(MediaAction.VolumeUp);
    }

    private async void ManualVolumeDown_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteManualActionAsync(MediaAction.VolumeDown);
    }

    private async void ManualMute_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteManualActionAsync(MediaAction.Mute);
    }

    private async void ManualNext_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteManualActionAsync(MediaAction.Next);
    }

    private async void ManualPrevious_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteManualActionAsync(MediaAction.Previous);
    }

    private async void ManualPlayPause_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteManualActionAsync(MediaAction.PlayPause);
    }

    private async void ManualStop_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteManualActionAsync(MediaAction.Stop);
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        DiagnosticList.Items.Clear();
        _boundedLog.Clear();
        while (_pendingEntries.TryDequeue(out _))
        {
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        var entries = new string[DiagnosticList.Items.Count];
        for (var index = 0; index < DiagnosticList.Items.Count; index++)
        {
            entries[index] = DiagnosticList.Items[index]?.ToString() ?? "";
        }

        var text = string.Join(Environment.NewLine, entries);
        if (!string.IsNullOrWhiteSpace(text))
        {
            Clipboard.SetText(text);
            SetStatus("Copied visible diagnostic entries to the clipboard");
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_keyboardHookReinstallTimer is not null)
        {
            _keyboardHookReinstallTimer.Stop();
            _keyboardHookReinstallTimer.Tick -= KeyboardHookReinstallTimer_Tick;
            _keyboardHookReinstallTimer = null;
        }

        if (_automaticHookReinstallTimer is not null)
        {
            _automaticHookReinstallTimer.Stop();
            _automaticHookReinstallTimer.Tick -= AutomaticHookReinstallTimer_Tick;
            _automaticHookReinstallTimer = null;
        }

        if (_foregroundEventHook != IntPtr.Zero)
        {
            var hook = _foregroundEventHook;
            _foregroundEventHook = IntPtr.Zero;
            _ = RawInputInterop.UnhookWinEvent(hook);
        }

        _foregroundEventCallback = null;

        _batchTimer.Stop();
        _localMediaSessionDiagnostics.SessionsChanged -= LocalMediaSessionDiagnostics_SessionsChanged;
        if (_mediaPlaybackService is IDisposable disposablePlaybackService)
        {
            disposablePlaybackService.Dispose();
        }
        _overlayPresenter.Dispose();
        _dispatchWorker.Dispose();
        _directHidDiagnostics.Dispose();
        _keyboardHookDiagnostics.Dispose();
        _rawInputManager?.Dispose();
    }

    private void QueueDispatchDiagnostic(string line)
    {
        QueueDiagnosticInternal(line, applyFilter: false);
    }

    private void QueueDiagnostic(string line)
    {
        QueueDiagnosticInternal(line, applyFilter: true);
    }

    private void QueueDiagnosticInternal(string line, bool applyFilter)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => QueueDiagnosticInternal(line, applyFilter));
            return;
        }

        if (applyFilter)
        {
            var filter = FilterTextBox.Text.Trim();
            if (!string.IsNullOrWhiteSpace(filter) &&
                !line.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        _boundedLog.Add(line);
        _pendingEntries.Enqueue(line);
    }

    private static string GetForegroundProcessName()
    {
        var hwnd = RawInputInterop.GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
        {
            return string.Empty;
        }

        RawInputInterop.GetWindowThreadProcessId(hwnd, out var processId);
        if (processId == 0)
        {
            return string.Empty;
        }

        try
        {
            return Process.GetProcessById((int)processId).ProcessName;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string GetForegroundWindowSummary()
    {
        var hwnd = RawInputInterop.GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
        {
            return "(none)";
        }

        RawInputInterop.GetWindowThreadProcessId(hwnd, out var processId);

        var titleLength = RawInputInterop.GetWindowTextLength(hwnd);
        var textBuffer = new char[Math.Max(titleLength + 1, 1)];
        _ = RawInputInterop.GetWindowText(hwnd, textBuffer, textBuffer.Length);
        var title = new string(textBuffer).TrimEnd('\0');

        try
        {
            var process = Process.GetProcessById((int)processId);
            var processName = process.ProcessName;
            return $"{processName}({processId}) '{title}'";
        }
        catch
        {
            return $"pid={processId} '{title}'";
        }
    }
}
