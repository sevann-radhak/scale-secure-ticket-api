using System.Diagnostics;
using System.Diagnostics.Metrics;
using TicketApi.Domain.Contracts;

namespace TicketApi.Domain.Tickets;

public sealed class TicketService : ITicketService
{
    private static readonly TimeSpan IdempotencyLifetime = TimeSpan.FromHours(24);
    private static readonly TimeSpan CreateDeadline = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ClassifierBudget = TimeSpan.FromMilliseconds(1500);
    private static readonly Meter Meter = new("SupportTickets");
    private static readonly Histogram<double> ClassificationLatency = Meter.CreateHistogram<double>(
        "support_tickets.classification.latency",
        unit: "ms");

    private readonly ITicketStore _store;
    private readonly ITicketClassifier _classifier;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private readonly Dictionary<FlightKey, Flight> _flights = new();

    public TicketService(ITicketStore store, ITicketClassifier classifier, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(classifier);
        ArgumentNullException.ThrowIfNull(clock);
        _store = store;
        _classifier = classifier;
        _clock = clock;
    }

    public async Task<CreateResult> CreateAsync(CreateCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        ArgumentNullException.ThrowIfNull(command.IdempotencyKey);
        ArgumentNullException.ThrowIfNull(command.Subject);
        ArgumentNullException.ThrowIfNull(command.Description);

        if (command.Caller.Role != CallerRole.Customer)
        {
            return Forbidden();
        }

        var customerId = command.Caller.CustomerId;
        if (string.IsNullOrEmpty(customerId))
        {
            return Forbidden();
        }

        if (command.BodyCustomerId is not null
            && !string.Equals(command.BodyCustomerId, customerId, StringComparison.Ordinal))
        {
            return Forbidden();
        }
        var arrived = _clock.GetUtcNow();
        var flightKey = new FlightKey(customerId, command.IdempotencyKey);
        Flight? flight = null;
        try
        {
            flight = Join(flightKey);
            return await ParticipateAsync(flight, command, customerId, arrived, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (flight is not null)
            {
                Leave(flightKey, flight);
            }
        }
    }

    public GetResult Get(Guid id, Caller caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var ticket = _store.Find(id);
        if (caller.Role == CallerRole.Agent)
        {
            return ticket is null ? new GetResult.Hidden() : new GetResult.Visible(ticket);
        }

        if (ticket is null || !string.Equals(ticket.CustomerId, caller.CustomerId, StringComparison.Ordinal))
        {
            return new GetResult.Hidden();
        }

        return new GetResult.Visible(ticket);
    }

    public ListPage List(ListQuery query, Caller caller)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(caller);
        if (caller.Role == CallerRole.Customer)
        {
            if (string.IsNullOrEmpty(caller.CustomerId))
            {
                return new ListPage(Array.Empty<Ticket>(), 0);
            }

            return _store.List(caller.CustomerId, query.Queue, query.Status, query.Page, query.PageSize);
        }

        return _store.List(null, query.Queue, query.Status, query.Page, query.PageSize);
    }

    public StatusResult ChangeStatus(Guid id, TicketStatus target, Caller caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var ticket = _store.Find(id);
        if (caller.Role == CallerRole.Customer)
        {
            if (ticket is null || !string.Equals(ticket.CustomerId, caller.CustomerId, StringComparison.Ordinal))
            {
                return new StatusResult.Hidden();
            }

            return new StatusResult.Forbidden();
        }

        if (ticket is null)
        {
            return new StatusResult.Hidden();
        }

        if (!IsNextStatus(ticket.Status, target))
        {
            return new StatusResult.Conflict();
        }

        var updatedAt = _clock.GetUtcNow();
        if (!_store.TryAdvanceStatus(id, ticket.Status, target, updatedAt))
        {
            return new StatusResult.Conflict();
        }

        return new StatusResult.Updated(ticket with { Status = target, UpdatedAt = updatedAt });
    }

    private async Task<CreateResult> ParticipateAsync(
        Flight flight,
        CreateCommand command,
        string customerId,
        DateTimeOffset arrived,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            Task<Settlement>? done = null;
            Task<bool>? pulse = null;
            var lead = false;
            Settlement? ready = null;
            lock (_gate)
            {
                if (flight.Phase == Phase.Completed)
                {
                    ready = flight.Settlement;
                }
                else if (flight.Phase == Phase.Idle)
                {
                    flight.Phase = Phase.Running;
                    lead = true;
                }
                else
                {
                    done = flight.Done.Task;
                    pulse = flight.Pulse.Task;
                }
            }

            if (ready is not null)
            {
                return Interpret(ready, command);
            }

            if (lead)
            {
                return await RunAsLeaderAsync(flight, command, customerId, arrived, cancellationToken).ConfigureAwait(false);
            }

            if (done is null || pulse is null)
            {
                throw new InvalidOperationException("Create flight waiter has no signal.");
            }

            var winner = await Task.WhenAny(done, pulse).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (ReferenceEquals(winner, done))
            {
                return Interpret(await done!.ConfigureAwait(false), command);
            }
        }
    }

    private async Task<CreateResult> RunAsLeaderAsync(
        Flight flight,
        CreateCommand command,
        string customerId,
        DateTimeOffset arrived,
        CancellationToken cancellationToken)
    {
        try
        {
            var now = _clock.GetUtcNow();
            _store.SweepExpired(now);
            var fingerprint = BodyFingerprint.Compute(command.Subject, command.Description, command.CategoryHint);
            var hit = _store.FindIdempotency(customerId, command.IdempotencyKey, now);
            if (hit is not null)
            {
                Publish(flight, new Settlement.Stored(hit.BodyFingerprint, hit.TicketId));
                return Interpret(new Settlement.Stored(hit.BodyFingerprint, hit.TicketId), command);
            }

            var decision = await DecideClassificationAsync(command, arrived + CreateDeadline, cancellationToken)
                .ConfigureAwait(false);
            if (decision.CallerCancelled || cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            var committedAt = _clock.GetUtcNow();
            var ticket = new Ticket(
                Guid.NewGuid(),
                customerId,
                command.Subject,
                command.Description,
                command.CategoryHint,
                decision.Queue,
                TicketStatus.Open,
                committedAt,
                committedAt);
            var entry = new IdempotencyEntry(
                customerId,
                command.IdempotencyKey,
                fingerprint,
                ticket.Id,
                committedAt,
                committedAt + IdempotencyLifetime);

            _store.CommitCreate(ticket, entry);
            Publish(flight, new Settlement.Stored(fingerprint, ticket.Id));
            return new CreateResult(
                CreateOutcome.Created,
                ticket,
                decision.Outcome,
                decision.Latency,
                null,
                null);
        }
        catch (OperationCanceledException)
        {
            ReleaseLeader(flight);
            throw;
        }
        catch (Exception exception)
        {
            var failed = Failed(exception);
            Publish(flight, failed);
            return StoreFailed(failed);
        }
    }

    private async Task<LeaderDecision> DecideClassificationAsync(
        CreateCommand command,
        DateTimeOffset deadline,
        CancellationToken callerToken)
    {
        if (callerToken.IsCancellationRequested)
        {
            Record(ClassificationOutcome.CallerCancelled, TimeSpan.Zero);
            return LeaderDecision.Cancelled(TimeSpan.Zero);
        }

        var remaining = deadline - _clock.GetUtcNow();
        if (remaining <= TimeSpan.Zero)
        {
            Record(ClassificationOutcome.FallbackTimeout, TimeSpan.Zero);
            return LeaderDecision.Fallback(ClassificationOutcome.FallbackTimeout, TimeSpan.Zero);
        }

        var budget = remaining < ClassifierBudget ? remaining : ClassifierBudget;
        var started = _clock.GetUtcNow();
        using var timeoutSource = new CancellationTokenSource(budget, _clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeoutSource.Token, callerToken);
        var timeoutTask = Task.Delay(budget, _clock, timeoutSource.Token);
        var classifyTask = _classifier.ClassifyAsync(
            command.Subject,
            command.Description,
            command.CategoryHint,
            linked.Token);
        Observe(classifyTask);

        Task winner;
        try
        {
            winner = await Task.WhenAny(classifyTask, timeoutTask).WaitAsync(callerToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (callerToken.IsCancellationRequested)
        {
            var latency = ElapsedSince(started);
            Record(ClassificationOutcome.CallerCancelled, latency);
            return LeaderDecision.Cancelled(latency);
        }

        if (callerToken.IsCancellationRequested)
        {
            var latency = ElapsedSince(started);
            Record(ClassificationOutcome.CallerCancelled, latency);
            return LeaderDecision.Cancelled(latency);
        }

        if (ReferenceEquals(winner, classifyTask) && classifyTask.IsCompletedSuccessfully)
        {
            return FinishWithReply(classifyTask.Result, started);
        }

        if (ReferenceEquals(winner, classifyTask) && classifyTask.IsFaulted && !timeoutSource.IsCancellationRequested)
        {
            _ = classifyTask.Exception;
            var failed = ElapsedSince(started);
            Record(ClassificationOutcome.FallbackError, failed);
            return LeaderDecision.Fallback(ClassificationOutcome.FallbackError, failed);
        }

        if (!timeoutSource.IsCancellationRequested)
        {
            timeoutSource.Cancel();
        }

        var timedOut = ElapsedSince(started);
        Record(ClassificationOutcome.FallbackTimeout, timedOut);
        return LeaderDecision.Fallback(ClassificationOutcome.FallbackTimeout, timedOut);
    }

    private LeaderDecision FinishWithReply(ClassifierReply? reply, DateTimeOffset started)
    {
        var latency = ElapsedSince(started);
        if (reply is ClassifierReply.Recognized recognized && Enum.IsDefined(recognized.Queue))
        {
            Record(ClassificationOutcome.Assigned, latency);
            return new LeaderDecision(false, recognized.Queue, ClassificationOutcome.Assigned, latency);
        }

        Record(ClassificationOutcome.FallbackInvalid, latency);
        return LeaderDecision.Fallback(ClassificationOutcome.FallbackInvalid, latency);
    }

    private CreateResult Interpret(Settlement settlement, CreateCommand command)
    {
        if (settlement is Settlement.Failed failed)
        {
            return StoreFailed(failed);
        }

        var stored = (Settlement.Stored)settlement;
        var fingerprint = BodyFingerprint.Compute(command.Subject, command.Description, command.CategoryHint);
        if (!string.Equals(fingerprint, stored.Fingerprint, StringComparison.Ordinal))
        {
            return new CreateResult(CreateOutcome.IdempotencyConflict, null, null, TimeSpan.Zero, null, null);
        }

        var ticket = _store.Find(stored.TicketId);
        if (ticket is null)
        {
            return new CreateResult(
                CreateOutcome.StoreFailed,
                null,
                null,
                TimeSpan.Zero,
                typeof(InvalidOperationException).FullName,
                null);
        }

        return new CreateResult(CreateOutcome.Replay, ticket, ClassificationOutcome.Replay, TimeSpan.Zero, null, null);
    }

    private Flight Join(FlightKey key)
    {
        lock (_gate)
        {
            if (!_flights.TryGetValue(key, out var flight) || flight.Phase == Phase.Completed)
            {
                flight = new Flight();
                _flights[key] = flight;
            }

            flight.Inside++;
            return flight;
        }
    }

    private void Leave(FlightKey key, Flight flight)
    {
        lock (_gate)
        {
            flight.Inside--;
            if (flight.Inside <= 0
                && _flights.TryGetValue(key, out var current)
                && ReferenceEquals(current, flight))
            {
                _flights.Remove(key);
            }
        }
    }

    private void Publish(Flight flight, Settlement settlement)
    {
        lock (_gate)
        {
            if (flight.Phase == Phase.Completed)
            {
                return;
            }

            flight.Settlement = settlement;
            flight.Phase = Phase.Completed;
            flight.Done.TrySetResult(settlement);
            Signal(flight);
        }
    }

    private void ReleaseLeader(Flight flight)
    {
        lock (_gate)
        {
            if (flight.Phase != Phase.Running)
            {
                return;
            }

            flight.Phase = Phase.Idle;
            Signal(flight);
        }
    }

    private static void Signal(Flight flight)
    {
        var pending = flight.Pulse;
        flight.Pulse = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending.TrySetResult(true);
    }

    private TimeSpan ElapsedSince(DateTimeOffset started)
    {
        var elapsed = _clock.GetUtcNow() - started;
        return elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed;
    }

    private static void Record(ClassificationOutcome outcome, TimeSpan latency)
    {
        var tag = outcome switch
        {
            ClassificationOutcome.Assigned => "assigned",
            ClassificationOutcome.FallbackTimeout => "fallback_timeout",
            ClassificationOutcome.FallbackError => "fallback_error",
            ClassificationOutcome.FallbackInvalid => "fallback_invalid",
            ClassificationOutcome.CallerCancelled => "caller_cancelled",
            _ => throw new ArgumentOutOfRangeException(nameof(outcome))
        };

        var tags = new TagList { { "result", tag } };
        ClassificationLatency.Record(latency.TotalMilliseconds, tags);
    }

    private static void Observe(Task task)
    {
        _ = task.ContinueWith(
            static completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static bool IsNextStatus(TicketStatus current, TicketStatus target)
    {
        return (current == TicketStatus.Open && target == TicketStatus.InProgress)
            || (current == TicketStatus.InProgress && target == TicketStatus.Resolved);
    }

    private static CreateResult Forbidden()
    {
        return new CreateResult(CreateOutcome.Forbidden, null, null, TimeSpan.Zero, null, null);
    }

    private static CreateResult StoreFailed(Settlement.Failed failed)
    {
        return new CreateResult(
            CreateOutcome.StoreFailed,
            null,
            null,
            TimeSpan.Zero,
            failed.ExceptionType,
            failed.StackTrace);
    }

    private static Settlement.Failed Failed(Exception exception)
    {
        return new Settlement.Failed(exception.GetType().FullName ?? exception.GetType().Name, exception.StackTrace);
    }

    private readonly record struct LeaderDecision(
        bool CallerCancelled,
        TicketQueue Queue,
        ClassificationOutcome Outcome,
        TimeSpan Latency)
    {
        public static LeaderDecision Cancelled(TimeSpan latency)
        {
            return new LeaderDecision(true, TicketQueue.General, ClassificationOutcome.CallerCancelled, latency);
        }

        public static LeaderDecision Fallback(ClassificationOutcome outcome, TimeSpan latency)
        {
            return new LeaderDecision(false, TicketQueue.General, outcome, latency);
        }
    }

    private enum Phase
    {
        Idle,
        Running,
        Completed
    }

    private readonly record struct FlightKey(string CustomerId, string IdempotencyKey);

    // One leader classifies a customer/key pair. A cancelled leader promotes a waiter instead of completing the flight.
    private sealed class Flight
    {
        public Phase Phase { get; set; } = Phase.Idle;

        public int Inside { get; set; }

        public Settlement? Settlement { get; set; }

        public TaskCompletionSource<Settlement> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<bool> Pulse { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private abstract record Settlement
    {
        private Settlement()
        {
        }

        public sealed record Stored(string Fingerprint, Guid TicketId) : Settlement;

        public sealed record Failed(string? ExceptionType, string? StackTrace) : Settlement;
    }
}
