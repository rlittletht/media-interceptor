using LocalMediaController.Core;

namespace LocalMediaController.Tests;

public sealed class SyntheticMediaDiagnosticsTests
{
    [Fact]
    public void MarkerRoundTripRecognizesCurrentProcessMarker()
    {
        var marker = SyntheticMediaDiagnostics.CreateMarker(1234);

        Assert.True(marker.IsValid);
        Assert.True(SyntheticMediaDiagnostics.IsApplicationGeneratedMarker(marker.Value, 1234));
        Assert.False(SyntheticMediaDiagnostics.IsApplicationGeneratedMarker(marker.Value, 4321));
    }

    [Theory]
    [InlineData(SyntheticMediaEventHandlingMode.ApplyNormalSuppressionPolicy, true, true, "SuppressedRdpForeground", true, "SyntheticNormalPolicy:SuppressedRdpForeground")]
    [InlineData(SyntheticMediaEventHandlingMode.AlwaysPassThrough, true, true, "SuppressedRdpForeground", false, "SyntheticPassThrough")]
    [InlineData(SyntheticMediaEventHandlingMode.AlwaysSuppress, true, false, "SuppressionDisabled", true, "SyntheticForcedSuppress")]
    [InlineData(SyntheticMediaEventHandlingMode.AlwaysSuppress, false, false, "SuppressionDisabled", false, "SuppressionDisabled")]
    public void EvaluateSyntheticHookDecisionAppliesExpectedBehavior(
        SyntheticMediaEventHandlingMode mode,
        bool isApplicationGenerated,
        bool normalSuppress,
        string normalReason,
        bool expectedSuppress,
        string expectedReason)
    {
        var decision = SyntheticMediaDiagnostics.EvaluateSyntheticHookDecision(
            mode,
            isApplicationGenerated,
            normalSuppress,
            normalReason);

        Assert.Equal(expectedSuppress, decision.Suppress);
        Assert.Equal(expectedReason, decision.Reason);
        Assert.Equal(isApplicationGenerated, decision.IsApplicationGenerated);
    }

    [Theory]
    [InlineData(AppMediaCommand.PlayPause, (ushort)0xB3)]
    [InlineData(AppMediaCommand.NextTrack, (ushort)0xB0)]
    [InlineData(AppMediaCommand.PreviousTrack, (ushort)0xB1)]
    [InlineData(AppMediaCommand.Stop, (ushort)0xB2)]
    [InlineData(AppMediaCommand.Play, (ushort)0)]
    public void GetVirtualKeyForCommandReturnsExpectedVirtualKey(AppMediaCommand command, ushort expectedVirtualKey)
    {
        var actual = SyntheticMediaDiagnostics.GetVirtualKeyForCommand(command);

        Assert.Equal(expectedVirtualKey, actual);
    }
}
