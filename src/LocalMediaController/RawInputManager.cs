using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using LocalMediaController.Core;

namespace LocalMediaController;

internal sealed class RawInputManager : IDisposable
{
    private const ushort GenericDesktopUsagePage = 0x0001;
    private const ushort KeyboardUsage = 0x0006;
    private const ushort ConsumerUsagePage = 0x000C;
    private const ushort ConsumerControlUsage = 0x0001;
    private readonly Action<string> _status;
    private readonly Action<RawInputDiagnostic> _diagnostic;
    private readonly Action<MediaActionRequest>? _actionRequest;
    private HwndSource? _source;
    private bool _registered;

    public RawInputManager(Action<string> status, Action<RawInputDiagnostic> diagnostic, Action<MediaActionRequest>? actionRequest = null)
    {
        _status = status;
        _diagnostic = diagnostic;
        _actionRequest = actionRequest;
    }

    public IReadOnlyList<DeviceSummary> Devices { get; private set; } = Array.Empty<DeviceSummary>();

    public void Attach(HwndSource source)
    {
        _source = source;
        _source.AddHook(Hook);
    }

    public void Register(IntPtr window)
    {
        if (window == IntPtr.Zero)
        {
            throw new InvalidOperationException("Raw Input registration requires a nonzero HWND.");
        }

        if (_source is null || _source.Handle == IntPtr.Zero)
        {
            throw new InvalidOperationException("Raw Input registration requires an initialized HwndSource handle.");
        }

        var deviceSize = Marshal.SizeOf<RawInputInterop.RawInputDevice>();
        if (IntPtr.Size == 8 && deviceSize != 16)
        {
            throw new InvalidOperationException($"RAWINPUTDEVICE size mismatch on x64. Expected 16 bytes, got {deviceSize}.");
        }

        _status($"RAWINPUTDEVICE size check: {deviceSize} bytes (IntPtr.Size={IntPtr.Size})");

        var flags = RawInputInterop.RIDEV_INPUTSINK | RawInputInterop.RIDEV_DEVNOTIFY;
        var cbSize = checked((uint)deviceSize);

        RegisterSingleDevice(GenericDesktopUsagePage, KeyboardUsage, flags, window, cbSize);
        RegisterSingleDevice(ConsumerUsagePage, ConsumerControlUsage, flags, window, cbSize);

        _registered = true;

        RefreshDevices();
        _status("Registered keyboard (0x01/0x06) and consumer control (0x0C/0x01); RIDEV_INPUTSINK + RIDEV_DEVNOTIFY");
    }

    private void RegisterSingleDevice(ushort usagePage, ushort usage, uint flags, IntPtr window, uint cbSize)
    {
        var device = new RawInputInterop.RawInputDevice
        {
            UsagePage = usagePage,
            Usage = usage,
            Flags = flags,
            Window = window
        };

        var success = RawInputInterop.RegisterRawInputDevices([device], 1, cbSize);
        var error = success ? 0 : Marshal.GetLastPInvokeError();
        _status(
            $"RegisterRawInputDevices(usagePage=0x{usagePage:X4}, usage=0x{usage:X4}, flags=0x{flags:X8}, hwnd=0x{window.ToInt64():X}, cbSize={cbSize}) => success={success}, win32={error}");

        if (!success)
        {
            throw new Win32Exception(error, $"RegisterRawInputDevices failed for usagePage=0x{usagePage:X4}, usage=0x{usage:X4} with Win32 error {error}");
        }
    }

    public void RefreshDevices()
    {
        uint count = 0;
        var size = (uint)Marshal.SizeOf<RawInputInterop.RawInputDeviceList>();
        if (RawInputInterop.GetRawInputDeviceList(IntPtr.Zero, ref count, size) == unchecked((uint)-1))
        {
            ThrowPInvoke("GetRawInputDeviceList");
            return;
        }

        if (count == 0)
        {
            Devices = Array.Empty<DeviceSummary>();
            return;
        }

        var listSize = checked((int)(count * size));
        var pointer = Marshal.AllocHGlobal(listSize);
        try
        {
            var result = RawInputInterop.GetRawInputDeviceList(pointer, ref count, size);
            if (result == unchecked((uint)-1))
            {
                ThrowPInvoke("GetRawInputDeviceList");
                return;
            }

            var summaries = new List<DeviceSummary>((int)count);
            for (var index = 0; index < count; index++)
            {
                var item = Marshal.PtrToStructure<RawInputInterop.RawInputDeviceList>(pointer + index * checked((int)size));
                summaries.Add(ReadDevice(item));
            }

            Devices = summaries;
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }

        _status($"Enumerated {Devices.Count} Raw Input devices");
    }

    private DeviceSummary ReadDevice(RawInputInterop.RawInputDeviceList item)
    {
        var path = GetDevicePath(item.Device);
        var typeName = item.Type switch
        {
            RawInputInterop.RIM_TYPEMOUSE => "Mouse",
            RawInputInterop.RIM_TYPEKEYBOARD => "Keyboard",
            RawInputInterop.RIM_TYPEHID => "HID",
            _ => $"Unknown ({item.Type})"
        };

        var vendorId = "";
        var productId = "";
        uint infoSize = 0;
        RawInputInterop.GetRawInputDeviceInfo(item.Device, RawInputInterop.RIDI_DEVICE_INFO, IntPtr.Zero, ref infoSize);
        if (infoSize > 0)
        {
            var infoPointer = Marshal.AllocHGlobal((int)infoSize);
            try
            {
                var written = RawInputInterop.GetRawInputDeviceInfo(item.Device, RawInputInterop.RIDI_DEVICE_INFO, infoPointer, ref infoSize);
                if (written != unchecked((uint)-1) && infoSize >= 12)
                {
                    var vendor = Marshal.ReadInt32(infoPointer, 8);
                    var product = Marshal.ReadInt32(infoPointer, 12);
                    if (item.Type == RawInputInterop.RIM_TYPEHID)
                    {
                        vendorId = $"VID_{vendor & 0xFFFF:x4}";
                        productId = $"PID_{product & 0xFFFF:x4}";
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(infoPointer);
            }
        }

        return new DeviceSummary(item.Device, path, typeName, vendorId, productId);
    }

    private static string GetDevicePath(IntPtr device)
    {
        uint size = 0;
        RawInputInterop.GetRawInputDeviceInfo(device, RawInputInterop.RIDI_DEVICE_NAME, IntPtr.Zero, ref size);
        if (size == 0)
        {
            return "(unavailable)";
        }

        // RIDI_DEVICE_NAME reports a UTF-16 character count, not a byte count.
        // Allocate enough bytes for all UTF-16 chars to avoid native buffer overrun.
        var bufferBytes = checked((int)size * sizeof(char));
        var pointer = Marshal.AllocHGlobal(bufferBytes);
        try
        {
            var result = RawInputInterop.GetRawInputDeviceInfo(device, RawInputInterop.RIDI_DEVICE_NAME, pointer, ref size);
            if (result == unchecked((uint)-1))
            {
                return "(name unavailable)";
            }

            var charCount = size > 0 ? checked((int)size - 1) : 0;
            return charCount > 0
                ? (Marshal.PtrToStringUni(pointer, charCount) ?? "(unavailable)")
                : "(unavailable)";
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }
    }

    private IntPtr Hook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == RawInputInterop.WM_INPUT)
        {
            handled = false;
            ProcessInput(wParam, lParam);
        }
        else if (message == RawInputInterop.WM_INPUT_DEVICE_CHANGE)
        {
            handled = false;
            var change = wParam.ToInt32();
            if (change == RawInputInterop.GIDC_ARRIVAL || change == RawInputInterop.GIDC_REMOVAL)
            {
                RefreshDevices();
                _status(change == RawInputInterop.GIDC_ARRIVAL ? "Raw Input device arrived" : "Raw Input device removed");
            }
        }

        return IntPtr.Zero;
    }

    private void ProcessInput(IntPtr wParam, IntPtr rawInputPointer)
    {
        uint size = 0;
        var headerSize = (uint)(IntPtr.Size == 8 ? 24 : 16);
        var result = RawInputInterop.GetRawInputData(rawInputPointer, RawInputInterop.RID_INPUT, IntPtr.Zero, ref size, headerSize);
        if (result == unchecked((uint)-1) || size == 0)
        {
            ThrowPInvoke("GetRawInputData size");
            return;
        }

        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            var read = RawInputInterop.GetRawInputData(rawInputPointer, RawInputInterop.RID_INPUT, buffer, ref size, headerSize);
            if (read == unchecked((uint)-1) || read != size)
            {
                ThrowPInvoke("GetRawInputData");
                return;
            }

            var type = (uint)Marshal.ReadInt32(buffer, 0);
            var headerSizeInData = IntPtr.Size == 8 ? 24 : 16;
            var deviceOffset = IntPtr.Size == 8 ? 8 : 4;
            var deviceHandle = Marshal.ReadIntPtr(buffer, deviceOffset);
            var device = FindDevice(deviceHandle);

            var delivery = wParam.ToInt32() == 0 ? "RIM_INPUT" : "RIM_INPUTSINK";

            if (type == RawInputInterop.RIM_TYPEKEYBOARD)
            {
                DecodeKeyboard(buffer, headerSizeInData, size, device, delivery);
            }
            else if (type == RawInputInterop.RIM_TYPEHID)
            {
                DecodeHid(buffer, headerSizeInData, size, device, delivery);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private void DecodeKeyboard(IntPtr buffer, int headerSize, uint rawSize, DeviceSummary device, string delivery)
    {
        if ((ulong)rawSize < (ulong)(headerSize + 16))
        {
            _diagnostic(new RawInputDiagnostic(DateTimeOffset.Now, delivery, device, "Keyboard", "Truncated RAWKEYBOARD", "Unknown", "(truncated)"));
            return;
        }

        var offset = headerSize;
        var virtualKey = (ushort)Marshal.ReadInt16(buffer, offset + 6);
        var flags = (ushort)Marshal.ReadInt16(buffer, offset + 2);
        var scanCode = (ushort)Marshal.ReadInt16(buffer, offset);
        var message = (uint)Marshal.ReadInt32(buffer, offset + 8);
        var isBreak = (flags & 1) != 0;
        var pressRelease = isBreak ? "Release" : "Press";
        var e0 = (flags & 2) != 0;
        var e1 = (flags & 4) != 0;

        var candidate = KeyboardVirtualKeyMapper.TryMap(virtualKey, out var action)
            ? $"Candidate={action}"
            : "Ordinary/unknown";
        var details = $"VK=0x{virtualKey:X2}; scan=0x{scanCode:X2}; flags=0x{flags:X4}; message=0x{message:X8}; E0={e0}; E1={e1}; {candidate}";

        _diagnostic(new RawInputDiagnostic(DateTimeOffset.Now, delivery, device, "Keyboard", details, pressRelease, "(keyboard, no HID report)"));
    }

    private void DecodeHid(IntPtr buffer, int headerSize, uint rawSize, DeviceSummary device, string delivery)
    {
        if ((ulong)rawSize < (ulong)(headerSize + 8))
        {
            _diagnostic(new RawInputDiagnostic(DateTimeOffset.Now, delivery, device, "HID", "Truncated RAWHID", "Unknown", "(truncated)"));
            return;
        }

        var reportSize = (uint)Marshal.ReadInt32(buffer, headerSize);
        var reportCount = (uint)Marshal.ReadInt32(buffer, headerSize + 4);
        var reportOffset = headerSize + 8;
        var available = checked((int)rawSize);
        var raw = new byte[available];
        Marshal.Copy(buffer, raw, 0, available);

        if (!RawHidReportSpan.TryGetReports(raw, reportOffset, available, reportSize, reportCount, out var reports))
        {
            _diagnostic(new RawInputDiagnostic(DateTimeOffset.Now, delivery, device, "HID", $"Invalid RAWHID bounds: dwSizeHid={reportSize}; dwCount={reportCount}", "Unknown", Convert.ToHexString(raw)));
            return;
        }

        foreach (var report in reports)
        {
            var reportBytes = raw.AsSpan(report.Offset, report.Length).ToArray();
            var decode = DecodeHidUsages(device, reportBytes);
            var hex = Convert.ToHexString(reportBytes);
            if (decode.Usages.Count == 0)
            {
                _diagnostic(new RawInputDiagnostic(
                    DateTimeOffset.Now,
                    delivery,
                    device,
                    "HID",
                    $"ReportSize={reportSize}; ReportCount={reportCount}; ReportId=0x{reportBytes[0]:X2}; decoded usage unavailable; {decode.Diagnostics}",
                    "Unknown",
                    hex));
            }
            else
            {
                foreach (var usage in decode.Usages)
                {
                    var isRelease = usage.IsRelease || usage.Usage == 0;
                    var hasMappedAction = ConsumerUsageMapper.TryMap(usage.Page, usage.Usage, out var action);
                    var candidate = isRelease
                        ? "No active usage"
                        : hasMappedAction
                            ? $"Candidate={action}"
                            : "Unknown usage";

                    _diagnostic(new RawInputDiagnostic(
                        DateTimeOffset.Now,
                        delivery,
                        device,
                        "Consumer/HID",
                        $"UsagePage=0x{usage.Page:X4}; Usage=0x{usage.Usage:X4}; {candidate}; ReportSize={reportSize}; {decode.Diagnostics}",
                        isRelease ? "Release" : "Press",
                        hex));

                    if (_actionRequest is not null && hasMappedAction)
                    {
                        var foregroundWindow = RawInputInterop.GetForegroundWindow();
                        _actionRequest(new MediaActionRequest(
                            action,
                            isRelease,
                            MediaCommandSource.RawInput,
                            $"raw:{device.DeviceHandle.ToInt64():X}:{usage.Page:X4}:{usage.Usage:X4}:{hex}",
                            DateTimeOffset.Now,
                            foregroundWindow));
                    }
                }
            }
        }
    }

    private HidDecodeResult DecodeHidUsages(DeviceSummary device, byte[] report)
    {
        var usages = new List<HidUsage>();
        uint preparsedSize = 0;
        var sizeResult = RawInputInterop.GetRawInputDeviceInfo(device.DeviceHandle, RawInputInterop.RIDI_PREPARSEDDATA, IntPtr.Zero, ref preparsedSize);
        if (sizeResult == unchecked((uint)-1))
        {
            var error = Marshal.GetLastPInvokeError();
            return new HidDecodeResult(usages, $"RIDI_PREPARSEDDATA size query failed: win32=0x{error:X8}");
        }

        if (preparsedSize == 0)
        {
            return new HidDecodeResult(usages, "RIDI_PREPARSEDDATA size query returned 0");
        }

        var preparsed = Marshal.AllocHGlobal((int)preparsedSize);
        try
        {
            var readResult = RawInputInterop.GetRawInputDeviceInfo(device.DeviceHandle, RawInputInterop.RIDI_PREPARSEDDATA, preparsed, ref preparsedSize);
            if (readResult == unchecked((uint)-1))
            {
                var error = Marshal.GetLastPInvokeError();
                return new HidDecodeResult(usages, $"RIDI_PREPARSEDDATA read failed: win32=0x{error:X8}");
            }

            var capsStatus = RawInputInterop.HidP_GetCaps(preparsed, out var caps);
            if (!IsHidpSuccess(capsStatus))
            {
                return new HidDecodeResult(usages, $"HidP_GetCaps failed: status=0x{capsStatus:X8}");
            }

            var buttonCapsLength = (ushort)Math.Max(1, (int)caps.NumberInputButtonCaps);
            var buttonCaps = new RawInputInterop.HidpButtonCaps[buttonCapsLength];
            var buttonStatus = RawInputInterop.HidP_GetButtonCaps(RawInputInterop.HidpReportType.Input, buttonCaps, ref buttonCapsLength, preparsed);

            var valueCapsLength = (ushort)Math.Max(1, (int)caps.NumberInputValueCaps);
            var valueCaps = new RawInputInterop.HidpValueCaps[valueCapsLength];
            var valueStatus = RawInputInterop.HidP_GetValueCaps(RawInputInterop.HidpReportType.Input, valueCaps, ref valueCapsLength, preparsed);

            var estimatedUsageCapacity = EstimateUsageCapacity(buttonCaps, buttonCapsLength);
            if (estimatedUsageCapacity <= 0)
            {
                estimatedUsageCapacity = Math.Max(16, (int)caps.NumberInputDataIndices);
            }

            var diagnostics =
                $"Caps(UsagePage=0x{caps.UsagePage:X4}, Usage=0x{caps.Usage:X4}, InputLen={caps.InputReportByteLength}, BtnCaps={caps.NumberInputButtonCaps}, ValCaps={caps.NumberInputValueCaps}); " +
                $"ButtonCapsStatus=0x{buttonStatus:X8}; ValueCapsStatus=0x{valueStatus:X8}; ReportLength={report.Length}";

            if (!TryGetUsagesForPage(preparsed, report, 0x000C, estimatedUsageCapacity, out var usagePageStatus, out var pageUsages))
            {
                if (caps.UsagePage != 0x000C &&
                    TryGetUsagesForPage(preparsed, report, caps.UsagePage, estimatedUsageCapacity, out _, out pageUsages))
                {
                    foreach (var usage in pageUsages)
                    {
                        usages.Add(new HidUsage(caps.UsagePage, usage, usage == 0));
                    }
                }
                else if (TryDecodeKnownConsumerFallback(device, report, out var fallbackUsage))
                {
                    usages.Add(fallbackUsage);
                    return new HidDecodeResult(usages, $"{diagnostics}; Generic parser status=0x{usagePageStatus:X8}; fallback=VID_3434/PID_0161 report-id 0x04");
                }
                else
                {
                    return new HidDecodeResult(usages, $"{diagnostics}; HidP_GetUsages status=0x{usagePageStatus:X8}");
                }
            }
            else
            {
                foreach (var usage in pageUsages)
                {
                    usages.Add(new HidUsage(0x000C, usage, usage == 0));
                }
            }

            if (usages.Count == 0 && TryDecodeKnownConsumerFallback(device, report, out var emptyFallbackUsage))
            {
                usages.Add(emptyFallbackUsage);
                return new HidDecodeResult(usages, $"{diagnostics}; generic parser returned zero usages; fallback=VID_3434/PID_0161 report-id 0x04");
            }

            return new HidDecodeResult(usages, diagnostics);
        }
        finally
        {
            Marshal.FreeHGlobal(preparsed);
        }
    }

    private static bool TryDecodeKnownConsumerFallback(DeviceSummary device, byte[] report, out HidUsage usage)
    {
        usage = default;
        if (!string.Equals(device.VendorId, "VID_3434", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(device.ProductId, "PID_0161", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!ConsumerControlReportDecoder.TryDecodeVid3434Pid0161(report, out var decodedUsage, out var isRelease))
        {
            return false;
        }

        usage = new HidUsage(0x000C, decodedUsage, isRelease);
        return true;
    }

    private static bool TryGetUsagesForPage(
        IntPtr preparsed,
        byte[] report,
        ushort usagePage,
        int estimatedUsageCapacity,
        out uint status,
        out List<ushort> usages)
    {
        usages = new List<ushort>();
        var usageListLength = (uint)Math.Clamp(estimatedUsageCapacity, 1, 4096);
        var usageList = new ushort[usageListLength];

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var length = (uint)usageList.Length;
            status = RawInputInterop.HidP_GetUsages(
                RawInputInterop.HidpReportType.Input,
                usagePage,
                0,
                usageList,
                ref length,
                preparsed,
                report,
                (uint)report.Length);

            if (IsHidpSuccess(status))
            {
                for (var index = 0; index < length; index++)
                {
                    usages.Add(usageList[index]);
                }

                return true;
            }

            if (status == RawInputInterop.HIDP_STATUS_BUFFER_TOO_SMALL && length > usageList.Length)
            {
                usageList = new ushort[Math.Min(length, 4096u)];
                continue;
            }

            return false;
        }

        status = RawInputInterop.HIDP_STATUS_BUFFER_TOO_SMALL;
        return false;
    }

    private static int EstimateUsageCapacity(RawInputInterop.HidpButtonCaps[] buttonCaps, int count)
    {
        var total = 0;
        for (var index = 0; index < count; index++)
        {
            var cap = buttonCaps[index];
            if (cap.IsRange && cap.RangeUsageMax >= cap.RangeUsageMin)
            {
                total += (int)Math.Min(cap.RangeUsageMax - cap.RangeUsageMin + 1, 512u);
            }
            else
            {
                total++;
            }
        }

        return total;
    }

    private static bool IsHidpSuccess(uint status)
    {
        return status == RawInputInterop.HIDP_STATUS_SUCCESS;
    }

    private DeviceSummary FindDevice(IntPtr handle)
    {
        foreach (var device in Devices)
        {
            if (device.DeviceHandle == handle)
            {
                return device;
            }
        }

        return new DeviceSummary(handle, "(device metadata unavailable)", "Unknown", "", "");
    }

    private static void ThrowPInvoke(string operation)
    {
        var error = Marshal.GetLastPInvokeError();
        if (error != 0)
        {
            throw new Win32Exception(error, $"{operation} failed with Win32 error {error}");
        }
    }

    public void Dispose()
    {
        if (_registered && _source is not null)
        {
            var cbSize = checked((uint)Marshal.SizeOf<RawInputInterop.RawInputDevice>());
            try
            {
                RawInputInterop.RegisterRawInputDevices(
                    [new RawInputInterop.RawInputDevice
                    {
                        UsagePage = GenericDesktopUsagePage,
                        Usage = KeyboardUsage,
                        Flags = RawInputInterop.RIDEV_REMOVE,
                        Window = IntPtr.Zero
                    }],
                    1,
                    cbSize);

                RawInputInterop.RegisterRawInputDevices(
                    [new RawInputInterop.RawInputDevice
                    {
                        UsagePage = ConsumerUsagePage,
                        Usage = ConsumerControlUsage,
                        Flags = RawInputInterop.RIDEV_REMOVE,
                        Window = IntPtr.Zero
                    }],
                    1,
                    cbSize);
            }
            finally
            {
                _source.RemoveHook(Hook);
                _source = null;
                _registered = false;
                _status("Unregistered Raw Input devices and removed HwndSource hook");
            }
        }
    }

    internal readonly record struct HidUsage(ushort Page, ushort Usage, bool IsRelease = false);

    private readonly record struct HidDecodeResult(List<HidUsage> Usages, string Diagnostics);

    internal sealed record DeviceSummary(
        IntPtr DeviceHandle,
        string Path,
        string Type,
        string VendorId,
        string ProductId);

    internal sealed record RawInputDiagnostic(
        DateTimeOffset Timestamp,
        string Delivery,
        DeviceSummary Device,
        string Kind,
        string Details,
        string State,
        string ReportHex);
}
