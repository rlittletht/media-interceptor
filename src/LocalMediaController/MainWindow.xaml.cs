using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Configuration;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using Microsoft.Win32;
using System.Windows.Interop;
using System.Windows.Threading;
using LocalMediaController.Core;

namespace LocalMediaController;

public partial class MainWindow : Window
{
    private sealed class ShortcutMappingRow
    {
        public string ShortcutText { get; set; } = string.Empty;
        public string CommandText { get; set; } = string.Empty;
    }

    private sealed record AppWindowCandidate(
        IntPtr Handle,
        string Title,
        string ProcessName,
        int ProcessId,
        uint ThreadId,
        string ClassName,
        bool IsVisible,
        IntPtr ParentHandle,
        IntPtr OwnerHandle,
        IntPtr FirstChildHandle,
        uint WindowStyle,
        uint WindowExStyle)
    {
        public string DisplayText =>
            $"{Title} | proc={ProcessName}({ProcessId}) tid={ThreadId} | hwnd=0x{Handle.ToInt64():X} | class={ClassName} | parent=0x{ParentHandle.ToInt64():X} | owner=0x{OwnerHandle.ToInt64():X} | child=0x{FirstChildHandle.ToInt64():X} | style=0x{WindowStyle:X8} ex=0x{WindowExStyle:X8} | visible={IsVisible}";
    }

    private readonly BoundedLog _boundedLog = new(500);
    private readonly Queue<string> _pendingDisplayEntries = new();
    private readonly DispatcherTimer _batchTimer;
    private RawInputManager? _rawInputManager;
    private readonly KeyboardHookDiagnostics _keyboardHookDiagnostics;
    private readonly DirectHidDiagnostics _directHidDiagnostics;
    private readonly ILocalVolumeService _volumeService;
    private readonly ILocalMediaPlaybackService _mediaPlaybackService;
    private readonly ILocalMediaSessionDiagnostics _localMediaSessionDiagnostics;
    private readonly IGsmtcPlaybackBackend _gsmtcPlaybackBackend;
    private readonly IPandoraHotKeyPlaybackBackend _pandoraPlaybackBackend;
    private readonly ILocalMediaActionDispatcher _localActionDispatcher;
    private readonly MediaActionDispatchWorker _dispatchWorker;
    private readonly ShortcutCommandDispatcher _shortcutCommandDispatcher;
    private readonly LocalMediaOverlayPresenter _overlayPresenter;
    private readonly HookLifecyclePolicyState _hookLifecyclePolicyState = new();
    private readonly RdpWindowStateMonitor _rdpWindowStateMonitor = new();
    private readonly PeriodicEligibilityEvaluationController _periodicEligibilityController;
    private DispatcherTimer? _keyboardHookReinstallTimer;
    private DispatcherTimer? _automaticHookReinstallTimer;
    private DispatcherTimer? _periodicEligibilityTimer;
    private DispatcherTimer? _nativeEligibilityReevaluationTimer;
    private RawInputInterop.WinEventProc? _foregroundEventCallback;
    private IntPtr _foregroundWinEventHook;
    private IntPtr _locationWinEventHook;
    private int _winEventRegistrationManagedThreadId;
    private uint _winEventRegistrationNativeThreadId;
    private long _winEventCallbackTotalCount;
    private long _lastWinEventCallbackUtcTicks;
    private ForegroundSnapshot? _pendingAutomaticReinstallTarget;
    private bool _initializingUi;
    private bool _localActionsEnabledSnapshot;
    private bool _suppressionEnabledSnapshot;
    private bool _rdpForegroundOnlySnapshot;
    private bool _requireFullScreenRdpSnapshot;
    private bool _interceptionEligibleSnapshot;
    private bool _rdpForegroundSnapshot;
    private bool _isTrackedMediaSuppressionEnabledSnapshot;
    private bool _shortcutCaptureEnabledSnapshot;
    private int _keyboardHookGeneration;
    private int _autoReinstallRequestId;
    private int _manualReinstallRequestId;
    private long _foregroundNotificationCount;
    private long _locationNotificationCount;
    private long _nativeNotificationRejectedCount;
    private long _nativeEligibilityEvaluationCount;
    private long _periodicEligibilityEvaluationCount;
    private long _nativeEligibilityTransitionCount;
    private long _periodicEligibilityTransitionCount;
    private long _eligibilityTransitionCount;
    private DateTimeOffset _lastEligibilityEvaluationAt;
    private DateTimeOffset _lastEligibilityTransitionAt;
    private string _lastEligibilityTransitionSource = "(none)";
    private bool _verboseWindowEventDiagnosticsEnabled;
    private bool _winEventValidationMonitorOnlyEnabled;
    private bool _logPeriodicEligibilityEvaluationsEnabled;
    private readonly object _rdpSnapshotGate = new();
    private RdpInterceptionSnapshot _lastRdpSnapshot = RdpInterceptionSnapshot.Empty;
    private string? _lastEligibilityLogKey;
    private bool _pauseDiagnosticDisplay;
    private string? _pendingNativeEligibilityReevaluationSource;
    private IntPtr _preferredForegroundWindowSnapshot;
    private int _diagnosticEventSequence;
    private int _lastRenderedDiagnosticSequence;
    private int _firstCallbackLoggedGeneration;
    private readonly List<AppWindowCandidate> _applicationWindowCandidates = new();
    private readonly Dictionary<ushort, DateTimeOffset> _syntheticMediaKeyWindow = new();
    private SyntheticMediaEventHandlingMode _syntheticHandlingMode = SyntheticMediaEventHandlingMode.ApplyNormalSuppressionPolicy;
    private readonly SyntheticMediaMarker _syntheticMediaMarker = SyntheticMediaDiagnostics.CreateMarker(Environment.ProcessId);
    private WindowsShortcutCaptureSnapshot _shortcutCaptureSnapshot = new(ShortcutCaptureState.Idle, "(none)", "(none)", 0, null);
    private readonly object _shortcutMappingGate = new();
    private ShortcutMappingSnapshot _shortcutMappings = ShortcutMappingSnapshot.Empty;
    private int _shortcutMappingSnapshotGeneration;
    private ShortcutMappingSnapshot _lastValidShortcutMappings = ShortcutMappingSnapshot.Empty;
    private readonly ObservableCollection<ShortcutMappingRow> _shortcutMappingRows = [];
    private bool _shortcutPublicationScheduled;
    private long _shortcutDispatchRecognitionPublishedCount;
    private long _shortcutDispatchLookupCount;
    private long _shortcutDispatchMatchedCount;
    private long _shortcutDispatchQueuedCount;
    private long _shortcutLaunchAttemptedCount;
    private long _shortcutLaunchSucceededCount;
    private long _shortcutLaunchFailedCount;
    private string _lastMatchedShortcutMapping = "(none)";
    private string _lastCommandDispatchResult = "(none)";
    private static readonly HashSet<string> ExcludedWindowProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "msrdc",
        "mstsc"
    };
    private static readonly TimeSpan SyntheticMediaCorrelationWindow = TimeSpan.FromSeconds(2);

    private bool IsHookDemandEnabled(out bool mediaEnabled, out bool shortcutEnabled)
    {
        mediaEnabled = SuppressMediaKeysCheckBox.IsChecked == true;
        shortcutEnabled = IsShortcutCaptureEnabled();
        return mediaEnabled || shortcutEnabled;
    }

    private bool IsShortcutCaptureEnabled()
    {
        return Volatile.Read(ref _shortcutCaptureEnabledSnapshot);
    }

    private RdpInterceptionSnapshot GetLastRdpSnapshot()
    {
        lock (_rdpSnapshotGate)
        {
            return _lastRdpSnapshot;
        }
    }

    private void WindowEventDiagnosticsChanged(object sender, RoutedEventArgs e)
    {
        if (_initializingUi)
        {
            return;
        }

        _verboseWindowEventDiagnosticsEnabled = VerboseWindowEventDiagnosticsCheckBox.IsChecked == true;
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=WindowEventDiagnosticsChanged | enabled={_verboseWindowEventDiagnosticsEnabled}");
        SetStatus(_verboseWindowEventDiagnosticsEnabled
            ? "Verbose window event diagnostics enabled"
            : "Verbose window event diagnostics disabled");
    }

    private void PeriodicEligibilityEvaluationChanged(object sender, RoutedEventArgs e)
    {
        if (_initializingUi)
        {
            return;
        }

        var enabled = EnablePeriodicEligibilityEvaluationCheckBox.IsChecked == true;
        _periodicEligibilityController.SetEnabled(enabled);

        PersistPeriodicEligibilitySetting();
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=PeriodicEligibilityEvaluationChanged | enabled={enabled}");
        SetStatus(enabled
            ? "Periodic eligibility evaluation enabled"
            : "Periodic eligibility evaluation disabled");
    }

    private void PeriodicEligibilityLoggingChanged(object sender, RoutedEventArgs e)
    {
        if (_initializingUi)
        {
            return;
        }

        _logPeriodicEligibilityEvaluationsEnabled = LogPeriodicEligibilityEvaluationsCheckBox.IsChecked == true;
        PersistPeriodicEligibilityLoggingSetting();
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=PeriodicEligibilityLoggingChanged | enabled={_logPeriodicEligibilityEvaluationsEnabled}");
        SetStatus(_logPeriodicEligibilityEvaluationsEnabled
            ? "Periodic eligibility evaluation logging enabled"
            : "Periodic eligibility evaluation logging disabled");
    }

    private void WinEventValidationMonitorOnlyChanged(object sender, RoutedEventArgs e)
    {
        if (_initializingUi)
        {
            return;
        }

        _winEventValidationMonitorOnlyEnabled = WinEventValidationMonitorOnlyCheckBox.IsChecked == true;
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=WinEventValidationMonitorOnlyChanged | enabled={_winEventValidationMonitorOnlyEnabled}");

        if (EnableAutomaticHookManagementCheckBox.IsChecked == true)
        {
            StopAutomaticHookManagement("WinEventValidationMonitorToggle");
            StartAutomaticHookManagement();
        }

        SetStatus(_winEventValidationMonitorOnlyEnabled
            ? "WinEvent monitor-only diagnostic mode enabled"
            : "WinEvent monitor-only diagnostic mode disabled");
    }

    private void SetLastRdpSnapshot(RdpInterceptionSnapshot snapshot)
    {
        lock (_rdpSnapshotGate)
        {
            _lastRdpSnapshot = snapshot;
        }
    }

    public MainWindow()
    {
        _initializingUi = true;
        InitializeComponent();
        ShortcutMappingsDataGrid.ItemsSource = _shortcutMappingRows;
        LoadUserSettings();
        _periodicEligibilityController = new PeriodicEligibilityEvaluationController(StartPeriodicEligibilityEvaluation, StopPeriodicEligibilityEvaluation);
        _keyboardHookDiagnostics = new KeyboardHookDiagnostics(SetStatus, AddKeyboardHookDiagnostic, AddKeyboardHookLifecycleLog);
        _keyboardHookDiagnostics.ShortcutCaptureSnapshotChanged += HandleShortcutCaptureSnapshotChanged;
        _directHidDiagnostics = new DirectHidDiagnostics(SetStatus, AddDirectHidDiagnostic);
        _volumeService = new NAudioVolumeService();
        _gsmtcPlaybackBackend = new GsmtcMediaPlaybackService(QueueDispatchDiagnostic);
        _pandoraPlaybackBackend = new PandoraHotKeyPlaybackBackend(QueueDispatchDiagnostic);
        _mediaPlaybackService = new ProductionPlaybackService(_gsmtcPlaybackBackend, _pandoraPlaybackBackend, QueueDispatchDiagnostic);
        _localMediaSessionDiagnostics = (ILocalMediaSessionDiagnostics)_gsmtcPlaybackBackend;
        _localActionDispatcher = new LocalMediaActionDispatcher(
            _volumeService,
            _mediaPlaybackService,
            new MediaActionDeduplicator(TimeSpan.FromMilliseconds(250)),
            ParseVolumeStepScalar());
        _overlayPresenter = new LocalMediaOverlayPresenter(Dispatcher, QueueDispatchDiagnostic);
        _overlayPresenter.SetOverlayAnimationsEnabled(EnableOverlayAnimationsCheckBox.IsChecked != false);
        _syntheticHandlingMode = GetSyntheticHandlingModeFromUi();
        _keyboardHookDiagnostics.SyntheticMediaEventHandlingMode = _syntheticHandlingMode;
        _keyboardHookDiagnostics.SyntheticMarkerProcessId = Environment.ProcessId;
        _dispatchWorker = new MediaActionDispatchWorker(
            _localActionDispatcher,
            BuildDispatchContext,
            SetStatus,
            QueueDispatchDiagnostic,
            HandleDispatchExecutionCompleted);
        _shortcutCommandDispatcher = new ShortcutCommandDispatcher(new DefaultShortcutProcessLauncher(), QueueDispatchDiagnostic, HandleShortcutCommandDispatchEvent);
        ApplyKeyboardHookOptions();
        UpdateDispatchConfigurationSnapshot();
        _batchTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _batchTimer.Tick += BatchTimer_Tick;
        _batchTimer.Start();
        _periodicEligibilityController.Initialize(EnablePeriodicEligibilityEvaluationCheckBox.IsChecked == true);

        RefreshRdpInterceptionSnapshot("Startup");
        RefreshDirectHidDevices();
        _ = RefreshVolumeStateAsync();
        _localMediaSessionDiagnostics.SessionsChanged += LocalMediaSessionDiagnostics_SessionsChanged;
        _ = RefreshLocalMediaSessionsAsync("Startup");
        RefreshApplicationWindows();
        _winEventValidationMonitorOnlyEnabled = WinEventValidationMonitorOnlyCheckBox.IsChecked == true;
        UpdateHotKeyPreview();
        UpdateShortcutCaptureStatusUi();
        RevalidateShortcutMappingsAndApply("Startup");

        if (EnableAutomaticHookManagementCheckBox.IsChecked == true)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=AutomaticManagementStartupEnabled");
            StartAutomaticHookManagement();
        }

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
        if (execution.Result.Playback is { } playback)
        {
            QueueDispatchDiagnostic(
                $"{DateTimeOffset.Now:O} | LocalActionDispatch | stage=PlaybackBackendResult | action={request.Action} | backend={playback.Backend} | selectionReason={playback.SelectionReason} | gsmtcSessionCount={playback.GsmtcSessionCount?.ToString() ?? "(null)"} | pandoraCandidates={playback.PandoraCandidateCount?.ToString() ?? "(null)"} | processId={playback.TargetProcessId?.ToString() ?? "(null)"} | hwnd={(playback.TargetWindowHandle is null ? "(null)" : $"0x{playback.TargetWindowHandle.Value:X}")} | wParam={(playback.WParam is null ? "(null)" : $"0x{playback.WParam.Value:X}")} | lParam={(playback.LParam is null ? "(null)" : $"0x{playback.LParam.Value:X}")} | postResult={playback.PostMessageResult?.ToString() ?? "(null)"} | nativeError={playback.NativeError?.ToString() ?? "(null)"} | attempted={playback.CommandAttempted} | accepted={playback.CommandAccepted} | confirmation={playback.Confirmation}");
        }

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

            var (caption, primary, secondary, actionIcon) = BuildMediaOverlayDisplay(request, execution);

            _overlayPresenter.Show(
                new LocalMediaOverlayDisplay(
                    caption,
                    primary,
                    secondary,
                    actionIcon,
                    false,
                    0d),
                request.ForegroundWindowHandle);

            if (execution.Result.Playback is { } playback)
            {
                QueueDispatchDiagnostic(
                    $"{DateTimeOffset.Now:O} | LocalOverlay | stage=Shown | action={request.Action} | backend={playback.Backend} | selectionReason={playback.SelectionReason} | confirmation={playback.Confirmation} | targetHwnd=0x{request.ForegroundWindowHandle:X}");
            }
            else
            {
                QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | LocalOverlay | stage=Shown | action={request.Action} | targetHwnd=0x{request.ForegroundWindowHandle:X}");
            }
        }
        catch (Exception exception)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | LocalOverlay | stage=Error | action={request.Action} | message={exception.Message}");
        }
    }

    private static (string Caption, string Primary, string Secondary, OverlayIconKind Icon) BuildMediaOverlayDisplay(MediaActionRequest request, DispatchExecutionResult execution)
    {
        if (execution.Result.Playback is { } playback)
        {
            if (playback.Backend == PlaybackBackendKind.PandoraHotKey && playback.CommandAccepted)
            {
                var (primary, icon) = request.Action switch
                {
                    MediaAction.Next => ("Next Track", OverlayIconKind.Next),
                    MediaAction.Previous => ("Previous Track", OverlayIconKind.Previous),
                    _ => ("Play/Pause", OverlayIconKind.PlayPauseToggle)
                };

                return (
                    playback.SourceApplication ?? "Pandora",
                    primary,
                    "Command requested (execution not confirmed)",
                    icon);
            }

            if (playback.Backend == PlaybackBackendKind.Gsmtc)
            {
                var caption = string.IsNullOrWhiteSpace(playback.SourceApplication) ? "Local media" : playback.SourceApplication;
                if (!string.IsNullOrWhiteSpace(playback.MediaTitle))
                {
                    var artist = string.IsNullOrWhiteSpace(playback.MediaArtist) ? string.Empty : playback.MediaArtist;
                    var secondary = string.IsNullOrWhiteSpace(artist)
                        ? playback.MediaTitle
                        : $"{playback.MediaTitle} — {artist}";
                    var iconFromAction = request.Action switch
                    {
                        MediaAction.Next => OverlayIconKind.Next,
                        MediaAction.Previous => OverlayIconKind.Previous,
                        MediaAction.Stop => OverlayIconKind.Stop,
                        _ => OverlayIconKind.Play
                    };

                    var primary = request.Action == MediaAction.PlayPause && !string.IsNullOrWhiteSpace(playback.PlaybackState)
                        ? playback.PlaybackState
                        : request.Action switch
                        {
                            MediaAction.Next => "Next track",
                            MediaAction.Previous => "Previous track",
                            MediaAction.Stop => "Stop",
                            _ => "Play/Pause"
                        };

                    return (caption, primary, secondary, iconFromAction);
                }
            }
        }

        var (fallbackPrimary, fallbackSecondary, fallbackIcon) = request.Action switch
        {
            MediaAction.Next => ("Next track", execution.Result.Message, OverlayIconKind.Next),
            MediaAction.Previous => ("Previous track", execution.Result.Message, OverlayIconKind.Previous),
            MediaAction.PlayPause => BuildPlayPauseOverlay(execution.Result.Message),
            MediaAction.Stop => ("Stop", execution.Result.Message, OverlayIconKind.Stop),
            _ => (request.Action.ToString(), execution.Result.Message, OverlayIconKind.Play)
        };

        return ("Local media", fallbackPrimary, fallbackSecondary, fallbackIcon);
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
        if (request.Source == MediaCommandSource.RawInput)
        {
            RefreshRdpInterceptionSnapshot("RawInputCandidate");

            var decision = RdpInterceptionPolicy.Evaluate(
                new RdpInterceptionPolicyInput(
                    Volatile.Read(ref _isTrackedMediaSuppressionEnabledSnapshot),
                    Volatile.Read(ref _rdpForegroundOnlySnapshot),
                    Volatile.Read(ref _requireFullScreenRdpSnapshot),
                    true,
                    GetLastRdpSnapshot()));
            QueueDispatchDiagnostic(
                $"{DateTimeOffset.Now:O} | LocalActionDispatch | stage=EligibilityDecision | action={request.Action} | suppress={decision.ShouldSuppress} | dispatch={decision.ShouldDispatch} | reason={decision.DispatchReason}");

            if (!decision.ShouldDispatch)
            {
                QueueDispatchDiagnostic(
                    $"{DateTimeOffset.Now:O} | LocalActionDispatch | stage=CandidateSkipped | action={request.Action} | reason=InterceptionIneligible | detail={decision.DispatchReason}");
                return;
            }

            if (request.Action is MediaAction.Next or MediaAction.Previous or MediaAction.PlayPause or MediaAction.Stop)
            {
                var mappedVirtualKey = request.Action switch
                {
                    MediaAction.Next => RawInputInterop.VK_MEDIA_NEXT_TRACK,
                    MediaAction.Previous => RawInputInterop.VK_MEDIA_PREV_TRACK,
                    MediaAction.PlayPause => RawInputInterop.VK_MEDIA_PLAY_PAUSE,
                    MediaAction.Stop => RawInputInterop.VK_MEDIA_STOP,
                    _ => (ushort)0
                };

                if (mappedVirtualKey != 0)
                {
                    lock (_syntheticMediaKeyWindow)
                    {
                        if (_syntheticMediaKeyWindow.TryGetValue(mappedVirtualKey, out var syntheticTimestamp))
                        {
                            var age = DateTimeOffset.UtcNow - syntheticTimestamp;
                            if (age >= TimeSpan.Zero && age <= SyntheticMediaCorrelationWindow)
                            {
                                QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | LocalActionDispatch | stage=CandidateSkipped | action={request.Action} | reason=SyntheticCorrelation | vk=0x{mappedVirtualKey:X2} | ageMs={age.TotalMilliseconds:F3}");
                                return;
                            }

                            if (age > SyntheticMediaCorrelationWindow)
                            {
                                _syntheticMediaKeyWindow.Remove(mappedVirtualKey);
                            }
                        }
                    }
                }
            }
        }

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
        var snapshot = GetLastRdpSnapshot();
        var localEnabled = Volatile.Read(ref _localActionsEnabledSnapshot);
        var suppressionEnabled = Volatile.Read(ref _suppressionEnabledSnapshot);
        var isRdp = Volatile.Read(ref _rdpForegroundSnapshot);
        var interceptionEligible = Volatile.Read(ref _interceptionEligibleSnapshot);

        QueueDispatchDiagnostic(
            $"{DateTimeOffset.Now:O} | LocalActionDispatch | stage=PolicyInputs | localEnabled={localEnabled} | suppressionEnabled={suppressionEnabled} | foregroundProcess={snapshot.ForegroundProcessName}({snapshot.ForegroundProcessId}) | isRdp={isRdp} | fullScreen={snapshot.IsFullScreen} | eligible={interceptionEligible} | reason={snapshot.EligibilityReason}");

        return new DispatchContext(
            localEnabled,
            suppressionEnabled,
            isRdp,
            interceptionEligible,
            snapshot.EligibilityReason);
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
        Volatile.Write(ref _rdpForegroundOnlySnapshot, RdpForegroundOnlyCheckBox.IsChecked != false);
        Volatile.Write(ref _requireFullScreenRdpSnapshot, RequireFullScreenRdpCheckBox.IsChecked != false);
        Volatile.Write(ref _isTrackedMediaSuppressionEnabledSnapshot, SuppressMediaKeysCheckBox.IsChecked == true);
        Volatile.Write(ref _shortcutCaptureEnabledSnapshot, CaptureWindowsKeyShortcutsOptionCheckBox.IsChecked == true);
        RefreshRdpInterceptionSnapshot("ConfigurationChanged");
        UpdateShortcutCaptureStatusUi();
    }

    private void ApplyKeyboardHookOptions()
    {
        _keyboardHookDiagnostics.CaptureAllKeys = KeyboardHookAllKeysCheckBox.IsChecked == true;
        _keyboardHookDiagnostics.SuppressMediaKeys = SuppressMediaKeysCheckBox.IsChecked == true;
        _keyboardHookDiagnostics.RdpForegroundOnly = RdpForegroundOnlyCheckBox.IsChecked != false;
        _keyboardHookDiagnostics.RequireFullScreenRdpWindow = RequireFullScreenRdpCheckBox.IsChecked != false;
        _keyboardHookDiagnostics.CaptureWindowsKeyShortcuts = CaptureWindowsKeyShortcutsOptionCheckBox.IsChecked == true;
        _keyboardHookDiagnostics.InterceptionSnapshotProvider = GetLastRdpSnapshot;
        _keyboardHookDiagnostics.ShortcutEligibilityProvider = IsShortcutCaptureEligible;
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

        _manualReinstallRequestId++;
        var requestId = _manualReinstallRequestId;

        var foreground = GetForegroundWindowSummary();
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=ManualReinstallRequested | mode=Manual | requestId=M{requestId} | foreground={foreground} | keyboardHookEnabled={KeyboardHookEnabledCheckBox.IsChecked == true}");
        QueueDiagnostic($"{DateTimeOffset.Now:O} | KeyboardHookLifecycle | stage=ReinstallScheduled | mode=Manual | requestId=M{requestId} | delayMs={(int)TimeSpan.FromSeconds(delaySeconds).TotalMilliseconds} | foreground={foreground} | generation={_keyboardHookGeneration + 1}");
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

        var requestId = _manualReinstallRequestId;

        var foreground = GetForegroundWindowSummary();
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=ManualReinstallTimerFired | mode=Manual | requestId=M{requestId} | foreground={foreground}");
        QueueDiagnostic($"{DateTimeOffset.Now:O} | KeyboardHookLifecycle | stage=ReinstallStarting | mode=Manual | requestId=M{requestId} | foreground={foreground} | generation={_keyboardHookGeneration + 1}");

        try
        {
            _keyboardHookDiagnostics.Reinstall();
            _keyboardHookGeneration++;
            _firstCallbackLoggedGeneration = Math.Min(_firstCallbackLoggedGeneration, _keyboardHookGeneration - 1);
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=HookGenerationChanged | mode=Manual | requestId=M{requestId} | generation={_keyboardHookGeneration}");
            QueueDiagnostic($"{DateTimeOffset.Now:O} | KeyboardHookLifecycle | stage=ReinstallCompleted | mode=Manual | requestId=M{requestId} | generation={_keyboardHookGeneration}");
            SetStatus("KeyboardHook reinstalled");
        }
        catch (Exception exception)
        {
            QueueDiagnostic($"{DateTimeOffset.Now:O} | KeyboardHookLifecycle | stage=ReinstallFailed | mode=Manual | requestId=M{requestId} | error={exception.Message}");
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
        var syntheticInfo = diagnostic.IsApplicationGenerated
            ? "Synthetic=AppGenerated"
            : "Synthetic=ExternalOrPhysical";
        var foreground = GetForegroundWindowSummary();
        var line =
            $"{diagnostic.Timestamp:O} | KeyboardHook | Foreground={foreground} | VK=0x{diagnostic.VirtualKey:X2} " +
            $"| Scan=0x{diagnostic.ScanCode:X2} | Flags=0x{diagnostic.Flags:X8} | Extra=0x{diagnostic.ExtraInfo:X} | Tick={diagnostic.TickTimestamp} | Extended={diagnostic.IsExtended} | Injected={diagnostic.IsInjectedFlag} | CaptureBefore={diagnostic.CaptureStateBefore} | CaptureAfter={diagnostic.CaptureStateAfter} | Modifiers={diagnostic.ModifierState} | SuppressedKeys={diagnostic.SuppressedKeys} | Shortcut={diagnostic.RecognizedShortcut ?? "(none)"} | ShortcutCount={diagnostic.ShortcutRecognitionCount} | {classification} | {syntheticInfo} | {decision} | {diagnostic.State}";
        QueueDiagnostic(line);

        if (_keyboardHookGeneration > _firstCallbackLoggedGeneration)
        {
            _firstCallbackLoggedGeneration = _keyboardHookGeneration;
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | KeyboardHookLifecycle | stage=FirstCallbackAfterInstall | generation={_keyboardHookGeneration} | vk=0x{diagnostic.VirtualKey:X2} | state={diagnostic.State}");
        }

        if (diagnostic.RecognizedShortcut is not null)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCapture | stage=Recognized | shortcut={diagnostic.RecognizedShortcut} | count={diagnostic.ShortcutRecognitionCount}");
            TryDispatchShortcutCommand(diagnostic);
        }
    }

    private void TryDispatchShortcutCommand(KeyboardHookDiagnostics.HookDiagnosticEvent diagnostic)
    {
        var recognizedShortcut = diagnostic.RecognizedShortcut;
        if (recognizedShortcut is null)
        {
            return;
        }

        var correlationId = $"SC-{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}-{Interlocked.Increment(ref _shortcutDispatchRecognitionPublishedCount)}";
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=ShortcutRecognized | correlationId={correlationId} | shortcut={recognizedShortcut}");

        ShortcutMappingSnapshot snapshot;
        int snapshotGeneration;
        lock (_shortcutMappingGate)
        {
            snapshot = _shortcutMappings;
            snapshotGeneration = _shortcutMappingSnapshotGeneration;
        }

        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=RecognitionPublished | correlationId={correlationId} | snapshotGeneration={snapshotGeneration} | mappingCount={snapshot.Mappings.Length}");

        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=Recognized | correlationId={correlationId} | shortcut={recognizedShortcut} | modifiers={diagnostic.ModifierState} | snapshotGeneration={snapshotGeneration} | mappingCount={snapshot.Mappings.Length}");

        if (!ShortcutRecognizer.TryGetPrimaryVirtualKey(recognizedShortcut, out var primaryVirtualKey))
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=Skipped | correlationId={correlationId} | reason=PrimaryKeyParseFailed | shortcut={recognizedShortcut} | snapshotGeneration={snapshotGeneration} | mappingCount={snapshot.Mappings.Length}");
            return;
        }

        if (!ShortcutRecognizer.TryCreatePhysicalState(diagnostic.ModifierState, out var modifierState))
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=Skipped | correlationId={correlationId} | reason=ModifierStateParseFailed | shortcut={recognizedShortcut} | modifiers={diagnostic.ModifierState} | primaryVk=0x{primaryVirtualKey:X2} | snapshotGeneration={snapshotGeneration} | mappingCount={snapshot.Mappings.Length}");
            return;
        }

        Interlocked.Increment(ref _shortcutDispatchLookupCount);
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=MappingLookupStarted | correlationId={correlationId} | shortcut={recognizedShortcut} | primaryVk=0x{primaryVirtualKey:X2} | physicalModifiers={diagnostic.ModifierState} | normalizedModifiers={FormatPhysicalModifiers(modifierState)} | snapshotGeneration={snapshotGeneration} | mappingCount={snapshot.Mappings.Length}");

        var mapping = snapshot.FindMatch(primaryVirtualKey, modifierState);
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=Lookup | correlationId={correlationId} | shortcut={recognizedShortcut} | primaryVk=0x{primaryVirtualKey:X2} | normalizedModifiers={FormatPhysicalModifiers(modifierState)} | snapshotGeneration={snapshotGeneration} | mappingCount={snapshot.Mappings.Length}");

        if (mapping is null)
        {
            var reason = snapshot.Mappings.Length == 0 ? "NoActiveMappings" : "NoMatchingMapping";
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=MappingLookupUnmatched | correlationId={correlationId} | reason={reason} | shortcut={recognizedShortcut} | primaryVk=0x{primaryVirtualKey:X2} | normalizedModifiers={FormatPhysicalModifiers(modifierState)} | snapshotGeneration={snapshotGeneration} | mappingCount={snapshot.Mappings.Length}");
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=NoMatch | correlationId={correlationId} | reason={reason} | shortcut={recognizedShortcut} | primaryVk=0x{primaryVirtualKey:X2} | normalizedModifiers={FormatPhysicalModifiers(modifierState)} | snapshotGeneration={snapshotGeneration} | mappingCount={snapshot.Mappings.Length}");
            return;
        }

        Interlocked.Increment(ref _shortcutDispatchMatchedCount);
        _lastMatchedShortcutMapping = $"{mapping.ShortcutText} -> {mapping.CommandText}";
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=MappingLookupMatched | correlationId={correlationId} | configuredShortcut={mapping.ShortcutText} | row={mapping.RowIndex + 1}");
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=Matched | correlationId={correlationId} | shortcut={recognizedShortcut} | row={mapping.RowIndex + 1} | primaryVk=0x{primaryVirtualKey:X2} | normalizedModifiers={FormatPhysicalModifiers(modifierState)} | snapshotGeneration={snapshotGeneration} | mappingCount={snapshot.Mappings.Length} | command={mapping.CommandText}");
        if (!_shortcutCommandDispatcher.TryQueue(recognizedShortcut, mapping.CommandText, correlationId))
        {
            _lastCommandDispatchResult = "QueueFailed";
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=QueueFailed | correlationId={correlationId} | shortcut={recognizedShortcut} | row={mapping.RowIndex + 1}");
            return;
        }

        Interlocked.Increment(ref _shortcutDispatchQueuedCount);
        _lastCommandDispatchResult = "Queued";
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=CommandQueued | correlationId={correlationId} | shortcut={recognizedShortcut} | command={mapping.CommandText}");
    }

    private void HandleShortcutCommandDispatchEvent(ShortcutCommandDispatchEvent dispatchEvent)
    {
        switch (dispatchEvent.Stage)
        {
            case ShortcutCommandDispatchStage.DispatcherReceived:
                QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=DispatcherReceived | correlationId={dispatchEvent.CorrelationId} | shortcut={dispatchEvent.Shortcut}");
                break;
            case ShortcutCommandDispatchStage.CommandDequeued:
                QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=CommandDequeued | correlationId={dispatchEvent.CorrelationId} | shortcut={dispatchEvent.Shortcut}");
                break;
            case ShortcutCommandDispatchStage.ProcessLaunchAttempted:
                Interlocked.Increment(ref _shortcutLaunchAttemptedCount);
                _lastCommandDispatchResult = "LaunchAttempted";
                QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=ProcessLaunchAttempted | correlationId={dispatchEvent.CorrelationId} | shortcut={dispatchEvent.Shortcut} | command={dispatchEvent.Command}");
                break;
            case ShortcutCommandDispatchStage.ProcessLaunchSucceeded:
                Interlocked.Increment(ref _shortcutLaunchSucceededCount);
                _lastCommandDispatchResult = $"LaunchSucceeded pid={dispatchEvent.ProcessId?.ToString() ?? "(null)"}";
                QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=ProcessLaunchSucceeded | correlationId={dispatchEvent.CorrelationId} | shortcut={dispatchEvent.Shortcut} | processId={dispatchEvent.ProcessId?.ToString() ?? "(null)"}");
                break;
            case ShortcutCommandDispatchStage.ProcessLaunchFailed:
                Interlocked.Increment(ref _shortcutLaunchFailedCount);
                _lastCommandDispatchResult = $"LaunchFailed error={dispatchEvent.Error ?? "UnknownError"}";
                QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=ProcessLaunchFailed | correlationId={dispatchEvent.CorrelationId} | shortcut={dispatchEvent.Shortcut} | error={dispatchEvent.Error ?? "UnknownError"}");
                break;
        }
    }

    private static string FormatPhysicalModifiers(PhysicalModifierState modifiers)
    {
        var parts = new List<string>(6);
        if (modifiers.LeftCtrl) parts.Add("LCtrl");
        if (modifiers.RightCtrl) parts.Add("RCtrl");
        if (modifiers.LeftAlt) parts.Add("LAlt");
        if (modifiers.RightAlt) parts.Add("RAlt");
        if (modifiers.LeftShift) parts.Add("LShift");
        if (modifiers.RightShift) parts.Add("RShift");
        return parts.Count == 0 ? "(none)" : string.Join('+', parts);
    }

    private void ShortcutMappingsDataGrid_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        UpdateShortcutMappingSelectionState();
    }

    private void UpdateShortcutMappingSelectionState()
    {
        if (TestSelectedShortcutButton is null || ShortcutMappingsDataGrid is null)
        {
            return;
        }

        TestSelectedShortcutButton.IsEnabled = ShortcutMappingsDataGrid.SelectedItem is ShortcutMappingRow row &&
                                              !string.IsNullOrWhiteSpace(row.ShortcutText) &&
                                              !string.IsNullOrWhiteSpace(row.CommandText);
    }

    private void TestSelectedShortcut_Click(object sender, RoutedEventArgs e)
    {
        CommitShortcutMappingEditsForPersistence();
        RevalidateShortcutMappingsAndApply("ManualTestDispatch");

        if (ShortcutMappingsDataGrid.SelectedItem is not ShortcutMappingRow row)
        {
            SetStatus("Select a shortcut mapping before running test dispatch.");
            return;
        }

        var drafts = _shortcutMappingRows.Select((mappingRow, index) => new ShortcutMappingDraft(index, mappingRow.ShortcutText, mappingRow.CommandText)).ToArray();
        var validation = ShortcutMappingValidator.Validate(drafts);
        if (!validation.IsValid)
        {
            SetStatus("Cannot test shortcut dispatch while mappings are invalid.");
            return;
        }

        var selected = validation.ValidMappings.FirstOrDefault(mapping =>
            string.Equals(mapping.ShortcutText, row.ShortcutText, StringComparison.Ordinal) &&
            string.Equals(mapping.CommandText, row.CommandText, StringComparison.Ordinal));

        if (selected is null)
        {
            SetStatus("Selected mapping is not currently valid for test dispatch.");
            return;
        }

        var correlationId = $"SCM-{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}-{Interlocked.Increment(ref _shortcutDispatchRecognitionPublishedCount)}";
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=ManualDispatchRequested | correlationId={correlationId} | shortcut={selected.ShortcutText} | command={selected.CommandText}");

        if (!_shortcutCommandDispatcher.TryQueue($"Win+{selected.ShortcutText}", selected.CommandText, correlationId))
        {
            _lastCommandDispatchResult = "ManualQueueFailed";
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=QueueFailed | correlationId={correlationId} | shortcut={selected.ShortcutText} | source=ManualTest");
            SetStatus("Manual shortcut dispatch queue failed.");
            return;
        }

        Interlocked.Increment(ref _shortcutDispatchQueuedCount);
        _lastCommandDispatchResult = "ManualQueued";
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=CommandQueued | correlationId={correlationId} | shortcut={selected.ShortcutText} | source=ManualTest");
        SetStatus($"Manual shortcut dispatch queued for '{selected.ShortcutText}'.");
    }

    private void SetShortcutMappings(ShortcutMappingSnapshot snapshot, string source)
    {
        lock (_shortcutMappingGate)
        {
            _shortcutMappings = snapshot;
            _shortcutMappingSnapshotGeneration++;
        }

        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=RuntimeSnapshotPublished | source={source} | generation={_shortcutMappingSnapshotGeneration} | count={snapshot.Mappings.Length}");
        UpdateShortcutCaptureStatusUi();
    }

    private void AddShortcutMapping_Click(object sender, RoutedEventArgs e)
    {
        _shortcutMappingRows.Add(new ShortcutMappingRow());
        ShortcutMappingsDataGrid.SelectedIndex = _shortcutMappingRows.Count - 1;
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=ConfigRowAdded | count={_shortcutMappingRows.Count}");
        ScheduleShortcutMappingsCommit("RowAdded");
    }

    private void RemoveShortcutMapping_Click(object sender, RoutedEventArgs e)
    {
        if (ShortcutMappingsDataGrid.SelectedItem is ShortcutMappingRow row)
        {
            _shortcutMappingRows.Remove(row);
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=ConfigRowRemoved | count={_shortcutMappingRows.Count}");
            ScheduleShortcutMappingsCommit("RowRemoved");
        }
    }

    private void ShortcutMappingsDataGrid_CellEditEnding(object? sender, System.Windows.Controls.DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction == System.Windows.Controls.DataGridEditAction.Commit)
        {
            ScheduleShortcutMappingsCommit("CellEditCommitted");
        }
    }

    private void ShortcutMappingsDataGrid_RowEditEnding(object? sender, System.Windows.Controls.DataGridRowEditEndingEventArgs e)
    {
        if (e.EditAction == System.Windows.Controls.DataGridEditAction.Commit)
        {
            ScheduleShortcutMappingsCommit("RowEditCommitted");
        }
    }

    private void ScheduleShortcutMappingsCommit(string source)
    {
        if (_shortcutPublicationScheduled)
        {
            return;
        }

        _shortcutPublicationScheduled = true;
        Dispatcher.BeginInvoke(() =>
        {
            _shortcutPublicationScheduled = false;
            RevalidateShortcutMappingsAndApply(source);
        }, DispatcherPriority.Background);
    }

    private void RevalidateShortcutMappingsAndApply(string source)
    {
        var drafts = _shortcutMappingRows
            .Select((row, index) => new ShortcutMappingDraft(index, row.ShortcutText, row.CommandText))
            .ToArray();

        var validation = ShortcutMappingValidator.Validate(drafts);
        if (validation.IsValid)
        {
            var snapshot = new ShortcutMappingSnapshot(validation.ValidMappings);
            _lastValidShortcutMappings = snapshot;
            SetShortcutMappings(snapshot, source);
            ShortcutMappingsValidationStatusText.Text = $"Mappings valid: {validation.ValidMappings.Length}";
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=ValidationSucceeded | source={source} | count={validation.ValidMappings.Length}");
            UpdateShortcutMappingSelectionState();
            return;
        }

        SetShortcutMappings(_lastValidShortcutMappings, $"{source}:InvalidPreserveLastValid");
        var errors = validation.Errors
            .OrderBy(error => error.RowIndex)
            .Select(error => $"Row {error.RowIndex + 1}: {error.Message}");
        ShortcutMappingsValidationStatusText.Text = string.Join(Environment.NewLine, errors);
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=ValidationFailed | source={source} | errors={validation.Errors.Length}");
        UpdateShortcutMappingSelectionState();
    }

    private bool IsShortcutCaptureEligible()
    {
        var shortcutEnabled = Volatile.Read(ref _shortcutCaptureEnabledSnapshot);
        var eligible = Volatile.Read(ref _interceptionEligibleSnapshot);
        return shortcutEnabled && eligible;
    }

    private void HandleShortcutCaptureSnapshotChanged(WindowsShortcutCaptureSnapshot snapshot)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => HandleShortcutCaptureSnapshotChanged(snapshot));
            return;
        }

        _shortcutCaptureSnapshot = snapshot;
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCapture | stage=StateTransition | state={snapshot.State} | modifiers={snapshot.ModifierState} | suppressed={snapshot.SuppressedKeys} | last={snapshot.LastRecognizedShortcut ?? "(none)"} | count={snapshot.RecognitionCount}");
        UpdateShortcutCaptureStatusUi();
    }

    private void UpdateShortcutCaptureStatusUi()
    {
        var shortcutEnabled = IsShortcutCaptureEnabled();
        var eligible = Volatile.Read(ref _interceptionEligibleSnapshot);
        var snapshot = _shortcutCaptureSnapshot;

        ShortcutCaptureEnabledStateStatusText.Text = $"Shortcut capture enabled: {(shortcutEnabled ? "Yes" : "No")}";
        ShortcutCaptureEligibilityStateStatusText.Text = $"Shortcut capture eligible (full-screen RDP policy): {(eligible ? "Yes" : "No")}";
        ShortcutCaptureStateStatusText.Text = $"Capture state: {snapshot.State}";
        ShortcutCaptureModifiersStatusText.Text = $"Pressed modifiers: {snapshot.ModifierState}";
        ShortcutCaptureSuppressedKeysStatusText.Text = $"Suppressed keys: {snapshot.SuppressedKeys}";
        ShortcutCaptureLastShortcutStatusText.Text = $"Last shortcut: {snapshot.LastRecognizedShortcut ?? "(none)"}";
        ShortcutCaptureRecognitionCountStatusText.Text = $"Shortcut recognitions: {snapshot.RecognitionCount}";
        ShortcutCommandMappingsStatusText.Text = $"Shortcut command runtime mappings: {_shortcutMappings.Mappings.Length} (generation {_shortcutMappingSnapshotGeneration})";
        ShortcutCommandCountersStatusText.Text =
            $"Shortcut command counters: recognizedPublished={Interlocked.Read(ref _shortcutDispatchRecognitionPublishedCount)} lookup={Interlocked.Read(ref _shortcutDispatchLookupCount)} matched={Interlocked.Read(ref _shortcutDispatchMatchedCount)} queued={Interlocked.Read(ref _shortcutDispatchQueuedCount)} launchAttempted={Interlocked.Read(ref _shortcutLaunchAttemptedCount)} launchSucceeded={Interlocked.Read(ref _shortcutLaunchSucceededCount)} launchFailed={Interlocked.Read(ref _shortcutLaunchFailedCount)} | lastMatched={_lastMatchedShortcutMapping} | lastResult={_lastCommandDispatchResult}";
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

    private void DiagnosticFilterTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        RefreshDiagnosticDisplayFromRetained();
    }

    private void DiagnosticFilterSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_initializingUi)
        {
            return;
        }

        RefreshDiagnosticDisplayFromRetained();
    }

    private void DiagnosticFilterToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_initializingUi)
        {
            return;
        }

        RefreshDiagnosticDisplayFromRetained();
    }

    private void PauseDiagnosticsDisplayChanged(object sender, RoutedEventArgs e)
    {
        _pauseDiagnosticDisplay = PauseDiagnosticsDisplayCheckBox.IsChecked == true;
        if (!_pauseDiagnosticDisplay)
        {
            RefreshDiagnosticDisplayFromRetained();
        }

        SetStatus(_pauseDiagnosticDisplay
            ? "Diagnostic display updates paused; event collection continues"
            : "Diagnostic display updates resumed");
    }

    private void RefreshDiagnosticDisplayFromRetained()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(RefreshDiagnosticDisplayFromRetained);
            return;
        }

        DiagnosticList.Items.Clear();
        var retained = _boundedLog.Entries;
        for (var index = retained.Count - 1; index >= 0; index--)
        {
            var entry = retained[index];
            if (!ShouldDisplayDiagnosticEntry(entry))
            {
                continue;
            }

            DiagnosticList.Items.Add(entry);
        }

        _lastRenderedDiagnosticSequence = _diagnosticEventSequence;
    }

    private bool ShouldDisplayDiagnosticEntry(string line)
    {
        var source = ExtractDiagnosticSource(line);
        var isLifecycleDiagnostic = IsLifecycleDiagnosticSource(source);

        if (MediaOnlyCheckBox.IsChecked == true &&
            !isLifecycleDiagnostic &&
            !line.Contains("Candidate=", StringComparison.OrdinalIgnoreCase) &&
            !line.Contains("TrackedMediaVk", StringComparison.OrdinalIgnoreCase) &&
            !line.Contains("| DirectHid |", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (KeyboardCheckBox.IsChecked != true &&
            line.Contains("| KeyboardHook |", StringComparison.OrdinalIgnoreCase) &&
            line.Contains("NonMediaVk", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var textFilter = FilterTextBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(textFilter) &&
            !line.Contains(textFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var sourceFilter = (DiagnosticSourceFilterComboBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "All sources";
        if (!string.Equals(sourceFilter, "All sources", StringComparison.OrdinalIgnoreCase) &&
            !line.Contains($"| {sourceFilter} |", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var severityFilter = (DiagnosticSeverityFilterComboBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "All severity";
        if (!string.Equals(severityFilter, "All severity", StringComparison.OrdinalIgnoreCase) &&
            !line.Contains($"| severity={severityFilter}", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    private static bool IsLifecycleDiagnosticSource(string source)
    {
        return DiagnosticSourceClassifier.IsLifecycleOperational(source);
    }

    private void BatchTimer_Tick(object? sender, EventArgs e)
    {
        KeyboardHookCallbackCountText.Text = $"Hook callbacks={_keyboardHookDiagnostics.CallbackInvocationCount}";
        UpdateEligibilityStatusUi();

        var count = Math.Min(_pendingDisplayEntries.Count, 100);
        for (var index = 0; index < count && _pendingDisplayEntries.TryDequeue(out var entry); index++)
        {
            if (_pauseDiagnosticDisplay)
            {
                break;
            }

            DiagnosticList.Items.Insert(0, entry);
        }

        while (DiagnosticList.Items.Count > 500)
        {
            DiagnosticList.Items.RemoveAt(DiagnosticList.Items.Count - 1);
        }

        if (!_pauseDiagnosticDisplay && AutoScrollDiagnosticsCheckBox.IsChecked == true && DiagnosticList.Items.Count > 0)
        {
            DiagnosticList.ScrollIntoView(DiagnosticList.Items[0]);
        }
    }

    private void StartPeriodicEligibilityEvaluation()
    {
        if (_periodicEligibilityTimer is not null)
        {
            return;
        }

        _periodicEligibilityTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _periodicEligibilityTimer.Tick += PeriodicEligibilityTimer_Tick;
        _periodicEligibilityTimer.Start();
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=PeriodicEligibilityStarted | intervalMs=250");
    }

    private void StopPeriodicEligibilityEvaluation()
    {
        if (_periodicEligibilityTimer is null)
        {
            return;
        }

        _periodicEligibilityTimer.Stop();
        _periodicEligibilityTimer.Tick -= PeriodicEligibilityTimer_Tick;
        _periodicEligibilityTimer = null;
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=PeriodicEligibilityStopped");
    }

    private void PeriodicEligibilityTimer_Tick(object? sender, EventArgs e)
    {
        Interlocked.Increment(ref _periodicEligibilityEvaluationCount);
        if (_logPeriodicEligibilityEvaluationsEnabled)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=PeriodicEligibilityEvaluationTick");
        }

        RefreshRdpInterceptionSnapshot("PeriodicEvaluation");
    }

    private void UpdateEligibilityStatusUi()
    {
        var snapshot = GetLastRdpSnapshot();
        var lastCallbackTicks = Interlocked.Read(ref _lastWinEventCallbackUtcTicks);
        var lastCallbackAt = lastCallbackTicks == 0 ? "(none)" : new DateTimeOffset(lastCallbackTicks, TimeSpan.Zero).ToString("O");
        var autoManagementEnabled = EnableAutomaticHookManagementCheckBox.IsChecked == true;
        ForegroundWindowStatusText.Text = $"Foreground: {snapshot.ForegroundProcessName}({snapshot.ForegroundProcessId}) hwnd=0x{snapshot.ForegroundWindowHandle:X} root=0x{snapshot.RootWindowHandle:X}";
        FullScreenClassificationStatusText.Text = $"Full-screen: {(snapshot.IsFullScreen ? "Yes" : "No")} ({snapshot.FullScreenReason})";
        InterceptionEligibilityStatusText.Text = $"Interception eligible: {(snapshot.Eligible ? "Yes" : "No")} ({snapshot.EligibilityReason})";
        EligibilityEvaluationTimingStatusText.Text = $"Last eval: {(_lastEligibilityEvaluationAt == default ? "(none)" : _lastEligibilityEvaluationAt.ToString("O"))} | Last transition: {(_lastEligibilityTransitionAt == default ? "(none)" : _lastEligibilityTransitionAt.ToString("O"))}";
        EligibilityTransitionStatusText.Text =
            $"Last transition source: {_lastEligibilityTransitionSource} | transitions={Interlocked.Read(ref _eligibilityTransitionCount)} | " +
            $"WinEvent autoMgmt={autoManagementEnabled}";
        WinEventRegistrationStatusText.Text =
            $"WinEvent registration: active={_foregroundEventCallback is not null} | fgHook=0x{_foregroundWinEventHook.ToInt64():X} | locHook=0x{_locationWinEventHook.ToInt64():X} | regNativeTid={_winEventRegistrationNativeThreadId} | regManagedTid={_winEventRegistrationManagedThreadId} | dispatcherThread={Dispatcher.CheckAccess()}";
        WindowEventCountersStatusText.Text =
            $"WinEvent callbacks={Interlocked.Read(ref _winEventCallbackTotalCount)} | Last callback={lastCallbackAt} | " +
            $"Foreground events={Interlocked.Read(ref _foregroundNotificationCount)} | " +
            $"Location events={Interlocked.Read(ref _locationNotificationCount)} | " +
            $"Rejected events={Interlocked.Read(ref _nativeNotificationRejectedCount)} | " +
            $"Native evals={Interlocked.Read(ref _nativeEligibilityEvaluationCount)} | " +
            $"Native transitions={Interlocked.Read(ref _nativeEligibilityTransitionCount)} | " +
            $"Periodic evals={Interlocked.Read(ref _periodicEligibilityEvaluationCount)} | " +
            $"Periodic transitions={Interlocked.Read(ref _periodicEligibilityTransitionCount)}";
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
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=KeyboardHookToggleRequested | mode=DirectToggle | enabled={KeyboardHookEnabledCheckBox.IsChecked == true}");
            if (KeyboardHookEnabledCheckBox.IsChecked == true)
            {
                _keyboardHookDiagnostics.Enable();
            }
            else
            {
                _keyboardHookDiagnostics.Disable();
            }

            if (KeyboardHookEnabledCheckBox.IsChecked == true)
            {
                _keyboardHookGeneration++;
                QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=HookGenerationChanged | mode=DirectToggle | generation={_keyboardHookGeneration}");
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

        PersistRequireFullScreenSetting();
        PersistShortcutCaptureSetting();
        ApplyKeyboardHookOptions();
        UpdateDispatchConfigurationSnapshot();
        _keyboardHookDiagnostics.InterceptionSnapshotProvider = GetLastRdpSnapshot;
        SetStatus(
            $"KeyboardHook suppression {(SuppressMediaKeysCheckBox.IsChecked == true ? "enabled" : "disabled")}; " +
            $"RDP foreground only {(RdpForegroundOnlyCheckBox.IsChecked == true ? "enabled" : "disabled")}; " +
            $"Require full-screen RDP {(RequireFullScreenRdpCheckBox.IsChecked == true ? "enabled" : "disabled")}; " +
            $"Shortcut capture {(IsShortcutCaptureEnabled() ? "enabled" : "disabled")}");

        QueueDispatchDiagnostic(
            $"{DateTimeOffset.Now:O} | HookLifecycle | stage=HookDemandStateChanged | suppressMedia={SuppressMediaKeysCheckBox.IsChecked == true} | shortcutCapture={IsShortcutCaptureEnabled()} | demand={IsHookDemandEnabled(out _, out _)} | autoManagement={EnableAutomaticHookManagementCheckBox.IsChecked == true}");

        var demandEnabled = IsHookDemandEnabled(out var mediaEnabled, out var shortcutEnabled);
        if (EnableAutomaticHookManagementCheckBox.IsChecked == true &&
            demandEnabled &&
            TryCreateForegroundSnapshot(RawInputInterop.GetForegroundWindow(), out var currentForeground) &&
            currentForeground.IsRdpClient &&
            currentForeground.IsInterceptionEligible)
        {
            var decision = _hookLifecyclePolicyState.EvaluateForegroundChange(
                true,
                KeyboardHookEnabledCheckBox.IsChecked == true,
                demandEnabled,
                currentForeground,
                ParseAutomaticHookDelayMilliseconds());

            if (decision.CancelPendingReinstall)
            {
                CancelAutomaticReinstall($"OptionChanged:{decision.Reason}");
            }

            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=PolicyDecision | trigger=OptionChangedDemandEnabled | reason={decision.Reason} | schedule={decision.ScheduleReinstall} | cancelPending={decision.CancelPendingReinstall}");

            if (decision.ScheduleReinstall)
            {
                ScheduleAutomaticReinstall(decision, "OptionChangedDemandEnabled", mediaEnabled, shortcutEnabled);
            }
        }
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

    private void SyntheticMediaHandlingModeChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_initializingUi)
        {
            return;
        }

        _syntheticHandlingMode = GetSyntheticHandlingModeFromUi();
        _keyboardHookDiagnostics.SyntheticMediaEventHandlingMode = _syntheticHandlingMode;
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AppCommandDiagnostics | SyntheticHandlingModeChanged | mode={_syntheticHandlingMode}");
    }

    private SyntheticMediaEventHandlingMode GetSyntheticHandlingModeFromUi()
    {
        return SyntheticMediaHandlingModeComboBox.SelectedIndex switch
        {
            1 => SyntheticMediaEventHandlingMode.AlwaysPassThrough,
            2 => SyntheticMediaEventHandlingMode.AlwaysSuppress,
            _ => SyntheticMediaEventHandlingMode.ApplyNormalSuppressionPolicy
        };
    }

    private void AutomaticHookManagementChanged(object sender, RoutedEventArgs e)
    {
        if (_initializingUi)
        {
            return;
        }

        if (EnableAutomaticHookManagementCheckBox.IsChecked == true)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=AutomaticManagementEnabled");
            StartAutomaticHookManagement();
        }
        else
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=AutomaticManagementDisabled");
            StopAutomaticHookManagement("AutomaticManagementDisabledByUser");
        }
    }

    private void StartAutomaticHookManagement()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(StartAutomaticHookManagement);
            return;
        }

        if (_foregroundWinEventHook != IntPtr.Zero || _locationWinEventHook != IntPtr.Zero)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=WinEventRegistrationSkipped | reason=AlreadyRegistered | foregroundHook=0x{_foregroundWinEventHook.ToInt64():X} | locationHook=0x{_locationWinEventHook.ToInt64():X}");
            return;
        }

        _foregroundEventCallback = ForegroundWinEventCallback;
        _winEventRegistrationManagedThreadId = Environment.CurrentManagedThreadId;
        _winEventRegistrationNativeThreadId = RawInputInterop.GetCurrentThreadId();
        var isDispatcherThread = Dispatcher.CheckAccess();

        QueueDispatchDiagnostic(
            $"{DateTimeOffset.Now:O} | HookLifecycle | stage=WinEventRegisterAttempt | eventMin=0x{RawInputInterop.EVENT_SYSTEM_FOREGROUND:X4} | eventMax=0x{RawInputInterop.EVENT_SYSTEM_FOREGROUND:X4} | flags=0x{RawInputInterop.WINEVENT_OUTOFCONTEXT:X8} | processFilter=0 | threadFilter=0 | nativeThread={_winEventRegistrationNativeThreadId} | managedThread={_winEventRegistrationManagedThreadId} | dispatcherThread={isDispatcherThread}");

        _foregroundWinEventHook = RawInputInterop.SetWinEventHook(
            RawInputInterop.EVENT_SYSTEM_FOREGROUND,
            RawInputInterop.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            _foregroundEventCallback,
            0,
            0,
            RawInputInterop.WINEVENT_OUTOFCONTEXT);

        var foregroundError = _foregroundWinEventHook == IntPtr.Zero ? Marshal.GetLastPInvokeError() : 0;
        QueueDispatchDiagnostic(
            $"{DateTimeOffset.Now:O} | HookLifecycle | stage=WinEventRegisterResult | eventMin=0x{RawInputInterop.EVENT_SYSTEM_FOREGROUND:X4} | eventMax=0x{RawInputInterop.EVENT_SYSTEM_FOREGROUND:X4} | flags=0x{RawInputInterop.WINEVENT_OUTOFCONTEXT:X8} | handle=0x{_foregroundWinEventHook.ToInt64():X} | success={(_foregroundWinEventHook != IntPtr.Zero)} | win32=0x{foregroundError:X8}");

        QueueDispatchDiagnostic(
            $"{DateTimeOffset.Now:O} | HookLifecycle | stage=WinEventRegisterAttempt | eventMin=0x{RawInputInterop.EVENT_OBJECT_LOCATIONCHANGE:X4} | eventMax=0x{RawInputInterop.EVENT_OBJECT_LOCATIONCHANGE:X4} | flags=0x{RawInputInterop.WINEVENT_OUTOFCONTEXT:X8} | processFilter=0 | threadFilter=0 | nativeThread={_winEventRegistrationNativeThreadId} | managedThread={_winEventRegistrationManagedThreadId} | dispatcherThread={isDispatcherThread}");

        _locationWinEventHook = RawInputInterop.SetWinEventHook(
            RawInputInterop.EVENT_OBJECT_LOCATIONCHANGE,
            RawInputInterop.EVENT_OBJECT_LOCATIONCHANGE,
            IntPtr.Zero,
            _foregroundEventCallback,
            0,
            0,
            RawInputInterop.WINEVENT_OUTOFCONTEXT);

        var locationError = _locationWinEventHook == IntPtr.Zero ? Marshal.GetLastPInvokeError() : 0;
        QueueDispatchDiagnostic(
            $"{DateTimeOffset.Now:O} | HookLifecycle | stage=WinEventRegisterResult | eventMin=0x{RawInputInterop.EVENT_OBJECT_LOCATIONCHANGE:X4} | eventMax=0x{RawInputInterop.EVENT_OBJECT_LOCATIONCHANGE:X4} | flags=0x{RawInputInterop.WINEVENT_OUTOFCONTEXT:X8} | handle=0x{_locationWinEventHook.ToInt64():X} | success={(_locationWinEventHook != IntPtr.Zero)} | win32=0x{locationError:X8}");

        if (_foregroundWinEventHook == IntPtr.Zero || _locationWinEventHook == IntPtr.Zero)
        {
            StopAutomaticHookManagement("WinEventRegistrationFailed");
            var combinedError = _foregroundWinEventHook == IntPtr.Zero ? foregroundError : locationError;
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=HookInstallFailed | win32=0x{combinedError:X8}");
            SetStatus($"Automatic hook management failed to start WinEvent hooks (Win32 {combinedError})");
            _foregroundEventCallback = null;
            return;
        }

        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=HookInstalled | foregroundHandle=0x{_foregroundWinEventHook.ToInt64():X} | locationHandle=0x{_locationWinEventHook.ToInt64():X}");
        SetStatus("Automatic hook management enabled");
        RefreshRdpInterceptionSnapshot("HookManagementStarted");
    }

    private void StopAutomaticHookManagement(string reason)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => StopAutomaticHookManagement(reason));
            return;
        }

        StopNativeEligibilityReevaluation();
        _pendingNativeEligibilityReevaluationSource = null;
        CancelAutomaticReinstall($"Cancelled:{reason}");

        if (_foregroundWinEventHook != IntPtr.Zero)
        {
            var hook = _foregroundWinEventHook;
            _foregroundWinEventHook = IntPtr.Zero;
            if (!RawInputInterop.UnhookWinEvent(hook))
            {
                var error = Marshal.GetLastPInvokeError();
                QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=HookUninstallFailed | event=EVENT_SYSTEM_FOREGROUND | handle=0x{hook.ToInt64():X} | win32=0x{error:X8}");
            }
            else
            {
                QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=HookUninstalled | event=EVENT_SYSTEM_FOREGROUND | handle=0x{hook.ToInt64():X}");
            }
        }

        if (_locationWinEventHook != IntPtr.Zero)
        {
            var hook = _locationWinEventHook;
            _locationWinEventHook = IntPtr.Zero;
            if (!RawInputInterop.UnhookWinEvent(hook))
            {
                var error = Marshal.GetLastPInvokeError();
                QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=HookUninstallFailed | event=EVENT_OBJECT_LOCATIONCHANGE | handle=0x{hook.ToInt64():X} | win32=0x{error:X8}");
            }
            else
            {
                QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=HookUninstalled | event=EVENT_OBJECT_LOCATIONCHANGE | handle=0x{hook.ToInt64():X}");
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
        Interlocked.Increment(ref _winEventCallbackTotalCount);
        Interlocked.Exchange(ref _lastWinEventCallbackUtcTicks, DateTimeOffset.UtcNow.UtcTicks);

        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (eventType == RawInputInterop.EVENT_SYSTEM_FOREGROUND)
            {
                Interlocked.Increment(ref _foregroundNotificationCount);
            }
            else if (eventType == RawInputInterop.EVENT_OBJECT_LOCATIONCHANGE)
            {
                Interlocked.Increment(ref _locationNotificationCount);
            }

            if (_verboseWindowEventDiagnosticsEnabled)
            {
                QueueDispatchDiagnostic(
                    $"{DateTimeOffset.Now:O} | HookLifecycle | stage=WinEventCallbackEntry | hook=0x{winEventHook.ToInt64():X} | eventType=0x{eventType:X} | hwnd=0x{hwnd.ToInt64():X} | objectId={idObject} | childId={idChild} | eventThread={eventThread} | eventTime={eventTime} | callbackTotal={Interlocked.Read(ref _winEventCallbackTotalCount)}");
            }

            if (_winEventValidationMonitorOnlyEnabled)
            {
                return;
            }

            LogWindowEventDiagnostic("Received", eventType, hwnd, idObject, idChild, eventThread, eventTime, null);

            if (eventType == RawInputInterop.EVENT_SYSTEM_FOREGROUND)
            {
                HandleForegroundChanged(hwnd);
                return;
            }

            if (eventType == RawInputInterop.EVENT_OBJECT_LOCATIONCHANGE)
            {
                HandleForegroundLocationChanged(hwnd, idObject);
            }
        });
    }

    private void LogWindowEventDiagnostic(string stage, uint eventType, IntPtr hwnd, int idObject, int idChild, uint eventThread, uint eventTime, string? reason)
    {
        if (!_verboseWindowEventDiagnosticsEnabled)
        {
            return;
        }

        var foreground = RawInputInterop.GetForegroundWindow();
        var eventRoot = hwnd == IntPtr.Zero ? IntPtr.Zero : RawInputInterop.GetAncestor(hwnd, RawInputInterop.GA_ROOT);
        var foregroundRoot = foreground == IntPtr.Zero ? IntPtr.Zero : RawInputInterop.GetAncestor(foreground, RawInputInterop.GA_ROOT);
        RawInputInterop.GetWindowThreadProcessId(hwnd, out var eventPid);
        RawInputInterop.GetWindowThreadProcessId(foreground, out var foregroundPid);
        var eventProcess = ResolveProcessNameSafe((int)eventPid);
        var foregroundProcess = ResolveProcessNameSafe((int)foregroundPid);
        var eventName = eventType switch
        {
            RawInputInterop.EVENT_SYSTEM_FOREGROUND => "EVENT_SYSTEM_FOREGROUND",
            RawInputInterop.EVENT_OBJECT_LOCATIONCHANGE => "EVENT_OBJECT_LOCATIONCHANGE",
            _ => $"0x{eventType:X}"
        };

        QueueDispatchDiagnostic(
            $"{DateTimeOffset.Now:O} | HookLifecycle | stage=WindowEvent{stage} | event={eventName} | hwnd=0x{hwnd.ToInt64():X} | objectId={idObject} | childId={idChild} | eventThread={eventThread} | eventTime={eventTime} | eventRoot=0x{eventRoot.ToInt64():X} | foregroundHwnd=0x{foreground.ToInt64():X} | foregroundRoot=0x{foregroundRoot.ToInt64():X} | eventProcess={eventProcess}({eventPid}) | foregroundProcess={foregroundProcess}({foregroundPid}) | accepted={string.IsNullOrEmpty(reason)} | ignoreReason={reason ?? "(none)"}");
    }

    private static string ResolveProcessNameSafe(int processId)
    {
        if (processId <= 0)
        {
            return "(unknown)";
        }

        try
        {
            return Process.GetProcessById(processId).ProcessName;
        }
        catch
        {
            return "(unknown)";
        }
    }

    private void HandleForegroundChanged(IntPtr hwnd)
    {
        Interlocked.Exchange(ref _preferredForegroundWindowSnapshot, hwnd);
        RefreshRdpInterceptionSnapshot("ForegroundChanged");
        ScheduleNativeEligibilityReevaluation("ForegroundChanged");

        if (!TryCreateForegroundSnapshot(hwnd, out var snapshot))
        {
            Interlocked.Increment(ref _nativeNotificationRejectedCount);
            LogWindowEventDiagnostic("Ignored", RawInputInterop.EVENT_SYSTEM_FOREGROUND, hwnd, unchecked((int)RawInputInterop.OBJID_WINDOW), 0, 0, 0, "ProcessUnavailable");
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ForegroundIgnored | reason=ProcessUnavailable");
            return;
        }

        LogWindowEventDiagnostic("Accepted", RawInputInterop.EVENT_SYSTEM_FOREGROUND, hwnd, unchecked((int)RawInputInterop.OBJID_WINDOW), 0, 0, 0, null);

        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ForegroundChanged | process={snapshot.ProcessName} | hwnd=0x{snapshot.WindowHandle:X} | isRdp={snapshot.IsRdpClient}");

        var demandEnabled = IsHookDemandEnabled(out var mediaEnabled, out var shortcutEnabled);
        var decision = _hookLifecyclePolicyState.EvaluateForegroundChange(
            EnableAutomaticHookManagementCheckBox.IsChecked == true,
            KeyboardHookEnabledCheckBox.IsChecked == true,
            demandEnabled,
            snapshot,
            ParseAutomaticHookDelayMilliseconds());

        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=PolicyDecision | trigger=ForegroundChanged | reason={decision.Reason} | schedule={decision.ScheduleReinstall} | cancelPending={decision.CancelPendingReinstall} | demand={demandEnabled} | mediaDemand={mediaEnabled} | shortcutDemand={shortcutEnabled} | process={snapshot.ProcessName} | hwnd=0x{snapshot.WindowHandle:X} | eligible={snapshot.IsInterceptionEligible}");

        if (decision.CancelPendingReinstall)
        {
            CancelAutomaticReinstall($"Policy:{decision.Reason}");
        }

        if (decision.ScheduleReinstall)
        {
            ScheduleAutomaticReinstall(decision, "ForegroundChanged", mediaEnabled, shortcutEnabled);
        }
        else if (decision.Reason is "ScheduledDemandEnabled" or "RescheduledDemandEnabled")
        {
            ScheduleAutomaticReinstall(decision, "DemandEnabled", mediaEnabled, shortcutEnabled);
        }
        else if (decision.Reason is "CoalescedDuplicateForeground" or "CoalescedUnchangedForeground")
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ForegroundCoalesced | key={snapshot.Key}");
        }
    }

    private void HandleForegroundLocationChanged(IntPtr hwnd, int idObject)
    {
        if (idObject != unchecked((int)RawInputInterop.OBJID_WINDOW))
        {
            Interlocked.Increment(ref _nativeNotificationRejectedCount);
            LogWindowEventDiagnostic("Ignored", RawInputInterop.EVENT_OBJECT_LOCATIONCHANGE, hwnd, idObject, 0, 0, 0, "ObjectIdNotWindow");
            return;
        }

        var foreground = RawInputInterop.GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            Interlocked.Increment(ref _nativeNotificationRejectedCount);
            LogWindowEventDiagnostic("Ignored", RawInputInterop.EVENT_OBJECT_LOCATIONCHANGE, hwnd, idObject, 0, 0, 0, "ForegroundUnavailable");
            return;
        }

        var foregroundRoot = RawInputInterop.GetAncestor(foreground, RawInputInterop.GA_ROOT);
        var eventRoot = RawInputInterop.GetAncestor(hwnd, RawInputInterop.GA_ROOT);
        if (foregroundRoot == IntPtr.Zero || eventRoot == IntPtr.Zero || foregroundRoot != eventRoot)
        {
            Interlocked.Increment(ref _nativeNotificationRejectedCount);
            LogWindowEventDiagnostic("Ignored", RawInputInterop.EVENT_OBJECT_LOCATIONCHANGE, hwnd, idObject, 0, 0, 0, "RootMismatch");
            return;
        }

        RefreshRdpInterceptionSnapshot("LocationChanged");
        ScheduleNativeEligibilityReevaluation("LocationChanged");
        LogWindowEventDiagnostic("Accepted", RawInputInterop.EVENT_OBJECT_LOCATIONCHANGE, hwnd, idObject, 0, 0, 0, null);
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=ForegroundLocationChanged | hwnd=0x{hwnd.ToInt64():X} | objectId={idObject}");
    }

    private void ScheduleNativeEligibilityReevaluation(string source)
    {
        if (EnableAutomaticHookManagementCheckBox.IsChecked != true)
        {
            return;
        }

        if (_nativeEligibilityReevaluationTimer is null)
        {
            _nativeEligibilityReevaluationTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(120)
            };
            _nativeEligibilityReevaluationTimer.Tick += NativeEligibilityReevaluationTimer_Tick;
        }

        _nativeEligibilityReevaluationTimer.Stop();
        _pendingNativeEligibilityReevaluationSource = source;
        _nativeEligibilityReevaluationTimer.Start();
    }

    private void StopNativeEligibilityReevaluation()
    {
        if (_nativeEligibilityReevaluationTimer is null)
        {
            return;
        }

        _nativeEligibilityReevaluationTimer.Stop();
        _nativeEligibilityReevaluationTimer.Tick -= NativeEligibilityReevaluationTimer_Tick;
        _nativeEligibilityReevaluationTimer = null;
    }

    private void NativeEligibilityReevaluationTimer_Tick(object? sender, EventArgs e)
    {
        if (_nativeEligibilityReevaluationTimer is null)
        {
            return;
        }

        var source = _pendingNativeEligibilityReevaluationSource;
        _pendingNativeEligibilityReevaluationSource = null;
        _nativeEligibilityReevaluationTimer.Stop();
        RefreshRdpInterceptionSnapshot("NativeDelayedReevaluation");
        LogWindowEventDiagnostic("DelayedReevaluation", RawInputInterop.EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, unchecked((int)RawInputInterop.OBJID_WINDOW), 0, 0, 0, source);
    }

    private void ScheduleAutomaticReinstall(HookLifecycleDecision decision, string triggerReason, bool mediaEnabled, bool shortcutEnabled)
    {
        CancelAutomaticReinstall("Reschedule");

        _pendingAutomaticReinstallTarget = decision.Foreground;
        _autoReinstallRequestId++;
        var requestId = _autoReinstallRequestId;
        _automaticHookReinstallTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(Math.Max(0, decision.DelayMilliseconds))
        };
        _automaticHookReinstallTimer.Tick += AutomaticHookReinstallTimer_Tick;
        _automaticHookReinstallTimer.Start();

        var eligible = Volatile.Read(ref _interceptionEligibleSnapshot);

        QueueDispatchDiagnostic(
            $"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ReinstallScheduled | mode=Automatic | requestId=A{requestId} | trigger={triggerReason} | reason={decision.Reason} | delayMs={decision.DelayMilliseconds} | process={decision.Foreground.ProcessName} | hwnd=0x{decision.Foreground.WindowHandle:X} | eligible={eligible} | mediaDemand={mediaEnabled} | shortcutDemand={shortcutEnabled} | generation={_keyboardHookGeneration + 1}");
        QueueDispatchDiagnostic(
            $"{DateTimeOffset.Now:O} | HookLifecycle | stage=AutomaticReinstallRequested | mode=Automatic | requestId=A{requestId} | trigger={triggerReason} | reason={decision.Reason} | delayMs={decision.DelayMilliseconds} | process={decision.Foreground.ProcessName} | hwnd=0x{decision.Foreground.WindowHandle:X} | eligible={eligible} | demand={(mediaEnabled || shortcutEnabled)}");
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

        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ReinstallCancelled | mode=Automatic | reason={reason}");
    }

    private void AutomaticHookReinstallTimer_Tick(object? sender, EventArgs e)
    {
        if (_automaticHookReinstallTimer is null)
        {
            return;
        }

        var startedAt = DateTimeOffset.UtcNow;

        _automaticHookReinstallTimer.Stop();
        _automaticHookReinstallTimer.Tick -= AutomaticHookReinstallTimer_Tick;
        _automaticHookReinstallTimer = null;

        var target = _pendingAutomaticReinstallTarget;
        _pendingAutomaticReinstallTarget = null;
        _hookLifecyclePolicyState.MarkPendingConsumed();

        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=AutomaticReinstallTimerFired | mode=Automatic | expectedKey={target?.Key ?? "(none)"}");

        if (target is null)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ReinstallSkipped | reason=NoPendingTarget");
            return;
        }

        if (!TryCreateForegroundSnapshot(RawInputInterop.GetForegroundWindow(), out var currentForeground))
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=EligibilityRevalidation | result=Unavailable | reason=CurrentForegroundUnavailable");
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ReinstallSkipped | reason=CurrentForegroundUnavailable");
            return;
        }

        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=EligibilityRevalidation | result=Available | process={currentForeground.ProcessName} | hwnd=0x{currentForeground.WindowHandle:X} | eligible={currentForeground.IsInterceptionEligible} | reason={currentForeground.EligibilityReason}");

        if (!currentForeground.IsRdpClient)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ReinstallSkipped | reason=ForegroundNoLongerRdp | process={currentForeground.ProcessName}");
            return;
        }

        if (!currentForeground.IsInterceptionEligible)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ReinstallSkipped | reason=ForegroundIneligible | detail={currentForeground.EligibilityReason}");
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

        var captureSnapshot = _keyboardHookDiagnostics.CurrentShortcutCaptureSnapshot;
        if (captureSnapshot.IsCaptureActiveOrDraining)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ReinstallDeferred | reason=ShortcutCaptureActive | captureState={captureSnapshot.State} | suppressed={captureSnapshot.SuppressedKeys}");
            var demandEnabled = IsHookDemandEnabled(out var mediaEnabled, out var shortcutEnabled);
            var deferredDecision = new HookLifecycleDecision(
                ScheduleReinstall: true,
                CancelPendingReinstall: false,
                Reason: "DeferredShortcutCaptureActive",
                Foreground: currentForeground,
                DelayMilliseconds: ParseAutomaticHookDelayMilliseconds());
            ScheduleAutomaticReinstall(deferredDecision, "DeferredShortcutCapture", mediaEnabled, shortcutEnabled);
            return;
        }

        try
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ReinstallStarting | mode=Automatic | process={currentForeground.ProcessName} | hwnd=0x{currentForeground.WindowHandle:X} | generation={_keyboardHookGeneration + 1}");
            _keyboardHookDiagnostics.Reinstall();
            _keyboardHookGeneration++;
            _firstCallbackLoggedGeneration = Math.Min(_firstCallbackLoggedGeneration, _keyboardHookGeneration - 1);
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=HookGenerationChanged | mode=Automatic | generation={_keyboardHookGeneration} | elapsedMs={(DateTimeOffset.UtcNow - startedAt).TotalMilliseconds:F3}");
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ReinstallCompleted | mode=Automatic | process={currentForeground.ProcessName} | hwnd=0x{currentForeground.WindowHandle:X} | generation={_keyboardHookGeneration}");
        }
        catch (Exception exception)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AutoHookLifecycle | stage=ReinstallFailed | mode=Automatic | error={exception.Message}");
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
            var interceptionSnapshot = GetLastRdpSnapshot();
            snapshot = new ForegroundSnapshot(
                processName,
                interceptionSnapshot.RootWindowHandle == 0 ? handle : interceptionSnapshot.RootWindowHandle,
                interceptionSnapshot.Eligible,
                interceptionSnapshot.EligibilityReason);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void RefreshRdpInterceptionSnapshot(string reason)
    {
        if (IsNativeEligibilityTrigger(reason))
        {
            Interlocked.Increment(ref _nativeEligibilityEvaluationCount);
        }

        var preferredForeground = IsNativeEligibilityTrigger(reason)
            ? Interlocked.Exchange(ref _preferredForegroundWindowSnapshot, IntPtr.Zero)
            : IntPtr.Zero;
        var snapshot = _rdpWindowStateMonitor.CaptureSnapshot(preferredForeground);
        var previousSnapshot = GetLastRdpSnapshot();
        SetLastRdpSnapshot(snapshot);
        _lastEligibilityEvaluationAt = DateTimeOffset.UtcNow;
        var demandEnabled = IsHookDemandEnabled(out var mediaEnabled, out var shortcutEnabled);

        var rdpForegroundOnly = Volatile.Read(ref _rdpForegroundOnlySnapshot);
        var requireFullScreen = Volatile.Read(ref _requireFullScreenRdpSnapshot);
        var suppressionEnabled = Volatile.Read(ref _isTrackedMediaSuppressionEnabledSnapshot);
        var decision = RdpInterceptionPolicy.Evaluate(
            new RdpInterceptionPolicyInput(
                suppressionEnabled,
                rdpForegroundOnly,
                requireFullScreen,
                true,
                snapshot));

        var eligible = decision.ShouldSuppress && decision.ShouldDispatch;
        Volatile.Write(ref _interceptionEligibleSnapshot, eligible);
        Volatile.Write(ref _rdpForegroundSnapshot, snapshot.IsRdpProcess);

        var transitionKey =
            new RdpEligibilityTransitionState(snapshot.RootWindowHandle, eligible, snapshot.IsFullScreen, snapshot.EligibilityReason, snapshot.ForegroundProcessId).Key;
        if (RdpEligibilityTransitionTracker.IsTransition(_lastEligibilityLogKey, new RdpEligibilityTransitionState(snapshot.RootWindowHandle, eligible, snapshot.IsFullScreen, snapshot.EligibilityReason, snapshot.ForegroundProcessId)))
        {
            _lastEligibilityTransitionAt = DateTimeOffset.UtcNow;
            _lastEligibilityTransitionSource = reason;
            Interlocked.Increment(ref _eligibilityTransitionCount);
            if (IsNativeEligibilityTrigger(reason))
            {
                Interlocked.Increment(ref _nativeEligibilityTransitionCount);
            }
            else if (IsPeriodicEligibilityTrigger(reason))
            {
                Interlocked.Increment(ref _periodicEligibilityTransitionCount);
            }

            _lastEligibilityLogKey = transitionKey;
            QueueDispatchDiagnostic(
                $"{DateTimeOffset.Now:O} | InterceptionEligibility | stage=Transition | trigger={reason} | proc={snapshot.ForegroundProcessName}({snapshot.ForegroundProcessId}) | hwnd=0x{snapshot.ForegroundWindowHandle:X} | root=0x{snapshot.RootWindowHandle:X} | class={snapshot.RootClassName} | style=0x{snapshot.WindowStyle:X8} | exStyle=0x{snapshot.WindowExStyle:X8} | zoomed={snapshot.IsZoomed} | iconic={snapshot.IsIconic} | winBounds={FormatRect(snapshot.WindowLeft, snapshot.WindowTop, snapshot.WindowRight, snapshot.WindowBottom)} | frameBounds={FormatRect(snapshot.ExtendedFrameLeft, snapshot.ExtendedFrameTop, snapshot.ExtendedFrameRight, snapshot.ExtendedFrameBottom)} | monBounds={FormatRect(snapshot.MonitorLeft, snapshot.MonitorTop, snapshot.MonitorRight, snapshot.MonitorBottom)} | monWork={FormatRect(snapshot.MonitorWorkLeft, snapshot.MonitorWorkTop, snapshot.MonitorWorkRight, snapshot.MonitorWorkBottom)} | virtualBounds={FormatRect(snapshot.VirtualLeft, snapshot.VirtualTop, snapshot.VirtualRight, snapshot.VirtualBottom)} | spansVirtual={snapshot.SpansMultipleMonitors} | fullScreen={snapshot.IsFullScreen} | fullScreenReason={snapshot.FullScreenReason} | eligible={eligible} | eligibleReason={decision.SuppressionReason}");
        }

        if (_verboseWindowEventDiagnosticsEnabled)
        {
            QueueDispatchDiagnostic(
                $"{DateTimeOffset.Now:O} | InterceptionEligibility | stage=SnapshotEvaluated | trigger={reason} | preferredHwnd=0x{preferredForeground.ToInt64():X} | previousProc={previousSnapshot.ForegroundProcessName}({previousSnapshot.ForegroundProcessId}) | previousHwnd=0x{previousSnapshot.ForegroundWindowHandle:X} | currentProc={snapshot.ForegroundProcessName}({snapshot.ForegroundProcessId}) | currentHwnd=0x{snapshot.ForegroundWindowHandle:X} | replaced={previousSnapshot.ForegroundWindowHandle != snapshot.ForegroundWindowHandle || previousSnapshot.ForegroundProcessId != snapshot.ForegroundProcessId} | eligibleBefore={previousSnapshot.Eligible} | eligibleAfter={snapshot.Eligible}");
        }

        if (EnableAutomaticHookManagementCheckBox.IsChecked == true)
        {
            var lifecycleSnapshot = new ForegroundSnapshot(
                snapshot.ForegroundProcessName,
                snapshot.RootWindowHandle,
                eligible,
                snapshot.EligibilityReason);
            var lifecycleDecision = _hookLifecyclePolicyState.EvaluateForegroundChange(
                true,
                KeyboardHookEnabledCheckBox.IsChecked == true,
                demandEnabled,
                lifecycleSnapshot,
                ParseAutomaticHookDelayMilliseconds());

            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | HookLifecycle | stage=PolicyDecision | trigger={reason} | reason={lifecycleDecision.Reason} | schedule={lifecycleDecision.ScheduleReinstall} | cancelPending={lifecycleDecision.CancelPendingReinstall} | demand={demandEnabled} | mediaDemand={mediaEnabled} | shortcutDemand={shortcutEnabled}");

            if (lifecycleDecision.CancelPendingReinstall)
            {
                CancelAutomaticReinstall($"EligibilityRefresh:{lifecycleDecision.Reason}");
            }

            if (lifecycleDecision.ScheduleReinstall)
            {
                ScheduleAutomaticReinstall(lifecycleDecision, reason, mediaEnabled, shortcutEnabled);
            }
        }

        UpdateShortcutCaptureStatusUi();
    }

    private static string FormatRect(int left, int top, int right, int bottom)
    {
        return $"[{left},{top},{right},{bottom}]";
    }

    private static bool IsNativeEligibilityTrigger(string reason)
    {
        return reason is "ForegroundChanged" or "LocationChanged" or "NativeDelayedReevaluation";
    }

    private static bool IsPeriodicEligibilityTrigger(string reason)
    {
        return reason == "PeriodicEvaluation";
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

    private void RefreshApplicationWindows_Click(object sender, RoutedEventArgs e)
    {
        RefreshApplicationWindows();
    }

    private void ApplicationWindowFilterTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        ApplyApplicationWindowFilter();
    }

    private void WindowDiscoveryOptionChanged(object sender, RoutedEventArgs e)
    {
        if (_initializingUi)
        {
            return;
        }

        RefreshApplicationWindows();
    }

    private void ApplicationWindowFilterTextBox_TextChangedWithRefresh(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        ApplyApplicationWindowFilter();

        if (_initializingUi)
        {
            return;
        }

        if (sender == ApplicationWindowProcessFilterTextBox || sender == ApplicationWindowPidFilterTextBox)
        {
            RefreshApplicationWindows();
        }
    }

    private void HotKeyFieldsChanged(object sender, EventArgs e)
    {
        if (_initializingUi)
        {
            return;
        }

        UpdateHotKeyPreview();
    }

    private void FindPandoraWindow_Click(object sender, RoutedEventArgs e)
    {
        FindPandoraWindow();
    }

    private void RefreshApplicationWindows()
    {
        try
        {
            var beforeForeground = GetForegroundWindowSummary();
            var ownProcessId = Environment.ProcessId;
            var candidates = new List<AppWindowCandidate>();
            var includeHidden = IncludeHiddenWindowsCheckBox.IsChecked == true;
            var includeChild = IncludeChildWindowsCheckBox.IsChecked == true;
            var includeMessageOnly = IncludeMessageOnlyWindowsCheckBox.IsChecked == true;
            var processFilter = ApplicationWindowProcessFilterTextBox.Text.Trim();
            var pidFilter = ApplicationWindowPidFilterTextBox.Text.Trim();

            void TryAddWindowCandidate(IntPtr hWnd)
            {
                try
                {
                    var title = ReadWindowTitle(hWnd);

                    var isVisible = RawInputInterop.IsWindowVisible(hWnd);
                    if (!includeHidden && !isVisible)
                    {
                        return;
                    }

                    if (string.IsNullOrWhiteSpace(title) && !includeMessageOnly)
                    {
                        return;
                    }

                    var threadId = RawInputInterop.GetWindowThreadProcessId(hWnd, out var processIdValue);
                    var processId = (int)processIdValue;
                    if (processId <= 0 || processId == ownProcessId)
                    {
                        return;
                    }

                    var processName = ResolveProcessName(processId);

                    if (ExcludedWindowProcesses.Contains(processName))
                    {
                        return;
                    }

                    var classBuffer = new char[256];
                    var classLength = RawInputInterop.GetClassName(hWnd, classBuffer, classBuffer.Length);
                    var className = classLength > 0
                        ? new string(classBuffer, 0, classLength)
                        : "(unknown)";

                    var parent = RawInputInterop.GetParent(hWnd);
                    var owner = RawInputInterop.GetWindow(hWnd, RawInputInterop.GW_OWNER);
                    var firstChild = RawInputInterop.GetWindow(hWnd, RawInputInterop.GW_CHILD);
                    var windowStyle = ReadWindowLongStyleBits(hWnd, RawInputInterop.GWL_STYLE);
                    var windowExStyle = ReadWindowLongStyleBits(hWnd, RawInputInterop.GWL_EXSTYLE);

                    if (!string.IsNullOrWhiteSpace(processFilter) &&
                        !processName.Contains(processFilter, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }

                    if (!string.IsNullOrWhiteSpace(pidFilter) &&
                        !processId.ToString().Contains(pidFilter, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }

                    candidates.Add(new AppWindowCandidate(
                        hWnd,
                        title,
                        processName,
                        processId,
                        threadId,
                        className,
                        isVisible,
                        parent,
                        owner,
                        firstChild,
                        windowStyle,
                        windowExStyle));
                }
                catch
                {
                }
            }

            RawInputInterop.EnumWindows((hWnd, _) =>
            {
                TryAddWindowCandidate(hWnd);

                if (includeChild)
                {
                    RawInputInterop.EnumChildWindows(hWnd, (child, _) =>
                    {
                        TryAddWindowCandidate(child);
                        return true;
                    }, IntPtr.Zero);
                }

                return true;
            }, IntPtr.Zero);

            if (includeMessageOnly)
            {
                var messageWindow = RawInputInterop.FindWindowEx(RawInputInterop.HWND_MESSAGE, IntPtr.Zero, null, null);
                while (messageWindow != IntPtr.Zero)
                {
                    TryAddWindowCandidate(messageWindow);
                    messageWindow = RawInputInterop.FindWindowEx(RawInputInterop.HWND_MESSAGE, messageWindow, null, null);
                }
            }

            _applicationWindowCandidates.Clear();
            _applicationWindowCandidates.AddRange(candidates.OrderBy(candidate => candidate.ProcessName).ThenBy(candidate => candidate.Title));

            ApplyApplicationWindowFilter();
            UpdateHotKeyPreview();

            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AppCommandDiagnostics | WindowEnumeration | count={_applicationWindowCandidates.Count} | includeHidden={includeHidden} | includeChild={includeChild} | includeMessageOnly={includeMessageOnly} | foregroundBefore={beforeForeground}");
        }
        catch (Exception exception)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AppCommandDiagnostics | WindowEnumerationFailed | error={exception.Message}");
            SetStatus($"Application window refresh failed: {exception.Message}");
        }
    }

    private void ApplyApplicationWindowFilter()
    {
        var filter = ApplicationWindowFilterTextBox.Text.Trim();
        var processFilter = ApplicationWindowProcessFilterTextBox.Text.Trim();
        var pidFilter = ApplicationWindowPidFilterTextBox.Text.Trim();
        IEnumerable<AppWindowCandidate> filtered = _applicationWindowCandidates;
        if (!string.IsNullOrWhiteSpace(filter))
        {
            filtered = filtered.Where(candidate =>
                candidate.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                candidate.ProcessName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                candidate.ClassName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                $"0x{candidate.Handle.ToInt64():X}".Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                candidate.ProcessId.ToString().Contains(filter, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(processFilter))
        {
            filtered = filtered.Where(candidate =>
                candidate.ProcessName.Contains(processFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(pidFilter))
        {
            filtered = filtered.Where(candidate =>
                candidate.ProcessId.ToString().Contains(pidFilter, StringComparison.OrdinalIgnoreCase));
        }

        var filteredList = filtered.ToList();
        ApplicationMediaWindowsList.ItemsSource = null;
        ApplicationMediaWindowsList.ItemsSource = filteredList;
        if (filteredList.Count > 0)
        {
            ApplicationMediaWindowsList.SelectedIndex = 0;
        }
        else
        {
        }

        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AppCommandDiagnostics | WindowFilterApplied | filter='{filter}' | processFilter='{processFilter}' | pidFilter='{pidFilter}' | visibleCount={filteredList.Count} | totalCount={_applicationWindowCandidates.Count}");
    }

    private void UpdateHotKeyPreview()
    {
        if (HotKeyIdTextBox is null ||
            HotKeyModifiersTextBox is null ||
            HotKeyVirtualKeyComboBox is null ||
            HotKeyWParamValueText is null ||
            HotKeyLParamValueText is null)
        {
            return;
        }

        if (!int.TryParse(HotKeyIdTextBox.Text.Trim(), out var id))
        {
            HotKeyWParamValueText.Text = "(invalid)";
            HotKeyLParamValueText.Text = "(invalid)";
            return;
        }

        if (!ushort.TryParse(HotKeyModifiersTextBox.Text.Trim(), out var modifiers))
        {
            HotKeyWParamValueText.Text = "(invalid)";
            HotKeyLParamValueText.Text = "(invalid)";
            return;
        }

        var vk = GetSelectedHotKeyVirtualKey();
        var wParam = AppCommandDiagnostics.EncodeHotKeyWParam(id);
        var lParam = AppCommandDiagnostics.EncodeHotKeyLParam(modifiers, vk);
        HotKeyWParamValueText.Text = $"0x{wParam.ToInt64():X}";
        HotKeyLParamValueText.Text = $"0x{lParam.ToInt64():X}";
    }

    private ushort GetSelectedHotKeyVirtualKey()
    {
        if (HotKeyVirtualKeyComboBox.SelectedItem is System.Windows.Controls.ComboBoxItem item &&
            item.Tag is string valueText &&
            ushort.TryParse(valueText, out var value))
        {
            return value;
        }

        return RawInputInterop.VK_MEDIA_PLAY_PAUSE;
    }

    private void ApplicationMediaWindowsList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (ApplicationMediaWindowsList.SelectedItem is AppWindowCandidate candidate)
        {
            HotKeyTargetHwndTextBox.Text = $"0x{candidate.Handle.ToInt64():X}";
        }
    }

    private void FindPandoraWindow()
    {
        var evaluated = PandoraWindowDiscovery.Discover(CancellationToken.None);
        var pandoraWindows = evaluated.Select(entry => ToAppWindowCandidate(entry.Candidate)).ToList();
        var matches = evaluated
            .Where(entry => entry.MatchResult.IsMatch)
            .Select(entry => ToAppWindowCandidate(entry.Candidate))
            .ToList();

        foreach (var entry in evaluated)
        {
            QueueDispatchDiagnostic(
                    $"{DateTimeOffset.Now:O} | AppCommandDiagnostics | PandoraDiscoveryEvaluation | reason={entry.MatchResult.Reason} | {FormatWindowCandidateDiagnostic(ToAppWindowCandidate(entry.Candidate))}");
        }

        QueueDispatchDiagnostic(
            $"{DateTimeOffset.Now:O} | AppCommandDiagnostics | PandoraDiscoverySummary | discovered={pandoraWindows.Count} | matched={matches.Count}");

        if (matches.Count == 1)
        {
            var candidate = matches[0];
            HotKeyTargetHwndTextBox.Text = $"0x{candidate.Handle.ToInt64():X}";
            ApplicationMediaWindowsList.ItemsSource = null;
            ApplicationMediaWindowsList.ItemsSource = matches;
            ApplicationMediaWindowsList.SelectedItem = candidate;
            QueueDispatchDiagnostic(
                $"{DateTimeOffset.Now:O} | AppCommandDiagnostics | PandoraDiscoveryAutoSelected | hwnd=0x{candidate.Handle.ToInt64():X} | process={candidate.ProcessName}({candidate.ProcessId}) | tid={candidate.ThreadId} | class={candidate.ClassName}");
            SetStatus($"Pandora receiver found: 0x{candidate.Handle.ToInt64():X}");
            return;
        }

        if (matches.Count > 1)
        {
            ApplicationMediaWindowsList.ItemsSource = null;
            ApplicationMediaWindowsList.ItemsSource = matches;
            ApplicationMediaWindowsList.SelectedItem = null;

            foreach (var candidate in matches)
            {
                QueueDispatchDiagnostic(
                    $"{DateTimeOffset.Now:O} | AppCommandDiagnostics | PandoraDiscoveryCandidate | {FormatWindowCandidateDiagnostic(candidate)}");
            }

            SetStatus($"Multiple Pandora candidates found ({matches.Count}). Select one manually.");
            return;
        }

        ApplicationMediaWindowsList.ItemsSource = null;
        ApplicationMediaWindowsList.ItemsSource = pandoraWindows;
        ApplicationMediaWindowsList.SelectedItem = null;

        if (pandoraWindows.Count == 0)
        {
            QueueDispatchDiagnostic(
                $"{DateTimeOffset.Now:O} | AppCommandDiagnostics | PandoraDiscoveryNoProcessWindows");
            SetStatus("No Pandora windows were discovered.");
            return;
        }

        foreach (var candidate in pandoraWindows)
        {
            QueueDispatchDiagnostic(
                $"{DateTimeOffset.Now:O} | AppCommandDiagnostics | PandoraDiscoveryNoMatchWindow | {FormatWindowCandidateDiagnostic(candidate)}");
        }

        SetStatus("Pandora windows discovered, but no WM_HOTKEY receiver match met the criteria.");
    }

    private static AppWindowCandidate ToAppWindowCandidate(PandoraWindowCandidate candidate)
    {
        return new AppWindowCandidate(
            candidate.Handle,
            candidate.Title,
            candidate.ProcessName,
            candidate.ProcessId,
            candidate.ThreadId,
            candidate.ClassName,
            candidate.IsVisible,
            candidate.ParentHandle,
            candidate.OwnerHandle,
            candidate.FirstChildHandle,
            candidate.WindowStyle,
            candidate.WindowExStyle);
    }

    private static uint ReadWindowLongStyleBits(IntPtr hwnd, int index)
    {
        return unchecked((uint)RawInputInterop.GetWindowLongPtr(hwnd, index).ToInt64());
    }

    private static string FormatWindowCandidateDiagnostic(AppWindowCandidate candidate)
    {
        return $"hwnd=0x{candidate.Handle.ToInt64():X} | process={candidate.ProcessName}({candidate.ProcessId}) | tid={candidate.ThreadId} | class={candidate.ClassName} | caption='{candidate.Title}' | parent=0x{candidate.ParentHandle.ToInt64():X} | owner=0x{candidate.OwnerHandle.ToInt64():X} | child=0x{candidate.FirstChildHandle.ToInt64():X} | style=0x{candidate.WindowStyle:X8} | exStyle=0x{candidate.WindowExStyle:X8} | visible={candidate.IsVisible}";
    }

    private async void AppCommandPlayPause_Click(object sender, RoutedEventArgs e)
    {
        await ScheduleExperimentalCommandAsync(AppMediaCommand.PlayPause, "PlayPause");
    }

    private async void AppCommandPlay_Click(object sender, RoutedEventArgs e)
    {
        await ScheduleExperimentalCommandAsync(AppMediaCommand.Play, "Play");
    }

    private async void AppCommandPause_Click(object sender, RoutedEventArgs e)
    {
        await ScheduleExperimentalCommandAsync(AppMediaCommand.Pause, "Pause");
    }

    private async void AppCommandNext_Click(object sender, RoutedEventArgs e)
    {
        await ScheduleExperimentalCommandAsync(AppMediaCommand.NextTrack, "NextTrack");
    }

    private async void AppCommandPrevious_Click(object sender, RoutedEventArgs e)
    {
        await ScheduleExperimentalCommandAsync(AppMediaCommand.PreviousTrack, "PreviousTrack");
    }

    private async void AppCommandStop_Click(object sender, RoutedEventArgs e)
    {
        await ScheduleExperimentalCommandAsync(AppMediaCommand.Stop, "Stop");
    }

    private async Task ScheduleExperimentalCommandAsync(AppMediaCommand command, string commandName)
    {
        if (!int.TryParse(AppCommandDelaySecondsTextBox.Text.Trim(), out var delaySeconds) || delaySeconds < 0)
        {
            SetStatus("App command delay must be a non-negative integer number of seconds.");
            return;
        }

        var targetMode = GetAppCommandTargetMode();
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AppCommandDiagnostics | Scheduled | mechanism={targetMode} | action={commandName} | delaySeconds={delaySeconds}");

        if (delaySeconds > 0)
        {
            await Task.Delay(TimeSpan.FromSeconds(delaySeconds));
        }

        await SendExperimentalCommandCoreAsync(command, commandName, targetMode);
    }

    private string GetAppCommandTargetMode()
    {
        return AppCommandTargetModeComboBox.SelectedIndex switch
        {
            1 => "ShellWindow",
            2 => "SendInputSynthetic",
            _ => "SelectedWindow"
        };
    }

    private async void PostHotKeyMessage_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(AppCommandDelaySecondsTextBox.Text.Trim(), out var delaySeconds) || delaySeconds < 0)
        {
            SetStatus("App command delay must be a non-negative integer number of seconds.");
            return;
        }

        if (delaySeconds > 0)
        {
            await Task.Delay(TimeSpan.FromSeconds(delaySeconds));
        }

        await PostHotKeyMessageCoreAsync();
    }

    private async Task PostHotKeyMessageCoreAsync()
    {
        if (!TryParseHotKeyHwnd(out var targetHwnd))
        {
            SetStatus("Invalid WM_HOTKEY target HWND. Use hex (for example 0x71994).");
            return;
        }

        if (!int.TryParse(HotKeyIdTextBox.Text.Trim(), out var hotKeyId))
        {
            SetStatus("Invalid WM_HOTKEY registration ID.");
            return;
        }

        if (!ushort.TryParse(HotKeyModifiersTextBox.Text.Trim(), out var modifiers))
        {
            SetStatus("Invalid WM_HOTKEY modifier flags.");
            return;
        }

        var vk = GetSelectedHotKeyVirtualKey();
        var wParam = AppCommandDiagnostics.EncodeHotKeyWParam(hotKeyId);
        var lParam = AppCommandDiagnostics.EncodeHotKeyLParam(modifiers, vk);
        UpdateHotKeyPreview();

        var foregroundBefore = GetForegroundWindowSummary();
        var isWindow = RawInputInterop.IsWindow(targetHwnd);
        if (!isWindow)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AppCommandDiagnostics | HotKeyPostSkipped | reason=InvalidWindow | targetHwnd=0x{targetHwnd.ToInt64():X}");
            SetStatus("WM_HOTKEY target HWND is not a valid window.");
            return;
        }

        var processName = ResolveProcessNameForWindow(targetHwnd, out var processId);
        var className = ReadWindowClassName(targetHwnd);
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AppCommandDiagnostics | HotKeyPostStart | targetHwnd=0x{targetHwnd.ToInt64():X} | process={processName}({processId}) | class={className} | wParam=0x{wParam.ToInt64():X} | lParam=0x{lParam.ToInt64():X} | foregroundBefore={foregroundBefore}");

        var result = await Task.Run(() =>
        {
            var posted = RawInputInterop.PostMessage(targetHwnd, (uint)RawInputInterop.WM_HOTKEY, wParam, lParam);
            var error = posted ? 0 : Marshal.GetLastPInvokeError();
            return (posted, error);
        });

        var foregroundAfter = GetForegroundWindowSummary();
        QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | AppCommandDiagnostics | HotKeyPostResult | targetHwnd=0x{targetHwnd.ToInt64():X} | process={processName}({processId}) | class={className} | wParam=0x{wParam.ToInt64():X} | lParam=0x{lParam.ToInt64():X} | postResult={result.posted} | nativeError={result.error} | foregroundAfter={foregroundAfter}");

        SetStatus(result.posted
            ? "WM_HOTKEY message posted (delivery does not confirm playback handling)."
            : $"WM_HOTKEY post failed (Win32 {result.error}).");
    }

    private bool TryParseHotKeyHwnd(out IntPtr hwnd)
    {
        bool isHex = false;
        
        hwnd = IntPtr.Zero;
        var text = HotKeyTargetHwndTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            text = text[2..];
            isHex = true;
        }

        if (!isHex && long.TryParse(text, out var decimalValue) && decimalValue > 0)
        {
            hwnd = new IntPtr(decimalValue);
            return true;
        }

        if (!long.TryParse(text, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var value))
        {
            return false;
        }

        hwnd = new IntPtr(value);
        return hwnd != IntPtr.Zero;
    }

    private static string ResolveProcessNameForWindow(IntPtr window, out int processId)
    {
        RawInputInterop.GetWindowThreadProcessId(window, out var pidValue);
        processId = (int)pidValue;
        return ResolveProcessName(processId);
    }

    private async Task SendExperimentalCommandCoreAsync(AppMediaCommand command, string commandName, string mechanism)
    {
        if (string.Equals(mechanism, "SendInputSynthetic", StringComparison.Ordinal))
        {
            await SendSyntheticMediaKeyAsync(command, commandName);
            return;
        }

        var target = ResolveAppCommandTarget(mechanism);
        if (target is null)
        {
            return;
        }

        await SendWindowAppCommandAsync(command, commandName, mechanism, target.Value);
    }

    private (IntPtr Handle, string ProcessName, int ProcessId, string ClassName)? ResolveAppCommandTarget(string mechanism)
    {
        if (string.Equals(mechanism, "ShellWindow", StringComparison.Ordinal))
        {
            var shellWindow = RawInputInterop.GetShellWindow();
            if (shellWindow == IntPtr.Zero)
            {
                SetStatus("Unable to resolve shell window.");
                return null;
            }

            var shellClass = ReadWindowClassName(shellWindow);
            var shellProcessName = ResolveProcessNameForWindow(shellWindow, out var shellPid);
            return (shellWindow, shellProcessName, shellPid, shellClass);
        }

        if (ApplicationMediaWindowsList.SelectedItem is not AppWindowCandidate candidate)
        {
            SetStatus("Select a target application window first.");
            return null;
        }

        return (candidate.Handle, candidate.ProcessName, candidate.ProcessId, candidate.ClassName);
    }

    private async Task SendWindowAppCommandAsync(AppMediaCommand command, string commandName, string mechanism, (IntPtr Handle, string ProcessName, int ProcessId, string ClassName) target)
    {
        var foregroundBefore = GetForegroundWindowSummary();
        var lParam = AppCommandDiagnostics.EncodeAppCommandLParam(command);
        var timeoutMs = 300u;
        var startTimestamp = Stopwatch.GetTimestamp();

        QueueDispatchDiagnostic(
            $"{DateTimeOffset.Now:O} | AppCommandDiagnostics | DispatchStart | mechanism={mechanism} | targetHwnd=0x{target.Handle.ToInt64():X} | process={target.ProcessName}({target.ProcessId}) | class={target.ClassName} | command={commandName}({(int)command}) | lParam=0x{lParam.ToInt64():X8} | foregroundBefore={foregroundBefore}");

        var result = await Task.Run(() =>
        {
            var timeoutResult = RawInputInterop.SendMessageTimeout(
                target.Handle,
                RawInputInterop.WM_APPCOMMAND,
                target.Handle,
                lParam,
                RawInputInterop.SMTO_ABORTIFHUNG,
                timeoutMs,
                out var messageResult);

            var elapsed = Stopwatch.GetElapsedTime(startTimestamp);
            var returned = timeoutResult != IntPtr.Zero;
            var nativeError = returned ? 0 : Marshal.GetLastPInvokeError();
            var interpreted = AppCommandDiagnostics.InterpretSendResult(returned, nativeError, unchecked((nuint)messageResult.ToInt64()));
            return (interpreted, elapsed, messageResult);
        });

        var foregroundAfter = GetForegroundWindowSummary();
        QueueDispatchDiagnostic(
            $"{DateTimeOffset.Now:O} | AppCommandDiagnostics | DispatchResult | mechanism={mechanism} | targetHwnd=0x{target.Handle.ToInt64():X} | process={target.ProcessName}({target.ProcessId}) | class={target.ClassName} | command={commandName}({(int)command}) | delivered={result.interpreted.Delivered} | state={result.interpreted.State} | sendReturn={result.interpreted.SendMessageTimeoutReturned} | msgResult=0x{result.messageResult.ToInt64():X} | elapsedMs={result.elapsed.TotalMilliseconds:F3} | nativeError={result.interpreted.NativeError} | foregroundAfter={foregroundAfter}");

        SetStatus(result.interpreted.State == AppCommandDeliveryState.Delivered
            ? $"App command {commandName}: message delivered (app handling unknown)"
            : result.interpreted.State == AppCommandDeliveryState.TimedOut
                ? $"App command {commandName}: message timed out"
                : $"App command {commandName}: send failed (Win32 {result.interpreted.NativeError})");
    }

    private async Task SendSyntheticMediaKeyAsync(AppMediaCommand command, string commandName)
    {
        var virtualKey = SyntheticMediaDiagnostics.GetVirtualKeyForCommand(command);
        if (virtualKey == 0)
        {
            SetStatus($"Synthetic SendInput does not support command {commandName}.");
            return;
        }

        var foregroundBefore = GetForegroundWindowSummary();
        var marker = unchecked((nuint)_syntheticMediaMarker.Value);
        var startTimestamp = Stopwatch.GetTimestamp();

        QueueDispatchDiagnostic(
            $"{DateTimeOffset.Now:O} | AppCommandDiagnostics | SyntheticDispatchStart | command={commandName}({(int)command}) | vk=0x{virtualKey:X2} | marker=0x{_syntheticMediaMarker.Value:X} | foregroundBefore={foregroundBefore}");

        var result = await Task.Run(() =>
        {
            var inputs = new[]
            {
                new RawInputInterop.Input
                {
                    Type = RawInputInterop.INPUT_KEYBOARD,
                    Data = new RawInputInterop.InputUnion
                    {
                        Keyboard = new RawInputInterop.KeybdInput
                        {
                            Vk = virtualKey,
                            Scan = 0,
                            Flags = 0,
                            Time = 0,
                            DwExtraInfo = marker
                        }
                    }
                },
                new RawInputInterop.Input
                {
                    Type = RawInputInterop.INPUT_KEYBOARD,
                    Data = new RawInputInterop.InputUnion
                    {
                        Keyboard = new RawInputInterop.KeybdInput
                        {
                            Vk = virtualKey,
                            Scan = 0,
                            Flags = RawInputInterop.KEYEVENTF_KEYUP,
                            Time = 0,
                            DwExtraInfo = marker
                        }
                    }
                }
            };

            var accepted = RawInputInterop.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<RawInputInterop.Input>());
            var elapsed = Stopwatch.GetElapsedTime(startTimestamp);
            var nativeError = accepted == inputs.Length ? 0 : Marshal.GetLastPInvokeError();
            return (accepted, nativeError, elapsed);
        });

        lock (_syntheticMediaKeyWindow)
        {
            _syntheticMediaKeyWindow[virtualKey] = DateTimeOffset.UtcNow;
        }

        var foregroundAfter = GetForegroundWindowSummary();
        QueueDispatchDiagnostic(
            $"{DateTimeOffset.Now:O} | AppCommandDiagnostics | SyntheticDispatchResult | command={commandName}({(int)command}) | vk=0x{virtualKey:X2} | requested=2 | accepted={result.accepted} | nativeError={result.nativeError} | elapsedMs={result.elapsed.TotalMilliseconds:F3} | foregroundAfter={foregroundAfter}");

        SetStatus(result.accepted == 2
            ? $"Synthetic command {commandName}: SendInput accepted 2/2 events"
            : $"Synthetic command {commandName}: SendInput accepted {result.accepted}/2 events (Win32 {result.nativeError})");
    }

    private static string ResolveProcessName(int processId)
    {
        if (processId <= 0)
        {
            return "(unknown)";
        }

        try
        {
            return Process.GetProcessById(processId).ProcessName;
        }
        catch
        {
            return "(unknown)";
        }
    }

    private static string ReadWindowClassName(IntPtr hwnd)
    {
        var classBuffer = new char[256];
        var classLength = RawInputInterop.GetClassName(hwnd, classBuffer, classBuffer.Length);
        return classLength > 0
            ? new string(classBuffer, 0, classLength)
            : "(unknown)";
    }

    private static string ReadWindowTitle(IntPtr hwnd)
    {
        var titleLength = RawInputInterop.GetWindowTextLength(hwnd);
        var titleBuffer = new char[Math.Max(titleLength + 1, 1)];
        _ = RawInputInterop.GetWindowText(hwnd, titleBuffer, titleBuffer.Length);
        return new string(titleBuffer).TrimEnd('\0');
    }

    private async Task SendAppCommandAsync(AppMediaCommand command, string commandName)
    {
        if (ApplicationMediaWindowsList.SelectedItem is not AppWindowCandidate candidate)
        {
            SetStatus("Select a target application window first.");
            return;
        }

        var foregroundBefore = GetForegroundWindowSummary();
        var lParam = AppCommandDiagnostics.EncodeAppCommandLParam(command);
        var timeoutMs = 300u;
        var startTimestamp = Stopwatch.GetTimestamp();

        QueueDispatchDiagnostic(
            $"{DateTimeOffset.Now:O} | AppCommandDiagnostics | DispatchStart | targetHwnd=0x{candidate.Handle.ToInt64():X} | process={candidate.ProcessName}({candidate.ProcessId}) | class={candidate.ClassName} | command={commandName}({(int)command}) | lParam=0x{lParam.ToInt64():X8} | foregroundBefore={foregroundBefore}");

        var result = await Task.Run(() =>
        {
            var timeoutResult = RawInputInterop.SendMessageTimeout(
                candidate.Handle,
                RawInputInterop.WM_APPCOMMAND,
                candidate.Handle,
                lParam,
                RawInputInterop.SMTO_ABORTIFHUNG,
                timeoutMs,
                out var messageResult);

            var elapsed = Stopwatch.GetElapsedTime(startTimestamp);
            var returned = timeoutResult != IntPtr.Zero;
            var nativeError = returned ? 0 : Marshal.GetLastPInvokeError();
            var interpreted = AppCommandDiagnostics.InterpretSendResult(returned, nativeError, unchecked((nuint)messageResult.ToInt64()));
            return (interpreted, elapsed, messageResult);
        });

        var foregroundAfter = GetForegroundWindowSummary();
        QueueDispatchDiagnostic(
            $"{DateTimeOffset.Now:O} | AppCommandDiagnostics | DispatchResult | targetHwnd=0x{candidate.Handle.ToInt64():X} | process={candidate.ProcessName}({candidate.ProcessId}) | class={candidate.ClassName} | command={commandName}({(int)command}) | delivered={result.interpreted.Delivered} | state={result.interpreted.State} | sendReturn={result.interpreted.SendMessageTimeoutReturned} | msgResult=0x{result.messageResult.ToInt64():X} | elapsedMs={result.elapsed.TotalMilliseconds:F3} | nativeError={result.interpreted.NativeError} | foregroundAfter={foregroundAfter}");

        var summary = result.interpreted.State switch
        {
            AppCommandDeliveryState.Delivered => "message delivered to target window (application handling unknown)",
            AppCommandDeliveryState.TimedOut => "message delivery timed out",
            _ => $"message delivery failed (Win32 {result.interpreted.NativeError})"
        };

        SetStatus($"App command {commandName}: {summary}");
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
        while (_pendingDisplayEntries.TryDequeue(out _))
        {
        }

        _diagnosticEventSequence = 0;
        _lastRenderedDiagnosticSequence = 0;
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

    private void CopySelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = DiagnosticList.SelectedItems.Cast<object>()
            .Select(item => item?.ToString() ?? string.Empty)
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .ToArray();
        if (selected.Length == 0)
        {
            SetStatus("No diagnostic entries selected");
            return;
        }

        Clipboard.SetText(string.Join(Environment.NewLine, selected));
        SetStatus($"Copied {selected.Length} selected diagnostic entr{(selected.Length == 1 ? "y" : "ies")}");
    }

    private void CopyRetained_Click(object sender, RoutedEventArgs e)
    {
        var retained = _boundedLog.Entries.ToArray();
        if (retained.Length == 0)
        {
            SetStatus("No retained diagnostic entries to copy");
            return;
        }

        Clipboard.SetText(string.Join(Environment.NewLine, retained));
        SetStatus($"Copied {retained.Length} retained diagnostic entr{(retained.Length == 1 ? "y" : "ies")}");
    }

    private void SaveRetained_Click(object sender, RoutedEventArgs e)
    {
        var retained = _boundedLog.Entries.ToArray();
        if (retained.Length == 0)
        {
            SetStatus("No retained diagnostic entries to save");
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Save retained diagnostics",
            Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*",
            FileName = $"LocalMediaController-Diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
            AddExtension = true,
            DefaultExt = "txt"
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        File.WriteAllText(dialog.FileName, string.Join(Environment.NewLine, retained));
        SetStatus($"Saved {retained.Length} retained diagnostic entries to {dialog.FileName}");
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        PersistShortcutMappingsSetting();
        PersistRequireFullScreenSetting();
        PersistShortcutCaptureSetting();
        PersistPeriodicEligibilitySetting();
        PersistPeriodicEligibilityLoggingSetting();
        _periodicEligibilityController.Stop();
        StopNativeEligibilityReevaluation();
        _pendingNativeEligibilityReevaluationSource = null;

        if (_keyboardHookReinstallTimer is not null)
        {
            _keyboardHookReinstallTimer.Stop();
            _keyboardHookReinstallTimer.Tick -= KeyboardHookReinstallTimer_Tick;
            _keyboardHookReinstallTimer = null;
        }

        StopAutomaticHookManagement("WindowClosing");

        _batchTimer.Stop();
        _localMediaSessionDiagnostics.SessionsChanged -= LocalMediaSessionDiagnostics_SessionsChanged;
        if (_gsmtcPlaybackBackend is IDisposable disposableGsmtcBackend)
        {
            disposableGsmtcBackend.Dispose();
        }
        _overlayPresenter.Dispose();
        _dispatchWorker.Dispose();
        _shortcutCommandDispatcher.Dispose();
        _directHidDiagnostics.Dispose();
        _keyboardHookDiagnostics.Dispose();
        _keyboardHookDiagnostics.ShortcutCaptureSnapshotChanged -= HandleShortcutCaptureSnapshotChanged;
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

        _diagnosticEventSequence++;
        var severity = line.Contains("error=", StringComparison.OrdinalIgnoreCase) ||
                       line.Contains("failed", StringComparison.OrdinalIgnoreCase)
            ? "Error"
            : line.Contains("warning", StringComparison.OrdinalIgnoreCase) ||
              line.Contains("skipped", StringComparison.OrdinalIgnoreCase) ||
              line.Contains("deferred", StringComparison.OrdinalIgnoreCase)
                ? "Warning"
                : "Info";

        var source = ExtractDiagnosticSource(line);
        var foreground = GetFieldValue(line, "Foreground=") ?? "(n/a)";
        var generation = GetFieldValue(line, "generation=") ?? "(n/a)";
        var requestId = GetFieldValue(line, "requestId=") ?? "(n/a)";
        var eventName = GetFieldValue(line, "stage=") ?? "(none)";
        var normalizedLine =
            $"{line} | severity={severity} | source={source} | event={eventName} | foregroundContext={foreground} | hookGeneration={generation} | correlationId={requestId}";

        _boundedLog.Add(normalizedLine);

        if (!applyFilter || ShouldDisplayDiagnosticEntry(normalizedLine))
        {
            _pendingDisplayEntries.Enqueue(normalizedLine);
        }

        if (!_pauseDiagnosticDisplay && _diagnosticEventSequence - _lastRenderedDiagnosticSequence > 300)
        {
            RefreshDiagnosticDisplayFromRetained();
        }
    }

    private static string ExtractDiagnosticSource(string line)
    {
        var firstPipe = line.IndexOf('|');
        if (firstPipe < 0)
        {
            return "Unknown";
        }

        var secondPipe = line.IndexOf('|', firstPipe + 1);
        if (secondPipe < 0)
        {
            return "Unknown";
        }

        var source = line[(firstPipe + 1)..secondPipe].Trim();
        return DiagnosticSourceClassifier.Normalize(source);
    }

    private static string? GetFieldValue(string line, string token)
    {
        var start = line.IndexOf(token, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            return null;
        }

        start += token.Length;
        var end = line.IndexOf(" | ", start, StringComparison.OrdinalIgnoreCase);
        if (end < 0)
        {
            end = line.Length;
        }

        return line[start..end].Trim();
    }

    private void LoadUserSettings()
    {
        try
        {
            var settingsPath = ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath;
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=ConfigLoadStarted | settingsPath={settingsPath}");
            RequireFullScreenRdpCheckBox.IsChecked = Properties.Settings.Default.RequireFullScreenRdpWindow;
            CaptureWindowsKeyShortcutsOptionCheckBox.IsChecked = Properties.Settings.Default.CaptureWindowsKeyShortcuts;
            EnablePeriodicEligibilityEvaluationCheckBox.IsChecked = Properties.Settings.Default.EnablePeriodicEligibilityEvaluation;
            LogPeriodicEligibilityEvaluationsCheckBox.IsChecked = Properties.Settings.Default.LogPeriodicEligibilityEvaluations;
            _logPeriodicEligibilityEvaluationsEnabled = LogPeriodicEligibilityEvaluationsCheckBox.IsChecked == true;

            _shortcutMappingRows.Clear();
            var loadedRows = ShortcutMappingPersistence.Deserialize(Properties.Settings.Default.ShortcutCommandMappings);
            foreach (var row in loadedRows)
            {
                _shortcutMappingRows.Add(new ShortcutMappingRow
                {
                    ShortcutText = row.ShortcutText,
                    CommandText = row.CommandText
                });
            }

            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=ConfigLoaded | loadedCount={loadedRows.Count}");
        }
        catch (ConfigurationErrorsException exception)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | Settings | stage=LoadFailed | key=RequireFullScreenRdpWindow | error={exception.Message}");
            RequireFullScreenRdpCheckBox.IsChecked = true;
            CaptureWindowsKeyShortcutsOptionCheckBox.IsChecked = false;
            EnablePeriodicEligibilityEvaluationCheckBox.IsChecked = false;
            LogPeriodicEligibilityEvaluationsCheckBox.IsChecked = false;
            _logPeriodicEligibilityEvaluationsEnabled = false;
            _shortcutMappingRows.Clear();
        }
    }

    private void PersistShortcutMappingsSetting()
    {
        try
        {
            CommitShortcutMappingEditsForPersistence();
            var serialized = ShortcutMappingPersistence.Serialize(_shortcutMappingRows.Select((row, index) => new ShortcutMappingDraft(index, row.ShortcutText, row.CommandText)));
            var settingsPath = ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath;
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=SettingsSaveAttempted | settingsPath={settingsPath} | rowCount={_shortcutMappingRows.Count}");
            Properties.Settings.Default.ShortcutCommandMappings = serialized;
            Properties.Settings.Default.Save();
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=SettingsSaveSucceeded | persistedCount={_shortcutMappingRows.Count}");
        }
        catch (ConfigurationErrorsException exception)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=SettingsSaveFailed | key=ShortcutCommandMappings | error={exception.Message}");
        }
    }

    private void CommitShortcutMappingEditsForPersistence()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(CommitShortcutMappingEditsForPersistence);
            return;
        }

        if (ShortcutMappingsDataGrid is null)
        {
            return;
        }

        _ = ShortcutMappingsDataGrid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Cell, true);
        _ = ShortcutMappingsDataGrid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Row, true);
    }

    private void PersistRequireFullScreenSetting()
    {
        try
        {
            Properties.Settings.Default.RequireFullScreenRdpWindow = RequireFullScreenRdpCheckBox.IsChecked != false;
            Properties.Settings.Default.Save();
        }
        catch (ConfigurationErrorsException exception)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | Settings | stage=SaveFailed | key=RequireFullScreenRdpWindow | error={exception.Message}");
        }
    }

    private void PersistPeriodicEligibilityLoggingSetting()
    {
        try
        {
            Properties.Settings.Default.LogPeriodicEligibilityEvaluations = LogPeriodicEligibilityEvaluationsCheckBox.IsChecked == true;
            Properties.Settings.Default.Save();
        }
        catch (ConfigurationErrorsException exception)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | Settings | stage=SaveFailed | key=LogPeriodicEligibilityEvaluations | error={exception.Message}");
        }
    }

    private void PersistShortcutCaptureSetting()
    {
        try
        {
            Properties.Settings.Default.CaptureWindowsKeyShortcuts = CaptureWindowsKeyShortcutsOptionCheckBox.IsChecked == true;
            Properties.Settings.Default.Save();
        }
        catch (ConfigurationErrorsException exception)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | Settings | stage=SaveFailed | key=CaptureWindowsKeyShortcuts | error={exception.Message}");
        }
    }

    private void PersistPeriodicEligibilitySetting()
    {
        try
        {
            Properties.Settings.Default.EnablePeriodicEligibilityEvaluation = EnablePeriodicEligibilityEvaluationCheckBox.IsChecked == true;
            Properties.Settings.Default.Save();
        }
        catch (ConfigurationErrorsException exception)
        {
            QueueDispatchDiagnostic($"{DateTimeOffset.Now:O} | Settings | stage=SaveFailed | key=EnablePeriodicEligibilityEvaluation | error={exception.Message}");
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
