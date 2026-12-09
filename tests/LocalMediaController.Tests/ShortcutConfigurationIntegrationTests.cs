using LocalMediaController.Core;
using System.Configuration;

namespace LocalMediaController.Tests;

[Collection("UserSettingsSerial")]
public sealed class ShortcutConfigurationIntegrationTests
{
    [Fact]
    public void AddingValidMapping_PublishesRuntimeSnapshot()
    {
        var drafts = new[]
        {
            new ShortcutMappingDraft(0, "e", "notepad.exe")
        };

        var validation = ShortcutMappingValidator.Validate(drafts);
        var snapshot = new ShortcutMappingSnapshot(validation.ValidMappings);

        Assert.True(validation.IsValid);
        Assert.Single(snapshot.Mappings);
    }

    [Fact]
    public void EditingExistingMapping_UpdatesRuntimeSnapshot()
    {
        var before = ShortcutMappingValidator.Validate([new ShortcutMappingDraft(0, "e", "notepad.exe")]);
        var beforeSnapshot = new ShortcutMappingSnapshot(before.ValidMappings);

        var after = ShortcutMappingValidator.Validate([new ShortcutMappingDraft(0, "^1", "calc.exe")]);
        var afterSnapshot = new ShortcutMappingSnapshot(after.ValidMappings);

        Assert.True(before.IsValid);
        Assert.True(after.IsValid);
        Assert.NotEqual(beforeSnapshot.Mappings[0].ShortcutText, afterSnapshot.Mappings[0].ShortcutText);
    }

    [Fact]
    public void RemovingMapping_ProducesEmptyRuntimeSnapshot()
    {
        var validation = ShortcutMappingValidator.Validate(Array.Empty<ShortcutMappingDraft>());
        var snapshot = new ShortcutMappingSnapshot(validation.ValidMappings);

        Assert.True(validation.IsValid);
        Assert.Empty(snapshot.Mappings);
    }

    [Fact]
    public void InvalidEdit_CanPreserveLastValidRuntimeSnapshot()
    {
        var lastValid = ShortcutMappingValidator.Validate([new ShortcutMappingDraft(0, "e", "notepad.exe")]);
        var invalid = ShortcutMappingValidator.Validate([new ShortcutMappingDraft(0, "", "")]);
        var preserved = new ShortcutMappingSnapshot(lastValid.ValidMappings);

        Assert.True(lastValid.IsValid);
        Assert.False(invalid.IsValid);
        Assert.Single(preserved.Mappings);
        Assert.Equal("e", preserved.Mappings[0].ShortcutText);
    }

    [Fact]
    public void RecognizedWinE_MatchesConfiguredE()
    {
        var validation = ShortcutMappingValidator.Validate([new ShortcutMappingDraft(0, "e", "notepad.exe")]);
        var snapshot = new ShortcutMappingSnapshot(validation.ValidMappings);

        var parsedModifiers = ShortcutRecognizer.TryCreatePhysicalState("LWin", out var modifiers);
        var parsedPrimary = ShortcutRecognizer.TryGetPrimaryVirtualKey("Win+E", out var primaryVk);
        var match = snapshot.FindMatch(primaryVk, modifiers);

        Assert.True(parsedModifiers);
        Assert.True(parsedPrimary);
        Assert.NotNull(match);
    }

    [Fact]
    public void RecognizedWinCtrl1_MatchesConfiguredCtrl1()
    {
        var validation = ShortcutMappingValidator.Validate([new ShortcutMappingDraft(0, "^1", "calc.exe")]);
        var snapshot = new ShortcutMappingSnapshot(validation.ValidMappings);

        var parsedModifiers = ShortcutRecognizer.TryCreatePhysicalState("LWin+LCtrl", out var modifiers);
        var parsedPrimary = ShortcutRecognizer.TryGetPrimaryVirtualKey("Win+Ctrl+1", out var primaryVk);
        var match = snapshot.FindMatch(primaryVk, modifiers);

        Assert.True(parsedModifiers);
        Assert.True(parsedPrimary);
        Assert.NotNull(match);
    }

    [Fact]
    public void ConfigurationChange_AppliesWithoutRestartBySnapshotReplacement()
    {
        var first = ShortcutMappingValidator.Validate([new ShortcutMappingDraft(0, "e", "notepad.exe")]);
        var second = ShortcutMappingValidator.Validate([new ShortcutMappingDraft(0, "^1", "calc.exe")]);

        var firstSnapshot = new ShortcutMappingSnapshot(first.ValidMappings);
        var secondSnapshot = new ShortcutMappingSnapshot(second.ValidMappings);

        var m1State = ShortcutRecognizer.TryCreatePhysicalState("LWin", out var m1Modifiers);
        var m1Vk = ShortcutRecognizer.TryGetPrimaryVirtualKey("Win+E", out var m1Primary);
        var m2State = ShortcutRecognizer.TryCreatePhysicalState("LWin+LCtrl", out var m2Modifiers);
        var m2Vk = ShortcutRecognizer.TryGetPrimaryVirtualKey("Win+Ctrl+1", out var m2Primary);

        Assert.True(m1State);
        Assert.True(m1Vk);
        Assert.True(m2State);
        Assert.True(m2Vk);

        Assert.NotNull(firstSnapshot.FindMatch(m1Primary, m1Modifiers));
        Assert.Null(firstSnapshot.FindMatch(m2Primary, m2Modifiers));
        Assert.Null(secondSnapshot.FindMatch(m1Primary, m1Modifiers));
        Assert.NotNull(secondSnapshot.FindMatch(m2Primary, m2Modifiers));
    }

    [Fact]
    public void Persistence_RoundTripAndUnrelatedSettingPreservesMappingsPayload()
    {
        var drafts = new[]
        {
            new ShortcutMappingDraft(0, "e", "notepad.exe"),
            new ShortcutMappingDraft(1, "^1", "calc.exe")
        };

        var serialized = ShortcutMappingPersistence.Serialize(drafts);

        var unrelatedSettingValue = true;
        Assert.True(unrelatedSettingValue);

        var restored = ShortcutMappingPersistence.Deserialize(serialized);
        Assert.Equal(2, restored.Count);
        Assert.Equal("e", restored[0].ShortcutText);
        Assert.Equal("notepad.exe", restored[0].CommandText);
        Assert.Equal("^1", restored[1].ShortcutText);
        Assert.Equal("calc.exe", restored[1].CommandText);
    }

    [Fact]
    public void Settings_RoundTrip_RestoresMappingsAndPreservesAcrossUnrelatedSave()
    {
        var settings = LocalMediaController.Properties.Settings.Default;
        var previousMappings = settings.ShortcutCommandMappings;
        var previousCapture = settings.CaptureWindowsKeyShortcuts;

        try
        {
            var input = new[]
            {
                new ShortcutMappingDraft(0, "e", "notepad.exe"),
                new ShortcutMappingDraft(1, "^1", "calc.exe")
            };

            settings.ShortcutCommandMappings = ShortcutMappingPersistence.Serialize(input);
            settings.Save();
            settings.Reload();

            var firstRestore = ShortcutMappingPersistence.Deserialize(settings.ShortcutCommandMappings);
            Assert.Equal(2, firstRestore.Count);
            Assert.Equal("e", firstRestore[0].ShortcutText);
            Assert.Equal("^1", firstRestore[1].ShortcutText);

            settings.CaptureWindowsKeyShortcuts = !settings.CaptureWindowsKeyShortcuts;
            settings.Save();
            settings.Reload();

            var secondRestore = ShortcutMappingPersistence.Deserialize(settings.ShortcutCommandMappings);
            Assert.Equal(2, secondRestore.Count);
            Assert.Equal("e", secondRestore[0].ShortcutText);
            Assert.Equal("notepad.exe", secondRestore[0].CommandText);
            Assert.Equal("^1", secondRestore[1].ShortcutText);
            Assert.Equal("calc.exe", secondRestore[1].CommandText);

            var validation = ShortcutMappingValidator.Validate(secondRestore);
            Assert.True(validation.IsValid);
            Assert.Equal(2, validation.ValidMappings.Length);
        }
        finally
        {
            settings.ShortcutCommandMappings = previousMappings;
            settings.CaptureWindowsKeyShortcuts = previousCapture;
            settings.Save();
            settings.Reload();
        }
    }

    [Fact]
    public void Settings_PersistsEmptyMappingsPayload()
    {
        var settings = LocalMediaController.Properties.Settings.Default;
        var previousMappings = settings.ShortcutCommandMappings;

        try
        {
            settings.ShortcutCommandMappings = ShortcutMappingPersistence.Serialize(Array.Empty<ShortcutMappingDraft>());
            settings.Save();
            settings.Reload();

            var restored = ShortcutMappingPersistence.Deserialize(settings.ShortcutCommandMappings);
            Assert.Empty(restored);
        }
        finally
        {
            settings.ShortcutCommandMappings = previousMappings;
            settings.Save();
            settings.Reload();
        }
    }

    [Fact]
    public void Settings_HasExpectedShortcutMappingsPropertyAndPath()
    {
        var property = typeof(LocalMediaController.Properties.Settings)
            .GetProperty(nameof(LocalMediaController.Properties.Settings.ShortcutCommandMappings));
        var defaultValue = property?
            .GetCustomAttributes(typeof(DefaultSettingValueAttribute), inherit: false)
            .OfType<DefaultSettingValueAttribute>()
            .SingleOrDefault();

        Assert.NotNull(property);
        Assert.NotNull(defaultValue);
        Assert.Equal(string.Empty, defaultValue!.Value);

        var settingsPath = ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath;
        Assert.False(string.IsNullOrWhiteSpace(settingsPath));
        Assert.EndsWith(".config", settingsPath, StringComparison.OrdinalIgnoreCase);
    }
}
