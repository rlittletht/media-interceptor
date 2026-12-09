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
    [InlineData("KeyboardHookLifecycle", "HookLifecycle")]
    [InlineData("AutoHookLifecycle", "HookLifecycle")]
    [InlineData("HookLifecycle", "HookLifecycle")]
    [InlineData("RawInput", "RawInput")]
    public void DiagnosticSourceClassifierNormalizesLifecycleSources(string source, string expected)
    {
        Assert.Equal(expected, DiagnosticSourceClassifier.Normalize(source));
    }

    [Theory]
    [InlineData("KeyboardHookLifecycle", true)]
    [InlineData("AutoHookLifecycle", true)]
    [InlineData("HookLifecycle", true)]
    [InlineData("InterceptionEligibility", true)]
    [InlineData("KeyboardHook", false)]
    [InlineData("RawInput", false)]
    public void DiagnosticSourceClassifierDetectsLifecycleOperationalSources(string source, bool expected)
    {
        Assert.Equal(expected, DiagnosticSourceClassifier.IsLifecycleOperational(source));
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
    public void InterceptionPolicyNeverSuppressesNonMediaKeys()
    {
        var snapshot = BuildSnapshot("msrdc", isFullScreen: true, isIconic: false, eligibilityReason: "EligibleRdpFullScreen");
        var decision = RdpInterceptionPolicy.Evaluate(
            new RdpInterceptionPolicyInput(
                SuppressMediaKeysEnabled: true,
                RdpForegroundOnly: true,
                RequireFullScreenRdpWindow: true,
                IsTrackedMediaVirtualKey: false,
                Snapshot: snapshot));

        Assert.False(decision.ShouldSuppress);
        Assert.Equal("NotMediaVirtualKey", decision.SuppressionReason);
    }

    [Fact]
    public void InterceptionPolicySuppressesMediaKeysForRdpFullScreenWhenEnabled()
    {
        var snapshot = BuildSnapshot("mstsc", isFullScreen: true, isIconic: false, eligibilityReason: "EligibleRdpFullScreen");
        var decision = RdpInterceptionPolicy.Evaluate(
            new RdpInterceptionPolicyInput(
                SuppressMediaKeysEnabled: true,
                RdpForegroundOnly: true,
                RequireFullScreenRdpWindow: true,
                IsTrackedMediaVirtualKey: true,
                Snapshot: snapshot));

        Assert.True(decision.ShouldSuppress);
        Assert.Equal("SuppressedRdpFullScreen", decision.SuppressionReason);
        Assert.True(decision.IsRdpForeground);
    }

    [Fact]
    public void InterceptionPolicyPassesMediaKeysWhenRdpOnlyAndForegroundIsNotRdp()
    {
        var snapshot = BuildSnapshot("notepad", isFullScreen: false, isIconic: false, eligibilityReason: "ForegroundNotRdpClient");
        var decision = RdpInterceptionPolicy.Evaluate(
            new RdpInterceptionPolicyInput(
                SuppressMediaKeysEnabled: true,
                RdpForegroundOnly: true,
                RequireFullScreenRdpWindow: true,
                IsTrackedMediaVirtualKey: true,
                Snapshot: snapshot));

        Assert.False(decision.ShouldSuppress);
        Assert.Equal("ForegroundNotRdpClient", decision.SuppressionReason);
    }

    [Fact]
    public void InterceptionPolicySuppressesMediaKeysGloballyWhenRdpOnlyDisabled()
    {
        var snapshot = BuildSnapshot("notepad", isFullScreen: false, isIconic: false, eligibilityReason: "ForegroundNotRdpClient");
        var decision = RdpInterceptionPolicy.Evaluate(
            new RdpInterceptionPolicyInput(
                SuppressMediaKeysEnabled: true,
                RdpForegroundOnly: false,
                RequireFullScreenRdpWindow: true,
                IsTrackedMediaVirtualKey: true,
                Snapshot: snapshot));

        Assert.True(decision.ShouldSuppress);
        Assert.Equal("SuppressedGlobal", decision.SuppressionReason);
    }

    private static RdpInterceptionSnapshot BuildSnapshot(string processName, bool isFullScreen, bool isIconic, string eligibilityReason)
    {
        var isRdp = KeyboardHookSuppressionPolicy.IsRdpForegroundProcess(processName);
        return new RdpInterceptionSnapshot(
            processName,
            1,
            (nint)0x100,
            (nint)0x100,
            "Chrome_WidgetWin_0",
            0,
            0,
            false,
            isIconic,
            isRdp,
            isFullScreen,
            isFullScreen ? "MatchesMonitorBoundsExtendedFrame" : "BoundsDoNotMatchMonitor",
            isRdp && !isIconic && isFullScreen,
            eligibilityReason,
            true,
            0,
            0,
            100,
            100,
            true,
            0,
            0,
            100,
            100,
            0,
            0,
            100,
            100,
            0,
            0,
            100,
            90,
            false,
            0,
            0,
            100,
            100);
    }
}
