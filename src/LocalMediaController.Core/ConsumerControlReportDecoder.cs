namespace LocalMediaController.Core;

public static class ConsumerControlReportDecoder
{
    public static bool TryDecodeVid3434Pid0161(ReadOnlySpan<byte> report, out ushort usage, out bool isRelease)
    {
        usage = 0;
        isRelease = false;

        if (report.Length != 3 || report[0] != 0x04)
        {
            return false;
        }

        usage = (ushort)(report[1] | (report[2] << 8));
        isRelease = usage == 0;
        return true;
    }
}
