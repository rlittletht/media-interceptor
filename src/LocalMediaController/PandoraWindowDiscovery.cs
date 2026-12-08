using System.Diagnostics;
using LocalMediaController.Core;

namespace LocalMediaController;

internal readonly record struct PandoraWindowCandidate(
    IntPtr Handle,
    string Title,
    string ProcessName,
    int ProcessId,
    uint ThreadId,
    string ClassName,
    bool IsVisible,
    IntPtr ParentHandle,
    IntPtr OwnerHandle,
    IntPtr FirstChildHandle,
    uint WindowStyle,
    uint WindowExStyle);

internal readonly record struct PandoraWindowEvaluation(
    PandoraWindowCandidate Candidate,
    PandoraWindowMatchResult MatchResult);

internal static class PandoraWindowDiscovery
{
    public static IReadOnlyList<PandoraWindowEvaluation> Discover(CancellationToken cancellationToken)
    {
        var candidates = EnumeratePandoraWindows(cancellationToken);
        return candidates
            .Select(candidate =>
            {
                var matchInput = new PandoraWindowMatchInput(
                    candidate.ProcessName,
                    candidate.ClassName,
                    candidate.Title,
                    candidate.OwnerHandle != IntPtr.Zero,
                    candidate.FirstChildHandle != IntPtr.Zero,
                    candidate.WindowStyle,
                    candidate.WindowExStyle);
                var matchResult = AppCommandDiagnostics.EvaluatePandoraHotKeyWindowCandidate(matchInput);
                return new PandoraWindowEvaluation(candidate, matchResult);
            })
            .ToList();
    }

    private static List<PandoraWindowCandidate> EnumeratePandoraWindows(CancellationToken cancellationToken)
    {
        var candidates = new List<PandoraWindowCandidate>();
        var visited = new HashSet<IntPtr>();

        void TryAddPandoraWindow(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero || !visited.Add(hWnd))
            {
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var threadId = RawInputInterop.GetWindowThreadProcessId(hWnd, out var processIdValue);
                var processId = (int)processIdValue;
                var processName = ResolveProcessName(processId);
                if (!string.Equals(processName, "Pandora", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                var title = ReadWindowTitle(hWnd);
                var className = ReadWindowClassName(hWnd);
                var parent = RawInputInterop.GetParent(hWnd);
                var owner = RawInputInterop.GetWindow(hWnd, RawInputInterop.GW_OWNER);
                var firstChild = RawInputInterop.GetWindow(hWnd, RawInputInterop.GW_CHILD);
                var style = ReadWindowLongStyleBits(hWnd, RawInputInterop.GWL_STYLE);
                var exStyle = ReadWindowLongStyleBits(hWnd, RawInputInterop.GWL_EXSTYLE);
                var isVisible = RawInputInterop.IsWindowVisible(hWnd);

                candidates.Add(new PandoraWindowCandidate(
                    hWnd,
                    title,
                    processName,
                    processId,
                    threadId,
                    className,
                    isVisible,
                    parent,
                    owner,
                    firstChild,
                    style,
                    exStyle));
            }
            catch
            {
            }
        }

        RawInputInterop.EnumWindows((hWnd, _) =>
        {
            TryAddPandoraWindow(hWnd);
            RawInputInterop.EnumChildWindows(hWnd, (child, _) =>
            {
                TryAddPandoraWindow(child);
                return true;
            }, IntPtr.Zero);
            return true;
        }, IntPtr.Zero);

        var messageWindow = RawInputInterop.FindWindowEx(RawInputInterop.HWND_MESSAGE, IntPtr.Zero, null, null);
        while (messageWindow != IntPtr.Zero)
        {
            TryAddPandoraWindow(messageWindow);
            messageWindow = RawInputInterop.FindWindowEx(RawInputInterop.HWND_MESSAGE, messageWindow, null, null);
        }

        return candidates
            .OrderBy(candidate => candidate.ProcessId)
            .ThenBy(candidate => candidate.Handle.ToInt64())
            .ToList();
    }

    private static string ReadWindowTitle(IntPtr hwnd)
    {
        var titleLength = RawInputInterop.GetWindowTextLength(hwnd);
        var titleBuffer = new char[Math.Max(titleLength + 1, 1)];
        _ = RawInputInterop.GetWindowText(hwnd, titleBuffer, titleBuffer.Length);
        return new string(titleBuffer).TrimEnd('\0');
    }

    private static string ReadWindowClassName(IntPtr hwnd)
    {
        var classBuffer = new char[256];
        var classLength = RawInputInterop.GetClassName(hwnd, classBuffer, classBuffer.Length);
        return classLength > 0
            ? new string(classBuffer, 0, classLength)
            : "(unknown)";
    }

    private static uint ReadWindowLongStyleBits(IntPtr hwnd, int index)
    {
        return unchecked((uint)RawInputInterop.GetWindowLongPtr(hwnd, index).ToInt64());
    }

    private static string ResolveProcessName(int processId)
    {
        if (processId <= 0)
        {
            return "(unknown)";
        }

        try
        {
            return Process.GetProcessById(processId).ProcessName;
        }
        catch
        {
            return "(unknown)";
        }
    }
}
