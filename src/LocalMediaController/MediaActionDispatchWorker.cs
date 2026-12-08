using System.Threading.Channels;
using LocalMediaController.Core;

namespace LocalMediaController;

internal sealed class MediaActionDispatchWorker : IDisposable
{
    private readonly ILocalMediaActionDispatcher _dispatcher;
    private readonly Func<DispatchContext> _contextProvider;
    private readonly Action<string> _status;
    private readonly Action<string> _diagnostic;
    private readonly Action<MediaActionRequest, DispatchContext, DispatchExecutionResult>? _onExecutionCompleted;
    private readonly Channel<MediaActionRequest> _channel;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Task _loop;

    public MediaActionDispatchWorker(
        ILocalMediaActionDispatcher dispatcher,
        Func<DispatchContext> contextProvider,
        Action<string> status,
        Action<string> diagnostic,
        Action<MediaActionRequest, DispatchContext, DispatchExecutionResult>? onExecutionCompleted = null)
    {
        _dispatcher = dispatcher;
        _contextProvider = contextProvider;
        _status = status;
        _diagnostic = diagnostic;
        _onExecutionCompleted = onExecutionCompleted;
        _channel = Channel.CreateUnbounded<MediaActionRequest>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });
        _loop = Task.Run(ProcessLoopAsync);
    }

    public bool TryEnqueue(MediaActionRequest request)
    {
        var accepted = _channel.Writer.TryWrite(request);
        _diagnostic(
            $"{DateTimeOffset.Now:O} | LocalActionDispatch | stage={(accepted ? "QueueAccepted" : "QueueRejected")} | source={request.Source} | action={request.Action} | release={request.IsRelease} | signature={request.Signature}");
        return accepted;
    }

    private async Task ProcessLoopAsync()
    {
        try
        {
            await foreach (var request in _channel.Reader.ReadAllAsync(_cancellation.Token))
            {
                _diagnostic(
                    $"{DateTimeOffset.Now:O} | LocalActionDispatch | stage=Dequeued | source={request.Source} | action={request.Action} | release={request.IsRelease} | signature={request.Signature}");

                var context = _contextProvider();
                _diagnostic(
                    $"{DateTimeOffset.Now:O} | LocalActionDispatch | stage=PolicyEvaluated | source={request.Source} | action={request.Action} | localEnabled={context.EnableLocalMediaActions} | suppressionEnabled={context.SuppressionEnabled} | isRdpForeground={context.IsRdpForeground} | interceptionEligible={context.IsInterceptionEligible} | interceptionReason={context.InterceptionReason} | reason={MediaActionDispatchPolicy.Evaluate(request, context).Reason}");

                _diagnostic(
                    $"{DateTimeOffset.Now:O} | LocalActionDispatch | stage=ExecutionStarted | source={request.Source} | action={request.Action}");
                var execution = await _dispatcher.DispatchAsync(request, context, _cancellation.Token);
                _diagnostic(
                    $"{DateTimeOffset.Now:O} | LocalActionDispatch | stage=ExecutionCompleted | source={request.Source} | action={request.Action} | attempted={execution.Attempted} | executed={execution.Executed} | reason={execution.Reason} | result={execution.Result.Message}");
                _onExecutionCompleted?.Invoke(request, context, execution);

                if (!execution.Executed && execution.Attempted)
                {
                    _status($"Local action {request.Action} not executed: {execution.Result.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            _status($"Local action dispatcher stopped: {exception.Message}");
        }
    }

    public void Dispose()
    {
        _channel.Writer.TryComplete();
        _cancellation.Cancel();
        try
        {
            _loop.Wait(TimeSpan.FromSeconds(1));
        }
        catch
        {
        }

        _cancellation.Dispose();
    }
}
