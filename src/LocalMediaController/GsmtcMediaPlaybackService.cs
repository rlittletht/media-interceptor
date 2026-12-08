using LocalMediaController.Core;
using Windows.Media.Control;

namespace LocalMediaController;

internal sealed class GsmtcMediaPlaybackService : ILocalMediaPlaybackService, ILocalMediaSessionDiagnostics
{
    private readonly Action<string>? _diagnostic;
    private readonly SemaphoreSlim _sessionManagerGate = new(1, 1);
    private GlobalSystemMediaTransportControlsSessionManager? _sessionManager;
    private bool _disposed;

    public event EventHandler<LocalMediaSessionsChangedEventArgs>? SessionsChanged;

    public GsmtcMediaPlaybackService(Action<string>? diagnostic = null)
    {
        _diagnostic = diagnostic;
    }

    public async Task<OperationResult> ExecuteAsync(MediaAction action, CancellationToken cancellationToken)
    {
        try
        {
            var manager = await EnsureSessionManagerAsync(cancellationToken);
            var sessions = manager.GetSessions();
            Log($"SessionDiscovery | count={sessions.Count}");
            if (sessions.Count == 0)
            {
                return OperationResult.Fail("No registered media sessions");
            }

            var currentSession = manager.GetCurrentSession();
            Log($"CurrentSession | value={(currentSession is null ? "(null)" : currentSession.SourceAppUserModelId)}");
            await LogSessionSummariesAsync(sessions, currentSession, cancellationToken, "Execute");

            if (currentSession is null)
            {
                return OperationResult.Fail("No active media session");
            }

            Log($"SelectedSession | reason=CurrentSession | source={currentSession.SourceAppUserModelId}");

            var session = currentSession;
            if (session is null)
            {
                return OperationResult.Fail("No active media session");
            }

            var controls = session.GetPlaybackInfo()?.Controls;
            if (controls is null)
            {
                return OperationResult.Fail("Media session controls unavailable");
            }

            return action switch
            {
                MediaAction.Next => await ExecuteOperationAsync(controls.IsNextEnabled, async () => await session.TrySkipNextAsync(), "Next"),
                MediaAction.Previous => await ExecuteOperationAsync(controls.IsPreviousEnabled, async () => await session.TrySkipPreviousAsync(), "Previous"),
                MediaAction.PlayPause => await ExecutePlayPauseAsync(session, controls.IsPlayPauseToggleEnabled),
                MediaAction.Stop => await ExecuteOperationAsync(controls.IsStopEnabled, async () => await session.TryStopAsync(), "Stop"),
                _ => OperationResult.Fail($"Unsupported media action {action}")
            };
        }
        catch (InvalidOperationException exception)
        {
            Log($"SessionManagerInitializationFailed | error={exception.Message}");
            return OperationResult.Fail($"Session manager initialization failed: {exception.Message}");
        }
        catch (Exception exception)
        {
            Log($"SessionDiscoveryException | error={exception.Message}");
            return OperationResult.Fail($"Media action {action} failed: {exception.Message}");
        }
    }

    public async Task<IReadOnlyList<LocalMediaSessionSnapshot>> GetSessionsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var manager = await EnsureSessionManagerAsync(cancellationToken);
            var sessions = manager.GetSessions();
            Log($"SessionPanelRefresh | count={sessions.Count}");
            var current = manager.GetCurrentSession();
            Log($"SessionPanelRefreshCurrent | value={(current is null ? "(null)" : current.SourceAppUserModelId)}");
            return await BuildSnapshotsAsync(sessions, current, cancellationToken);
        }
        catch (Exception exception)
        {
            Log($"SessionPanelRefreshException | error={exception.Message}");
            return Array.Empty<LocalMediaSessionSnapshot>();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_sessionManager is not null)
        {
            _sessionManager.SessionsChanged -= SessionManager_SessionsChanged;
            _sessionManager.CurrentSessionChanged -= SessionManager_CurrentSessionChanged;
            _sessionManager = null;
        }

        _sessionManagerGate.Dispose();
    }

    private async Task<GlobalSystemMediaTransportControlsSessionManager> EnsureSessionManagerAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_sessionManager is not null)
        {
            return _sessionManager;
        }

        await _sessionManagerGate.WaitAsync(cancellationToken);
        try
        {
            if (_sessionManager is not null)
            {
                return _sessionManager;
            }

            Log("SessionManagerInit | start");
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (manager is null)
            {
                throw new InvalidOperationException("GSMTC session manager request returned null.");
            }

            manager.SessionsChanged += SessionManager_SessionsChanged;
            manager.CurrentSessionChanged += SessionManager_CurrentSessionChanged;
            _sessionManager = manager;
            Log("SessionManagerInit | success");
            return manager;
        }
        catch (Exception exception)
        {
            Log($"SessionManagerInit | failed | error={exception.Message}");
            throw;
        }
        finally
        {
            _sessionManagerGate.Release();
        }
    }

    private async Task<IReadOnlyList<LocalMediaSessionSnapshot>> BuildSnapshotsAsync(
        IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions,
        GlobalSystemMediaTransportControlsSession? current,
        CancellationToken cancellationToken)
    {
        var snapshots = new List<LocalMediaSessionSnapshot>(sessions.Count);
        foreach (var session in sessions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            snapshots.Add(await BuildSnapshotAsync(session, current, cancellationToken));
        }

        return snapshots;
    }

    private async Task LogSessionSummariesAsync(
        IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions,
        GlobalSystemMediaTransportControlsSession? current,
        CancellationToken cancellationToken,
        string context)
    {
        foreach (var session in sessions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = await BuildSnapshotAsync(session, current, cancellationToken);
            Log(
                $"{context}Session | source={snapshot.SourceAppUserModelId} | isCurrent={snapshot.IsCurrent} | playbackStatus={snapshot.PlaybackStatus} | " +
                $"supports={snapshot.SupportedActions} | title={snapshot.Title} | artist={snapshot.Artist} | album={snapshot.Album}");
        }
    }

    private static async Task<LocalMediaSessionSnapshot> BuildSnapshotAsync(
        GlobalSystemMediaTransportControlsSession session,
        GlobalSystemMediaTransportControlsSession? current,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var source = session.SourceAppUserModelId ?? "(unknown)";
        var playbackInfo = session.GetPlaybackInfo();
        var playbackStatus = playbackInfo?.PlaybackStatus.ToString() ?? "Unknown";
        var controls = playbackInfo?.Controls;

        var supportedActions = controls is null
            ? "(unavailable)"
            :
                $"Next={controls.IsNextEnabled}; Previous={controls.IsPreviousEnabled}; PlayPause={controls.IsPlayPauseToggleEnabled}; Stop={controls.IsStopEnabled}";

        var title = string.Empty;
        var artist = string.Empty;
        var album = string.Empty;

        try
        {
            var mediaProperties = await session.TryGetMediaPropertiesAsync();
            title = mediaProperties?.Title ?? string.Empty;
            artist = mediaProperties?.Artist ?? string.Empty;
            album = mediaProperties?.AlbumTitle ?? string.Empty;
        }
        catch
        {
            title = "(metadata unavailable)";
            artist = string.Empty;
            album = string.Empty;
        }

        return new LocalMediaSessionSnapshot(
            source,
            ReferenceEquals(session, current),
            playbackStatus,
            supportedActions,
            title,
            artist,
            album);
    }

    private void SessionManager_CurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        Log("CurrentSessionChanged");
        SessionsChanged?.Invoke(this, new LocalMediaSessionsChangedEventArgs("CurrentSessionChanged"));
    }

    private void SessionManager_SessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        Log("SessionsChanged");
        SessionsChanged?.Invoke(this, new LocalMediaSessionsChangedEventArgs("SessionsChanged"));
    }

    private void Log(string message)
    {
        _diagnostic?.Invoke($"{DateTimeOffset.Now:O} | LocalMediaSessions | {message}");
    }

    private static async Task<OperationResult> ExecuteOperationAsync(bool supported, Func<Task<bool>> operation, string actionName)
    {
        if (!supported)
        {

            return OperationResult.Fail($"{actionName} not supported by current session");
        }

        var result = await operation();
        return result
            ? OperationResult.Ok($"{actionName} executed")
            : OperationResult.Fail($"{actionName} rejected by selected session");
    }

    private static async Task<OperationResult> ExecutePlayPauseAsync(GlobalSystemMediaTransportControlsSession session, bool supported)
    {
        if (!supported)
        {
            return OperationResult.Fail("PlayPause not supported by current session");
        }

        var result = await session.TryTogglePlayPauseAsync();
        if (!result)
        {
            return OperationResult.Fail("PlayPause rejected by selected session");
        }

        var playbackStatus = session.GetPlaybackInfo()?.PlaybackStatus;
        var statusText = playbackStatus switch
        {
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => "Playing",
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => "Paused",
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped => "Stopped",
            _ => "Toggled"
        };

        return OperationResult.Ok($"PlayPause executed ({statusText})");
    }
}
