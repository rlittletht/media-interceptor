using System.Runtime.InteropServices;
using LocalMediaController.Core;

namespace LocalMediaController;

internal sealed class PandoraHotKeyPlaybackBackend : IPandoraHotKeyPlaybackBackend
{
    private readonly Action<string>? _diagnostic;
    private readonly Func<CancellationToken, IReadOnlyList<PandoraWindowEvaluation>> _discovery;
    private readonly Func<IntPtr, bool> _isWindow;
    private readonly Func<IntPtr, uint, IntPtr, IntPtr, (bool posted, int error)> _postMessage;

    public PandoraHotKeyPlaybackBackend(Action<string>? diagnostic = null)
        : this(
            PandoraWindowDiscovery.Discover,
            hwnd => RawInputInterop.IsWindow(hwnd),
            (hwnd, message, wParam, lParam) =>
            {
                var posted = RawInputInterop.PostMessage(hwnd, message, wParam, lParam);
                var error = posted ? 0 : Marshal.GetLastPInvokeError();
                return (posted, error);
            },
            diagnostic)
    {
    }

    internal PandoraHotKeyPlaybackBackend(
        Func<CancellationToken, IReadOnlyList<PandoraWindowEvaluation>> discovery,
        Func<IntPtr, bool> isWindow,
        Func<IntPtr, uint, IntPtr, IntPtr, (bool posted, int error)> postMessage,
        Action<string>? diagnostic = null)
    {
        _discovery = discovery;
        _isWindow = isWindow;
        _postMessage = postMessage;
        _diagnostic = diagnostic;
    }

    public async Task<OperationResult> ExecuteAsync(MediaAction action, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!AppCommandDiagnostics.TryGetPandoraHotKeyCommand(action, out var hotKeyId, out var virtualKey, out var mappedLParam))
        {
            return OperationResult.Fail(
                $"Pandora backend does not support action {action}",
                BuildPandoraDetails(
                    "UnsupportedPandoraAction",
                    action,
                    commandAttempted: false,
                    commandAccepted: false,
                    candidateCount: null,
                    target: null,
                    hotKeyId: null,
                    lParam: null,
                    postResult: null,
                    nativeError: null));
        }

        var evaluated = _discovery(cancellationToken);
        foreach (var entry in evaluated)
        {
            Log($"PandoraCandidateEvaluation | reason={entry.MatchResult.Reason} | {FormatWindowCandidateDiagnostic(entry.Candidate)}");
        }

        var matchingCandidates = evaluated
            .Where(item => item.MatchResult.IsMatch)
            .Select(item => item.Candidate)
            .ToList();

        if (matchingCandidates.Count == 0)
        {
            return OperationResult.Fail(
                "No compatible media player is available",
                BuildPandoraDetails(
                    "NoPandoraCandidates",
                    action,
                    commandAttempted: false,
                    commandAccepted: false,
                    candidateCount: 0,
                    target: null,
                    hotKeyId,
                    lParam: null,
                    postResult: null,
                    nativeError: null));
        }

        if (matchingCandidates.Count > 1)
        {
            return OperationResult.Fail(
                "Pandora receiver window discovery is ambiguous",
                BuildPandoraDetails(
                    "MultiplePandoraCandidates",
                    action,
                    commandAttempted: false,
                    commandAccepted: false,
                    candidateCount: matchingCandidates.Count,
                    target: null,
                    hotKeyId,
                    lParam: null,
                    postResult: null,
                    nativeError: null));
        }

        var targetCandidate = matchingCandidates[0];
        if (!_isWindow(targetCandidate.Handle))
        {
            return OperationResult.Fail(
                "Pandora candidate window is no longer valid",
                BuildPandoraDetails(
                    "PandoraWindowInvalid",
                    action,
                    commandAttempted: false,
                    commandAccepted: false,
                    candidateCount: 1,
                    target: targetCandidate,
                    hotKeyId,
                    lParam: null,
                    postResult: null,
                    nativeError: null));
        }

        var commandName = action.ToString();
        var wParam = AppCommandDiagnostics.EncodeHotKeyWParam(hotKeyId);
        var lParam = mappedLParam;

        var postResult = await Task.Run(
            () => _postMessage(targetCandidate.Handle, (uint)RawInputInterop.WM_HOTKEY, wParam, lParam),
            cancellationToken);

        if (!postResult.posted)
        {
            return OperationResult.Fail(
                $"Pandora {commandName} request failed (Win32 {postResult.error})",
                BuildPandoraDetails(
                    "PostMessageFailed",
                    action,
                    commandAttempted: true,
                    commandAccepted: false,
                    candidateCount: 1,
                    target: targetCandidate,
                    hotKeyId,
                    lParam,
                    postResult.posted,
                    postResult.error));
        }

        return OperationResult.Ok(
            $"Pandora {commandName} requested",
            BuildPandoraDetails(
                "PandoraWindowMatched",
                action,
                commandAttempted: true,
                commandAccepted: true,
                candidateCount: 1,
                target: targetCandidate,
                hotKeyId,
                lParam,
                postResult.posted,
                postResult.error));
    }

    private static PlaybackExecutionDetails BuildPandoraDetails(
        string selectionReason,
        MediaAction action,
        bool commandAttempted,
        bool commandAccepted,
        int? candidateCount,
        PandoraWindowCandidate? target,
        int? hotKeyId,
        nint? lParam,
        bool? postResult,
        int? nativeError)
    {
        nint? wParam = hotKeyId is null
            ? null
            : AppCommandDiagnostics.EncodeHotKeyWParam(hotKeyId.Value);

        return new PlaybackExecutionDetails(
            PlaybackBackendKind.PandoraHotKey,
            selectionReason,
            action.ToString(),
            commandAttempted,
            commandAccepted,
            commandAccepted ? PlaybackConfirmationKind.RequestedOnly : PlaybackConfirmationKind.None,
            "Pandora",
            null,
            null,
            null,
            null,
            null,
            candidateCount,
            target?.Handle,
            target?.ProcessId,
            wParam,
            lParam,
            postResult,
            nativeError);
    }

    private static string FormatWindowCandidateDiagnostic(PandoraWindowCandidate candidate)
    {
        return $"hwnd=0x{candidate.Handle.ToInt64():X} | process={candidate.ProcessName}({candidate.ProcessId}) | tid={candidate.ThreadId} | class={candidate.ClassName} | caption='{candidate.Title}' | parent=0x{candidate.ParentHandle.ToInt64():X} | owner=0x{candidate.OwnerHandle.ToInt64():X} | child=0x{candidate.FirstChildHandle.ToInt64():X} | style=0x{candidate.WindowStyle:X8} | exStyle=0x{candidate.WindowExStyle:X8} | visible={candidate.IsVisible}";
    }

    private void Log(string message)
    {
        _diagnostic?.Invoke($"{DateTimeOffset.Now:O} | LocalPlayback | {message}");
    }
}
