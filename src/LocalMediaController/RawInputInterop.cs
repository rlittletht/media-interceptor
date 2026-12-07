using System.ComponentModel;
using System.Runtime.InteropServices;

namespace LocalMediaController;

internal static class RawInputInterop
{
    internal const int WM_INPUT = 0x00FF;
    internal const int WM_INPUT_DEVICE_CHANGE = 0x0219;
    internal const int GIDC_ARRIVAL = 1;
    internal const int GIDC_REMOVAL = 2;
    internal const uint RID_INPUT = 0x10000003;
    internal const uint RID_HEADER = 0x10000005;
    internal const uint RIDI_DEVICE_NAME = 0x20000007;
    internal const uint RIDI_DEVICE_INFO = 0x2000000B;
    internal const uint RIDI_PREPARSEDDATA = 0x20000005;
    internal const uint RIM_TYPEMOUSE = 0;
    internal const uint RIM_TYPEKEYBOARD = 1;
    internal const uint RIM_TYPEHID = 2;
    internal const uint RIDEV_REMOVE = 0x00000001;
    internal const uint RIDEV_INPUTSINK = 0x00000100;
    internal const uint RIDEV_DEVNOTIFY = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    internal struct RawInputDevice
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public IntPtr Window;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RawInputDeviceList
    {
        public IntPtr Device;
        public uint Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct HidpCaps
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool RegisterRawInputDevices(
        [In] RawInputDevice[] devices,
        uint numberOfDevices,
        uint size);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern uint GetRawInputDeviceList(
        IntPtr deviceList,
        ref uint numberOfDevices,
        uint size);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern uint GetRawInputDeviceInfo(
        IntPtr device,
        uint command,
        IntPtr data,
        ref uint size);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern uint GetRawInputData(
        IntPtr rawInput,
        uint command,
        IntPtr data,
        ref uint size,
        uint headerSize);

    [DllImport("hid.dll", SetLastError = true)]
    internal static extern int HidP_GetCaps(
        IntPtr preparsedData,
        out HidpCaps capabilities);

    [DllImport("hid.dll", SetLastError = true)]
    internal static extern int HidP_GetUsages(
        HidpReportType reportType,
        ushort usagePage,
        ushort linkCollection,
        ushort[] usageList,
        ref uint usageLength,
        IntPtr preparsedData,
        byte[] report,
        uint reportLength);

    internal enum HidpReportType
    {
        Unknown = 0,
        Input = 1,
        Output = 2,
        Feature = 3
    }

    internal static void ThrowLastErrorIf(bool failed, string operation)
    {
        if (!failed)
        {
            return;
        }

        var error = Marshal.GetLastPInvokeError();
        throw new Win32Exception(error, $"{operation} failed with Win32 error {error}");
    }
}
