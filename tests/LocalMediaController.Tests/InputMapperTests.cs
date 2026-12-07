using LocalMediaController.Core;

namespace LocalMediaController.Tests;

public class InputMapperTests
{
    [Theory]
    [InlineData(0x00B5, MediaAction.Next)]
    [InlineData(0x00B6, MediaAction.Previous)]
    [InlineData(0x00B7, MediaAction.Stop)]
    [InlineData(0x00CD, MediaAction.PlayPause)]
    [InlineData(0x00E2, MediaAction.Mute)]
    [InlineData(0x00E9, MediaAction.VolumeUp)]
    [InlineData(0x00EA, MediaAction.VolumeDown)]
    public void ConsumerUsageMapsKnownUsages(ushort usage, MediaAction expected)
    {
        Assert.True(ConsumerUsageMapper.TryMap(0x000C, usage, out var actual));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ConsumerUsageRejectsWrongPage()
    {
        Assert.False(ConsumerUsageMapper.TryMap(0x0001, 0x00E2, out _));
    }

    [Theory]
    [InlineData(0xB0, MediaAction.Next)]
    [InlineData(0xB1, MediaAction.Previous)]
    [InlineData(0xB2, MediaAction.Stop)]
    [InlineData(0xB3, MediaAction.PlayPause)]
    [InlineData(0xAD, MediaAction.Mute)]
    [InlineData(0xAE, MediaAction.VolumeDown)]
    [InlineData(0xAF, MediaAction.VolumeUp)]
    public void KeyboardVirtualKeyMapsKnownKeys(ushort key, MediaAction expected)
    {
        Assert.True(KeyboardVirtualKeyMapper.TryMap(key, out var actual));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void RawHidReportSpanRejectsTruncatedReport()
    {
        Assert.False(RawHidReportSpan.TryGetReports(new byte[7], 8, 7, 4, 2, out _));
    }

    [Fact]
    public void RawHidReportSpanReturnsOneBoundedReportPerCount()
    {
        Assert.True(RawHidReportSpan.TryGetReports(new byte[16], 8, 16, 4, 2, out var reports));
        Assert.Equal(2, reports.Length);
        Assert.Equal((8, 4), reports[0]);
        Assert.Equal((12, 4), reports[1]);
    }

    [Fact]
    public void BoundedLogDropsOldestEntries()
    {
        var log = new BoundedLog(2);
        log.Add("one");
        log.Add("two");
        log.Add("three");

        Assert.Equal(["two", "three"], log.Entries);
    }

    [Theory]
    [InlineData("04E900", 0x00E9, false)]
    [InlineData("04EA00", 0x00EA, false)]
    [InlineData("04B600", 0x00B6, false)]
    [InlineData("04CD00", 0x00CD, false)]
    [InlineData("04B300", 0x00B3, false)]
    [InlineData("04B500", 0x00B5, false)]
    [InlineData("040000", 0x0000, true)]
    public void ConsumerControlReportDecoderParsesCapturedDeviceReports(string hex, ushort expectedUsage, bool expectedRelease)
    {
        var report = Convert.FromHexString(hex);

        var decoded = ConsumerControlReportDecoder.TryDecodeVid3434Pid0161(report, out var usage, out var isRelease);

        Assert.True(decoded);
        Assert.Equal(expectedUsage, usage);
        Assert.Equal(expectedRelease, isRelease);
    }

    [Fact]
    public void ConsumerControlReportDecoderRejectsUnexpectedReportFormat()
    {
        var report = Convert.FromHexString("03E900");

        Assert.False(ConsumerControlReportDecoder.TryDecodeVid3434Pid0161(report, out _, out _));
    }

    [Theory]
    [InlineData("msrdc", true)]
    [InlineData("msrdc.exe", true)]
    [InlineData("mstsc", true)]
    [InlineData("mstsc.exe", true)]
    [InlineData("notepad", false)]
    [InlineData("", false)]
    public void IsRdpForegroundProcessRecognizesExpectedNames(string processName, bool expected)
    {
        Assert.Equal(expected, KeyboardHookSuppressionPolicy.IsRdpForegroundProcess(processName));
    }

    [Fact]
    public void SuppressionPolicyNeverSuppressesNonMediaKeys()
    {
        var decision = KeyboardHookSuppressionPolicy.Evaluate(
            suppressMediaKeys: true,
            rdpForegroundOnly: true,
            isTrackedMediaVirtualKey: false,
            foregroundProcessName: "msrdc");

        Assert.False(decision.Suppress);
        Assert.Equal("NotMediaVirtualKey", decision.Reason);
    }

    [Fact]
    public void SuppressionPolicySuppressesMediaKeysForRdpWhenEnabled()
    {
        var decision = KeyboardHookSuppressionPolicy.Evaluate(
            suppressMediaKeys: true,
            rdpForegroundOnly: true,
            isTrackedMediaVirtualKey: true,
            foregroundProcessName: "mstsc");

        Assert.True(decision.Suppress);
        Assert.Equal("SuppressedRdpForeground", decision.Reason);
        Assert.True(decision.IsRdpForeground);
    }

    [Fact]
    public void SuppressionPolicyPassesMediaKeysWhenRdpOnlyAndForegroundIsNotRdp()
    {
        var decision = KeyboardHookSuppressionPolicy.Evaluate(
            suppressMediaKeys: true,
            rdpForegroundOnly: true,
            isTrackedMediaVirtualKey: true,
            foregroundProcessName: "notepad");

        Assert.False(decision.Suppress);
        Assert.Equal("ForegroundNotRdpClient", decision.Reason);
    }

    [Fact]
    public void SuppressionPolicySuppressesMediaKeysGloballyWhenRdpOnlyDisabled()
    {
        var decision = KeyboardHookSuppressionPolicy.Evaluate(
            suppressMediaKeys: true,
            rdpForegroundOnly: false,
            isTrackedMediaVirtualKey: true,
            foregroundProcessName: "notepad");

        Assert.True(decision.Suppress);
        Assert.Equal("SuppressedGlobal", decision.Reason);
    }
}
