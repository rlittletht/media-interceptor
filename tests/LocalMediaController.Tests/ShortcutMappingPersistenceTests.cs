using LocalMediaController.Core;

namespace LocalMediaController.Tests;

public sealed class ShortcutMappingPersistenceTests
{
    [Fact]
    public void SerializeDeserialize_RoundTripsOriginalStrings()
    {
        var drafts = new[]
        {
            new ShortcutMappingDraft(0, "^A", "notepad.exe"),
            new ShortcutMappingDraft(1, "<^!F3", "\"C:\\Program Files\\Tool\\tool.cmd\" --arg \"value with spaces\"")
        };

        var serialized = ShortcutMappingPersistence.Serialize(drafts);
        var restored = ShortcutMappingPersistence.Deserialize(serialized);

        Assert.Equal(2, restored.Count);
        Assert.Equal("^A", restored[0].ShortcutText);
        Assert.Equal("notepad.exe", restored[0].CommandText);
        Assert.Equal("<^!F3", restored[1].ShortcutText);
        Assert.Equal("\"C:\\Program Files\\Tool\\tool.cmd\" --arg \"value with spaces\"", restored[1].CommandText);
    }
}
