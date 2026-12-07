using System.ComponentModel;
using System.Diagnostics;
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
    private readonly ILocalMediaActionDispatcher _localActionDispatcher;
    private readonly MediaActionDispatchWorker _dispatchWorker;
    private DispatcherTimer? _keyboardHookReinstallTimer;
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
        _mediaPlaybackService = new GsmtcMediaPlaybackService();
        _localActionDispatcher = new LocalMediaActionDispatcher(
            _volumeService,
            _mediaPlaybackService,
            new MediaActionDeduplicator(TimeSpan.FromMilliseconds(250)),
            ParseVolumeStepScalar());
        _dispatchWorker = new MediaActionDispatchWorker(
            _localActionDispatcher,
            BuildDispatchContext,
            SetStatus,
            QueueDispatchDiagnostic);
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

    private async Task ExecuteManualActionAsync(MediaAction action)
    {
        var request = new MediaActionRequest(
            action,
            false,
            MediaCommandSource.Manual,
            $"manual:{action}:{DateTimeOffset.Now:O}",
            DateTimeOffset.Now);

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

        _batchTimer.Stop();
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
