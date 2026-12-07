using System.ComponentModel;
using HidSharp;
using HidSharp.Reports;
using HidSharp.Reports.Input;

namespace LocalMediaController;

internal sealed class DirectHidDiagnostics : IDisposable
{
    private readonly Action<string> _status;
    private readonly Action<DirectHidDiagnosticEvent> _diagnostic;
    private CancellationTokenSource? _readCancellation;
    private Task? _readTask;
    private HidStream? _stream;
    private HidConsumerDeviceInfo? _selectedDevice;

    public DirectHidDiagnostics(Action<string> status, Action<DirectHidDiagnosticEvent> diagnostic)
    {
        _status = status;
        _diagnostic = diagnostic;
    }

    public IReadOnlyList<HidConsumerDeviceInfo> Devices { get; private set; } = Array.Empty<HidConsumerDeviceInfo>();

    public bool IsReading => _readTask is { IsCompleted: false };

    public void RefreshDevices()
    {
        var devices = new List<HidConsumerDeviceInfo>();
        foreach (var hidDevice in DeviceList.Local.GetHidDevices())
        {
            if (!TryIsConsumerControl(hidDevice, out var reason))
            {
                continue;
            }

            var displayName = hidDevice.GetFriendlyName();
            if (string.IsNullOrWhiteSpace(displayName))
            {
                displayName = hidDevice.DevicePath;
            }

            devices.Add(new HidConsumerDeviceInfo(
                hidDevice.DevicePath,
                displayName,
                hidDevice.VendorID,
                hidDevice.ProductID,
                hidDevice.GetMaxInputReportLength(),
                reason));
        }

        Devices = devices;
        _status($"DirectHid enumerated {Devices.Count} consumer-control device(s)");
    }

    public void StartReading(string devicePath)
    {
        StopReading();

        var match = Devices.FirstOrDefault(device => string.Equals(device.DevicePath, devicePath, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw new InvalidOperationException("Selected DirectHid device was not found in the latest enumeration.");
        }

        _selectedDevice = match;

        var hidDevice = DeviceList.Local.GetHidDevices()
            .FirstOrDefault(device => string.Equals(device.DevicePath, devicePath, StringComparison.OrdinalIgnoreCase));
        if (hidDevice is null)
        {
            throw new InvalidOperationException("Selected DirectHid device is no longer available.");
        }

        try
        {
            _stream = hidDevice.Open();
            _stream.ReadTimeout = 250;
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new Win32Exception(5, $"DirectHid open denied for {hidDevice.DevicePath}: {exception.Message}");
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException($"DirectHid failed to open {hidDevice.DevicePath}: {exception.Message}", exception);
        }

        var descriptor = hidDevice.GetReportDescriptor();
        var parsers = CreateParsers(descriptor);

        _readCancellation = new CancellationTokenSource();
        _readTask = Task.Run(() => ReadLoop(_stream, match, parsers, _readCancellation.Token));
        _status($"DirectHid reading started for {match.DisplayName}");
    }

    public void StopReading()
    {
        _readCancellation?.Cancel();

        try
        {
            _stream?.Dispose();
        }
        catch
        {
        }

        try
        {
            _readTask?.Wait(TimeSpan.FromSeconds(1));
        }
        catch
        {
        }

        _stream = null;
        _readTask = null;
        _readCancellation?.Dispose();
        _readCancellation = null;

        if (_selectedDevice is not null)
        {
            _status($"DirectHid reading stopped for {_selectedDevice.DisplayName}");
        }

        _selectedDevice = null;
    }

    private void ReadLoop(HidStream stream, HidConsumerDeviceInfo device, List<InputParserContext> parsers, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var report = stream.Read();
                if (report.Length == 0)
                {
                    continue;
                }

                var usages = DecodeUsages(report, parsers);
                _diagnostic(new DirectHidDiagnosticEvent(
                    DateTimeOffset.Now,
                    device,
                    report,
                    usages));
            }
            catch (TimeoutException)
            {
            }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _status($"DirectHid read error for {device.DisplayName}: {exception.Message}");
                break;
            }
        }
    }

    private static List<InputParserContext> CreateParsers(ReportDescriptor descriptor)
    {
        var parsers = new List<InputParserContext>();
        foreach (var deviceItem in descriptor.DeviceItems)
        {
            var parser = deviceItem.CreateDeviceItemInputParser();
            foreach (var inputReport in deviceItem.InputReports)
            {
                parsers.Add(new InputParserContext(parser, inputReport));
            }
        }

        return parsers;
    }

    private static List<HidUsage> DecodeUsages(byte[] reportBytes, List<InputParserContext> parsers)
    {
        var usages = new List<HidUsage>();
        foreach (var parserContext in parsers)
        {
            if (!parserContext.Parser.TryParseReport(reportBytes, 0, parserContext.Report))
            {
                continue;
            }

            while (true)
            {
                var changedIndex = parserContext.Parser.GetNextChangedIndex();
                if (changedIndex < 0)
                {
                    break;
                }

                var value = parserContext.Parser.GetValue(changedIndex);
                foreach (var encodedUsage in value.Usages)
                {
                    var usagePage = (ushort)((encodedUsage >> 16) & 0xFFFF);
                    var usage = (ushort)(encodedUsage & 0xFFFF);
                    usages.Add(new HidUsage(usagePage, usage, value.GetLogicalValue()));
                }
            }
        }

        return usages;
    }

    private static bool TryIsConsumerControl(HidDevice device, out string reason)
    {
        try
        {
            var descriptor = device.GetReportDescriptor();
            foreach (var deviceItem in descriptor.DeviceItems)
            {
                foreach (var encodedUsage in deviceItem.Usages.GetAllValues())
                {
                    var usagePage = (ushort)((encodedUsage >> 16) & 0xFFFF);
                    var usage = (ushort)(encodedUsage & 0xFFFF);
                    if (usagePage == 0x000C && usage == 0x0001)
                    {
                        reason = "UsagePage=0x000C Usage=0x0001";
                        return true;
                    }
                }
            }

            reason = "Descriptor does not expose consumer-control collection";
            return false;
        }
        catch (Exception exception)
        {
            reason = $"Descriptor parse failed: {exception.Message}";
            return false;
        }
    }

    public void Dispose()
    {
        StopReading();
    }

    private sealed record InputParserContext(DeviceItemInputParser Parser, Report Report);

    internal sealed record HidConsumerDeviceInfo(
        string DevicePath,
        string DisplayName,
        int VendorId,
        int ProductId,
        int MaxInputReportLength,
        string MatchReason);

    internal sealed record HidUsage(ushort UsagePage, ushort Usage, int LogicalValue);

    internal sealed record DirectHidDiagnosticEvent(
        DateTimeOffset Timestamp,
        HidConsumerDeviceInfo Device,
        byte[] Report,
        IReadOnlyList<HidUsage> Usages);
}
