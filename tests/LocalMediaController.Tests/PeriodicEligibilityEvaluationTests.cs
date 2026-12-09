using LocalMediaController.Core;
using System.Configuration;

namespace LocalMediaController.Tests;

[Collection("UserSettingsSerial")]
public sealed class PeriodicEligibilityEvaluationSettingsTests
{
    [Fact]
    public void DefaultEvaluationSettingIsEnabled()
    {
        var property = typeof(LocalMediaController.Properties.Settings)
            .GetProperty(nameof(LocalMediaController.Properties.Settings.EnablePeriodicEligibilityEvaluation));
        var defaultValue = property?
            .GetCustomAttributes(typeof(DefaultSettingValueAttribute), inherit: false)
            .OfType<DefaultSettingValueAttribute>()
            .SingleOrDefault();

        Assert.NotNull(defaultValue);
        Assert.Equal("False", defaultValue!.Value);
    }

    [Fact]
    public void DefaultPeriodicLoggingSettingIsDisabled()
    {
        var settings = new LocalMediaController.Properties.Settings();

        Assert.False(settings.LogPeriodicEligibilityEvaluations);
    }

    [Fact]
    public void SettingPersistsAcrossReload()
    {
        var previousEvaluation = LocalMediaController.Properties.Settings.Default.EnablePeriodicEligibilityEvaluation;
        var previousLogging = LocalMediaController.Properties.Settings.Default.LogPeriodicEligibilityEvaluations;

        try
        {
            LocalMediaController.Properties.Settings.Default.EnablePeriodicEligibilityEvaluation = true;
            LocalMediaController.Properties.Settings.Default.LogPeriodicEligibilityEvaluations = true;
            LocalMediaController.Properties.Settings.Default.Save();
            LocalMediaController.Properties.Settings.Default.Reload();

            Assert.True(LocalMediaController.Properties.Settings.Default.EnablePeriodicEligibilityEvaluation);
            Assert.True(LocalMediaController.Properties.Settings.Default.LogPeriodicEligibilityEvaluations);

            LocalMediaController.Properties.Settings.Default.EnablePeriodicEligibilityEvaluation = false;
            LocalMediaController.Properties.Settings.Default.LogPeriodicEligibilityEvaluations = false;
            LocalMediaController.Properties.Settings.Default.Save();
            LocalMediaController.Properties.Settings.Default.Reload();

            Assert.False(LocalMediaController.Properties.Settings.Default.EnablePeriodicEligibilityEvaluation);
            Assert.False(LocalMediaController.Properties.Settings.Default.LogPeriodicEligibilityEvaluations);
        }
        finally
        {
            LocalMediaController.Properties.Settings.Default.EnablePeriodicEligibilityEvaluation = previousEvaluation;
            LocalMediaController.Properties.Settings.Default.LogPeriodicEligibilityEvaluations = previousLogging;
            LocalMediaController.Properties.Settings.Default.Save();
            LocalMediaController.Properties.Settings.Default.Reload();
        }
    }
}

public sealed class PeriodicEligibilityEvaluationControllerTests
{
    [Fact]
    public void InitializeDisabledDoesNotStartTimer()
    {
        var startCalls = 0;
        var stopCalls = 0;
        var controller = new PeriodicEligibilityEvaluationController(
            () => startCalls++,
            () => stopCalls++);

        controller.Initialize(enabled: false);

        Assert.False(controller.IsEnabled);
        Assert.Equal(0, startCalls);
        Assert.Equal(0, stopCalls);
    }

    [Fact]
    public void InitializeEnabledStartsTimerOnce()
    {
        var startCalls = 0;
        var stopCalls = 0;
        var controller = new PeriodicEligibilityEvaluationController(
            () => startCalls++,
            () => stopCalls++);

        controller.Initialize(enabled: true);

        Assert.True(controller.IsEnabled);
        Assert.Equal(1, startCalls);
        Assert.Equal(0, stopCalls);
    }

    [Fact]
    public void RepeatedEnableDisableIsIdempotent()
    {
        var startCalls = 0;
        var stopCalls = 0;
        var controller = new PeriodicEligibilityEvaluationController(
            () => startCalls++,
            () => stopCalls++);

        controller.Initialize(enabled: false);
        controller.SetEnabled(true);
        controller.SetEnabled(true);
        controller.SetEnabled(false);
        controller.SetEnabled(false);
        controller.SetEnabled(true);

        Assert.True(controller.IsEnabled);
        Assert.Equal(2, startCalls);
        Assert.Equal(1, stopCalls);
    }

    [Fact]
    public void StopShutsDownEnabledTimer()
    {
        var startCalls = 0;
        var stopCalls = 0;
        var controller = new PeriodicEligibilityEvaluationController(
            () => startCalls++,
            () => stopCalls++);

        controller.Initialize(enabled: true);
        controller.Stop();

        Assert.False(controller.IsEnabled);
        Assert.Equal(1, startCalls);
        Assert.Equal(1, stopCalls);
    }

    [Fact]
    public void EventDrivenPolicyEvaluationStillOperatesWhenPeriodicDisabled()
    {
        var controller = new PeriodicEligibilityEvaluationController(
            startTimer: () => { },
            stopTimer: () => { });
        controller.Initialize(enabled: false);

        var policyState = new HookLifecyclePolicyState();
        var decision = policyState.EvaluateForegroundChange(
            automaticManagementEnabled: true,
            keyboardHookEnabled: true,
            hookDemandEnabled: true,
            new ForegroundSnapshot("msrdc", (nint)0x400, true, "EligibleRdpFullScreen"),
            delayMilliseconds: 250);

        Assert.False(controller.IsEnabled);
        Assert.True(decision.ScheduleReinstall);
        Assert.Equal("ScheduledRdpForeground", decision.Reason);
    }
}

[CollectionDefinition("UserSettingsSerial", DisableParallelization = true)]
public sealed class UserSettingsSerialCollection
{
}
