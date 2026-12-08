namespace LocalMediaController.Core;

public readonly record struct LocalMediaSessionSnapshot(
    string SourceAppUserModelId,
    bool IsCurrent,
    string PlaybackStatus,
    string SupportedActions,
    string Title,
    string Artist,
    string Album);

public sealed class LocalMediaSessionsChangedEventArgs : EventArgs
{
    public LocalMediaSessionsChangedEventArgs(string reason)
    {
        Reason = reason;
    }

    public string Reason { get; }
}

public interface ILocalMediaSessionDiagnostics
{
    event EventHandler<LocalMediaSessionsChangedEventArgs>? SessionsChanged;

    Task<IReadOnlyList<LocalMediaSessionSnapshot>> GetSessionsAsync(CancellationToken cancellationToken);
}
