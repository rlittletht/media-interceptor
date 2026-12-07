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
}
