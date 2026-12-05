namespace TicketApi.Tests;

internal sealed record CapturedCall(string Subject, string Description, string? CategoryHint);

internal sealed class ScriptedClassifier : ITicketClassifier
{
    private readonly object _gate = new();
    private readonly List<CapturedCall> _calls = [];
    private readonly List<TaskCompletionSource<ClassifierReply>> _pending = [];
    private readonly TaskCompletionSource _first = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _second = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Func<CapturedCall, CancellationToken, Task<ClassifierReply>> _handler;
    private int _callCount;
    private int _cancellations;

    public ScriptedClassifier()
    {
        _handler = (_, _) => Task.FromResult<ClassifierReply>(new ClassifierReply.Recognized(TicketQueue.General));
    }

    public int CallCount
    {
        get
        {
            lock (_gate)
                return _callCount;
        }
    }

    public int CancellationCount => Volatile.Read(ref _cancellations);

    public IReadOnlyList<CapturedCall> Calls
    {
        get
        {
            lock (_gate)
                return _calls.ToArray();
        }
    }

    public void Return(TicketQueue queue)
    {
        lock (_gate)
            _handler = (_, _) => Task.FromResult<ClassifierReply>(new ClassifierReply.Recognized(queue));
    }

    public void Throw(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        lock (_gate)
            _handler = (_, _) => Task.FromException<ClassifierReply>(exception);
    }

    public void ReturnUnrecognized()
    {
        lock (_gate)
            _handler = (_, _) => Task.FromResult<ClassifierReply>(new ClassifierReply.Unrecognized());
    }

    public void Hold()
    {
        lock (_gate)
        {
            _handler = (_, cancellationToken) =>
            {
                var pending = new TaskCompletionSource<ClassifierReply>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_gate)
                    _pending.Add(pending);

                if (cancellationToken.CanBeCanceled)
                {
                    cancellationToken.UnsafeRegister(static state =>
                    {
                        ((TaskCompletionSource<ClassifierReply>)state!).TrySetCanceled();
                    }, pending);
                }

                return pending.Task;
            };
        }
    }

    public void ReturnAfterCancel(TicketQueue lateQueue)
    {
        lock (_gate)
        {
            _handler = (_, cancellationToken) =>
            {
                var done = new TaskCompletionSource<ClassifierReply>(TaskCreationOptions.RunContinuationsAsynchronously);
                cancellationToken.UnsafeRegister(state =>
                {
                    Interlocked.Increment(ref _cancellations);
                    ((TaskCompletionSource<ClassifierReply>)state!).TrySetResult(
                        new ClassifierReply.Recognized(lateQueue));
                }, done);
                return done.Task;
            };
        }
    }

    public void ReleaseAll(ClassifierReply reply)
    {
        TaskCompletionSource<ClassifierReply>[] pending;
        lock (_gate)
        {
            pending = _pending.ToArray();
            _pending.Clear();
        }

        foreach (var item in pending)
            item.TrySetResult(reply);
    }

    public Task WhenCalled(int count)
    {
        lock (_gate)
        {
            if (_callCount >= count)
                return Task.CompletedTask;

            return count switch
            {
                1 => _first.Task,
                2 => _second.Task,
                _ => throw new ArgumentOutOfRangeException(nameof(count))
            };
        }
    }

    public Task<ClassifierReply> ClassifyAsync(
        string subject,
        string description,
        string? categoryHint,
        CancellationToken cancellationToken)
    {
        Func<CapturedCall, CancellationToken, Task<ClassifierReply>> handler;
        var call = new CapturedCall(subject, description, categoryHint);
        lock (_gate)
        {
            _calls.Add(call);
            _callCount++;
            if (_callCount == 1)
                _first.TrySetResult();
            if (_callCount == 2)
                _second.TrySetResult();

            handler = _handler;
        }

        return handler(call, cancellationToken);
    }
}
