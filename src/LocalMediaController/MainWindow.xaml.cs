using System.ComponentModel;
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

    public MainWindow()
    {
        InitializeComponent();
        _batchTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _batchTimer.Tick += BatchTimer_Tick;
        _batchTimer.Start();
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

            var manager = new RawInputManager(SetStatus, AddDiagnostic);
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

    private void AddDiagnostic(RawInputManager.RawInputDiagnostic diagnostic)
    {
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

        var line =
            $"{diagnostic.Timestamp:O} | {diagnostic.Delivery} | {diagnostic.Device.Type} " +
            $"HDevice=0x{diagnostic.Device.DeviceHandle.ToInt64():X} | {diagnostic.Device.VendorId} {diagnostic.Device.ProductId} " +
            $"| {diagnostic.Kind} | {diagnostic.State} | {diagnostic.Details} | HEX={diagnostic.ReportHex}";
        _boundedLog.Add(line);
        _pendingEntries.Enqueue(line);
    }

    private void BatchTimer_Tick(object? sender, EventArgs e)
    {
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
        _batchTimer.Stop();
        _rawInputManager?.Dispose();
    }
}
