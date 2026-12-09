using System.Collections.Concurrent;
using System.Diagnostics;

namespace LocalMediaController.Core;

public interface IShortcutProcessLauncher
{
    ShortcutLaunchResult Launch(string commandLine);
}

public readonly record struct ShortcutLaunchResult(bool Started, int? ProcessId, string? Error);

public enum ShortcutCommandDispatchStage
{
    DispatcherReceived,
    CommandDequeued,
    ProcessLaunchAttempted,
    ProcessLaunchSucceeded,
    ProcessLaunchFailed
}

public readonly record struct ShortcutCommandDispatchEvent(
    string CorrelationId,
    string Shortcut,
    string Command,
    ShortcutCommandDispatchStage Stage,
    int? ProcessId,
    string? Error);

public sealed class DefaultShortcutProcessLauncher : IShortcutProcessLauncher
{
    public ShortcutLaunchResult Launch(string commandLine)
    {
        if (!ShortcutCommandLineParser.TryParse(commandLine, out var executable, out var arguments, out var parseError))
        {
            return new ShortcutLaunchResult(false, null, parseError);
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = false,
                CreateNoWindow = true,
                Arguments = arguments
            };

            var process = Process.Start(startInfo);
            if (process is null)
            {
                return new ShortcutLaunchResult(false, null, "Process.Start returned null.");
            }

            return new ShortcutLaunchResult(true, process.Id, null);
        }
        catch (Exception exception)
        {
            return new ShortcutLaunchResult(false, null, exception.Message);
        }
    }
}

public static class ShortcutCommandLineParser
{
    public static bool TryParse(string? commandLine, out string executable, out string arguments, out string error)
    {
        executable = string.Empty;
        arguments = string.Empty;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(commandLine))
        {
            error = "Command cannot be empty.";
            return false;
        }

        var input = commandLine.Trim();
        if (input.StartsWith('"'))
        {
            var endQuote = FindClosingQuote(input, 1);
            if (endQuote < 0)
            {
                error = "Unterminated quoted executable path.";
                return false;
            }

            executable = input[1..endQuote];
            arguments = input[(endQuote + 1)..].TrimStart();
            return executable.Length > 0;
        }

        var firstSpace = input.IndexOf(' ');
        if (firstSpace < 0)
        {
            executable = input;
            arguments = string.Empty;
            return true;
        }

        executable = input[..firstSpace];
        arguments = input[(firstSpace + 1)..].TrimStart();
        return executable.Length > 0;
    }

    private static int FindClosingQuote(string text, int start)
    {
        var escaped = false;
        for (var index = start; index < text.Length; index++)
        {
            var c = text[index];
            if (c == '\\')
            {
                escaped = !escaped;
                continue;
            }

            if (c == '"' && !escaped)
            {
                return index;
            }

            escaped = false;
        }

        return -1;
    }
}

public sealed class ShortcutCommandDispatcher : IDisposable
{
    private readonly IShortcutProcessLauncher _launcher;
    private readonly Action<string> _diagnostic;
    private readonly Action<ShortcutCommandDispatchEvent>? _eventSink;
    private readonly BlockingCollection<(string CorrelationId, string Shortcut, string Command)> _queue = new();
    private readonly Task _worker;
    private bool _disposed;

    public ShortcutCommandDispatcher(IShortcutProcessLauncher launcher, Action<string> diagnostic, Action<ShortcutCommandDispatchEvent>? eventSink = null)
    {
        _launcher = launcher;
        _diagnostic = diagnostic;
        _eventSink = eventSink;
        _worker = Task.Run(ProcessLoop);
    }

    public bool TryQueue(string shortcutDisplayName, string command, string correlationId)
    {
        if (_disposed)
        {
            return false;
        }

        try
        {
            if (_queue.IsAddingCompleted)
            {
                return false;
            }

            _queue.Add((correlationId, shortcutDisplayName, command));
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        _diagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=DispatcherReceived | correlationId={correlationId} | shortcut={shortcutDisplayName} | command={command}");
        _diagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=CommandQueued | correlationId={correlationId} | shortcut={shortcutDisplayName} | command={command}");
        _eventSink?.Invoke(new ShortcutCommandDispatchEvent(correlationId, shortcutDisplayName, command, ShortcutCommandDispatchStage.DispatcherReceived, null, null));
        return true;
    }

    private void ProcessLoop()
    {
        foreach (var item in _queue.GetConsumingEnumerable())
        {
            _diagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=CommandDequeued | correlationId={item.CorrelationId} | shortcut={item.Shortcut} | command={item.Command}");
            _eventSink?.Invoke(new ShortcutCommandDispatchEvent(item.CorrelationId, item.Shortcut, item.Command, ShortcutCommandDispatchStage.CommandDequeued, null, null));

            _diagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=ProcessLaunchAttempted | correlationId={item.CorrelationId} | shortcut={item.Shortcut} | command={item.Command}");
            _eventSink?.Invoke(new ShortcutCommandDispatchEvent(item.CorrelationId, item.Shortcut, item.Command, ShortcutCommandDispatchStage.ProcessLaunchAttempted, null, null));
            var result = _launcher.Launch(item.Command);
            if (result.Started)
            {
                _diagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=ProcessLaunchSucceeded | correlationId={item.CorrelationId} | shortcut={item.Shortcut} | processId={result.ProcessId?.ToString() ?? "(null)"}");
                _eventSink?.Invoke(new ShortcutCommandDispatchEvent(item.CorrelationId, item.Shortcut, item.Command, ShortcutCommandDispatchStage.ProcessLaunchSucceeded, result.ProcessId, null));
            }
            else
            {
                _diagnostic($"{DateTimeOffset.Now:O} | ShortcutCommand | stage=ProcessLaunchFailed | correlationId={item.CorrelationId} | shortcut={item.Shortcut} | error={result.Error ?? "UnknownError"}");
                _eventSink?.Invoke(new ShortcutCommandDispatchEvent(item.CorrelationId, item.Shortcut, item.Command, ShortcutCommandDispatchStage.ProcessLaunchFailed, null, result.Error));
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _queue.CompleteAdding();
        _worker.Wait(TimeSpan.FromSeconds(2));
        _queue.Dispose();
    }
}
