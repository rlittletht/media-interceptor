using System.Collections.Immutable;

namespace LocalMediaController.Core;

public sealed class ShortcutMappingSnapshot
{
    public static ShortcutMappingSnapshot Empty { get; } = new([]);

    public ShortcutMappingSnapshot(ImmutableArray<ShortcutMapping> mappings)
    {
        Mappings = mappings;
    }

    public ImmutableArray<ShortcutMapping> Mappings { get; }

    public ShortcutMapping? FindMatch(uint primaryVirtualKey, PhysicalModifierState modifiers)
    {
        foreach (var mapping in Mappings)
        {
            if (ShortcutMappingValidator.Matches(mapping.Pattern, primaryVirtualKey, modifiers))
            {
                return mapping;
            }
        }

        return null;
    }
}
