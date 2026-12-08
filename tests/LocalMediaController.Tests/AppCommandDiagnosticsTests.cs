using LocalMediaController.Core;

namespace LocalMediaController.Tests;

public sealed class AppCommandDiagnosticsTests
{
    [Theory]
    [InlineData(AppMediaCommand.PlayPause, 0x000E0000)]
    [InlineData(AppMediaCommand.Stop, 0x000D0000)]
    [InlineData(AppMediaCommand.NextTrack, 0x000B0000)]
    [InlineData(AppMediaCommand.PreviousTrack, 0x000C0000)]
    [InlineData(AppMediaCommand.Play, 0x002E0000)]
    [InlineData(AppMediaCommand.Pause, 0x002F0000)]
    public void EncodeAppCommandLParamEncodesCommandInHighWord(AppMediaCommand command, int expected)
    {
        var encoded = AppCommandDiagnostics.EncodeAppCommandLParam(command);

        Assert.Equal((nint)expected, encoded);
    }

    [Fact]
    public void InterpretSendResultReturnsDeliveredWhenCallSucceeds()
    {
        var result = AppCommandDiagnostics.InterpretSendResult(
            sendMessageTimeoutReturned: true,
            nativeError: 123,
            messageResult: 1);

        Assert.Equal(AppCommandDeliveryState.Delivered, result.State);
        Assert.True(result.Delivered);
        Assert.Equal(0, result.NativeError);
        Assert.Equal((nuint)1, result.MessageResult);
    }

    [Fact]
    public void InterpretSendResultReturnsTimedOutForTimeoutError()
    {
        var result = AppCommandDiagnostics.InterpretSendResult(
            sendMessageTimeoutReturned: false,
            nativeError: 1460,
            messageResult: 0);

        Assert.Equal(AppCommandDeliveryState.TimedOut, result.State);
        Assert.False(result.Delivered);
        Assert.Equal(1460, result.NativeError);
    }

    [Fact]
    public void InterpretSendResultReturnsFailedForNonTimeoutFailure()
    {
        var result = AppCommandDiagnostics.InterpretSendResult(
            sendMessageTimeoutReturned: false,
            nativeError: 5,
            messageResult: 0);

        Assert.Equal(AppCommandDeliveryState.Failed, result.State);
        Assert.False(result.Delivered);
        Assert.Equal(5, result.NativeError);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(42, 42)]
    public void EncodeHotKeyWParamUsesRegistrationId(int id, int expected)
    {
        var value = AppCommandDiagnostics.EncodeHotKeyWParam(id);

        Assert.Equal((nint)expected, value);
    }

    [Theory]
    [InlineData((ushort)0, (ushort)0x00B3, 0x00B30000)]
    [InlineData((ushort)2, (ushort)0x00B0, 0x00B00002)]
    [InlineData((ushort)1, (ushort)0x00B2, 0x00B20001)]
    public void EncodeHotKeyLParamUsesModifiersLowWordAndVirtualKeyHighWord(ushort modifiers, ushort virtualKey, int expected)
    {
        var value = AppCommandDiagnostics.EncodeHotKeyLParam(modifiers, virtualKey);

        Assert.Equal((nint)expected, value);
    }

    [Fact]
    public void EvaluatePandoraHotKeyWindowCandidateAcceptsObservedCorrectStyles()
    {
        var input = new PandoraWindowMatchInput(
            ProcessName: "Pandora",
            ClassName: "Chrome_WidgetWin_0",
            Caption: string.Empty,
            HasOwner: false,
            HasChild: false,
            Style: 0x06CF0000,
            ExStyle: 0x00000100);

        var result = AppCommandDiagnostics.EvaluatePandoraHotKeyWindowCandidate(input);

        Assert.True(result.IsMatch);
        Assert.Equal("Accepted", result.Reason);
    }

    [Fact]
    public void EvaluatePandoraHotKeyWindowCandidateRejectsObservedIncorrectStyles()
    {
        var input = new PandoraWindowMatchInput(
            ProcessName: "Pandora",
            ClassName: "Chrome_WidgetWin_0",
            Caption: string.Empty,
            HasOwner: false,
            HasChild: false,
            Style: 0x8C000000,
            ExStyle: 0x00000080);

        var result = AppCommandDiagnostics.EvaluatePandoraHotKeyWindowCandidate(input);

        Assert.False(result.IsMatch);
        Assert.Equal("Rejected:MissingWsCaption", result.Reason);
    }

    [Fact]
    public void EvaluatePandoraHotKeyWindowCandidateAcceptsTransientStateFlags()
    {
        var input = new PandoraWindowMatchInput(
            ProcessName: "PANDORA",
            ClassName: "Chrome_WidgetWin_0",
            Caption: string.Empty,
            HasOwner: false,
            HasChild: false,
            Style: 0x06CF0000u | 0x30000000u,
            ExStyle: 0x00000100);

        var result = AppCommandDiagnostics.EvaluatePandoraHotKeyWindowCandidate(input);

        Assert.True(result.IsMatch);
        Assert.Equal("Accepted", result.Reason);
    }

    [Fact]
    public void EvaluatePandoraHotKeyWindowCandidateRejectsOtherChromiumApps()
    {
        var input = new PandoraWindowMatchInput(
            ProcessName: "chrome",
            ClassName: "Chrome_WidgetWin_0",
            Caption: string.Empty,
            HasOwner: false,
            HasChild: false,
            Style: 0x06CF0000,
            ExStyle: 0x00000100);

        var result = AppCommandDiagnostics.EvaluatePandoraHotKeyWindowCandidate(input);

        Assert.False(result.IsMatch);
        Assert.Equal("Rejected:ProcessNameMismatch", result.Reason);
    }

    [Fact]
    public void SelectPandoraHotKeyWindowCandidatesReturnsMultipleMatches()
    {
        var windows = new[]
        {
            new PandoraWindowMatchInput("Pandora", "Chrome_WidgetWin_0", string.Empty, false, false, 0x06CF0000, 0x00000100),
            new PandoraWindowMatchInput("PANDORA", "Chrome_WidgetWin_0", string.Empty, false, false, 0x06CF0000u | 0x10000000u, 0x00000100),
            new PandoraWindowMatchInput("Pandora", "Chrome_WidgetWin_0", string.Empty, false, false, 0x8C000000, 0x00000080)
        };

        var matches = AppCommandDiagnostics.SelectPandoraHotKeyWindowCandidates(windows, item => item);

        Assert.Equal(2, matches.Count);
    }

    [Fact]
    public void SelectPandoraHotKeyWindowCandidatesReturnsNoMatches()
    {
        var windows = new[]
        {
            new PandoraWindowMatchInput("chrome", "Chrome_WidgetWin_0", string.Empty, false, false, 0x06CF0000, 0x00000100),
            new PandoraWindowMatchInput("Pandora", "Chrome_WidgetWin_0", "not-empty", false, false, 0x06CF0000, 0x00000100),
            new PandoraWindowMatchInput("Pandora", "Chrome_WidgetWin_0", string.Empty, false, false, 0x8C000000, 0x00000080)
        };

        var matches = AppCommandDiagnostics.SelectPandoraHotKeyWindowCandidates(windows, item => item);

        Assert.Empty(matches);
    }

    [Theory]
    [InlineData(MediaAction.PlayPause, 0, (ushort)0x00B3, 0x00B30000)]
    [InlineData(MediaAction.Next, 1, (ushort)0x00B0, 0x00B00000)]
    [InlineData(MediaAction.Previous, 2, (ushort)0x00B1, 0x00B10000)]
    public void TryGetPandoraHotKeyCommandReturnsConfirmedMappings(MediaAction action, int expectedId, ushort expectedVirtualKey, int expectedLParam)
    {
        var success = AppCommandDiagnostics.TryGetPandoraHotKeyCommand(action, out var hotKeyId, out var virtualKey, out var lParam);

        Assert.True(success);
        Assert.Equal(expectedId, hotKeyId);
        Assert.Equal(expectedVirtualKey, virtualKey);
        Assert.Equal((nint)expectedLParam, lParam);
    }

    [Fact]
    public void TryGetPandoraHotKeyCommandRejectsUnsupportedActions()
    {
        var success = AppCommandDiagnostics.TryGetPandoraHotKeyCommand(MediaAction.Stop, out var hotKeyId, out var virtualKey, out var lParam);

        Assert.False(success);
        Assert.Equal(0, hotKeyId);
        Assert.Equal((ushort)0, virtualKey);
        Assert.Equal((nint)0, lParam);
    }
}
