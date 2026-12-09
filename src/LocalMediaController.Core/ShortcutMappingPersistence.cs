using System.Text;

namespace LocalMediaController.Core;

public static class ShortcutMappingPersistence
{
    public static string Serialize(IEnumerable<ShortcutMappingDraft> mappings)
    {
        var builder = new StringBuilder();
        foreach (var mapping in mappings)
        {
            builder.Append(Escape(mapping.ShortcutText ?? string.Empty));
            builder.Append('\t');
            builder.Append(Escape(mapping.CommandText ?? string.Empty));
            builder.AppendLine();
        }

        return builder.ToString();
    }

    public static IReadOnlyList<ShortcutMappingDraft> Deserialize(string? serialized)
    {
        var results = new List<ShortcutMappingDraft>();
        if (string.IsNullOrWhiteSpace(serialized))
        {
            return results;
        }

        var lines = serialized.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            var separator = line.IndexOf('\t');
            if (separator < 0)
            {
                continue;
            }

            var shortcut = Unescape(line[..separator]);
            var command = Unescape(line[(separator + 1)..]);
            results.Add(new ShortcutMappingDraft(index, shortcut, command));
        }

        return results;
    }

    private static string Escape(string value)
    {
        return value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal);
    }

    private static string Unescape(string value)
    {
        var builder = new StringBuilder(value.Length);
        for (var index = 0; index < value.Length; index++)
        {
            var c = value[index];
            if (c != '\\' || index == value.Length - 1)
            {
                builder.Append(c);
                continue;
            }

            index++;
            builder.Append(value[index] switch
            {
                't' => '\t',
                'n' => '\n',
                'r' => '\r',
                '\\' => '\\',
                _ => value[index]
            });
        }

        return builder.ToString();
    }
}
