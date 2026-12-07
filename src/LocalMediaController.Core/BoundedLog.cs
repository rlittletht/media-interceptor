using System.Collections.Concurrent;

namespace LocalMediaController.Core;

public sealed class BoundedLog
{
    private readonly ConcurrentQueue<string> _entries = new();
    private readonly int _maximumEntries;

    public BoundedLog(int maximumEntries = 500)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumEntries);
        _maximumEntries = maximumEntries;
    }

    public IReadOnlyList<string> Entries => _entries.ToArray();

    public void Add(string entry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entry);
        _entries.Enqueue(entry);
        while (_entries.Count > _maximumEntries && _entries.TryDequeue(out _))
        {
        }
    }

    public void Clear()
    {
        while (_entries.TryDequeue(out _))
        {
        }
    }

    public string CopyText()
    {
        return string.Join(Environment.NewLine, Entries);
    }
}
