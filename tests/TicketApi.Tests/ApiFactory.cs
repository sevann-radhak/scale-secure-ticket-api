[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace TicketApi.Tests;

internal sealed class ApiFactory : WebApplicationFactory<Program>
{
    private readonly string? _commitExceptionMessage;
    private InMemoryTicketStore? _store;

    public ApiFactory(string? commitExceptionMessage = null)
    {
        _commitExceptionMessage = commitExceptionMessage;
        Clock = new FakeTimeProvider(TestClock.Start);
        Classifier = new ScriptedClassifier();
        Logs = new LogCapture();
        Metrics = new MetricCapture();
        Gate = new CreateGate();
        Metrics.Start();
    }

    public FakeTimeProvider Clock { get; }

    public ScriptedClassifier Classifier { get; }

    public LogCapture Logs { get; }

    public MetricCapture Metrics { get; }

    public CreateGate Gate { get; }

    public CreateGate? StatusAdvanceGate { get; init; }

    public IReadOnlyDictionary<string, string?>? ConfigurationOverrides { get; init; }

    public ITicketStore Storage => Services.GetRequiredService<ITicketStore>();

    public InMemoryTicketStore Store
    {
        get
        {
            _ = Storage;
            return _store ?? throw new InvalidOperationException("The in-memory store was not registered.");
        }
    }

    public void FailNextCommit() => Store.FailNextCommit();

    public HttpClient CreateApiClient()
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = false
        });
        client.Timeout = TestTiming.ClientTimeout;
        return client;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        if (ConfigurationOverrides is not null)
        {
            foreach (var pair in ConfigurationOverrides)
                builder.UseSetting(pair.Key, pair.Value);
        }
        builder.ConfigureLogging(logging =>
        {
            logging.ClearProviders();
            logging.SetMinimumLevel(LogLevel.Trace);
            logging.AddFilter("Microsoft", LogLevel.None);
            logging.AddFilter("System", LogLevel.None);
            logging.AddProvider(Logs);
        });
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);

            services.RemoveAll<ITicketClassifier>();
            services.AddSingleton<ITicketClassifier>(Classifier);

            services.RemoveAll<ITicketStore>();
            services.AddSingleton<InMemoryTicketStore>();
            services.AddSingleton<ITicketStore>(provider =>
            {
                var inner = provider.GetRequiredService<InMemoryTicketStore>();
                _store = inner;
                ITicketStore store = _commitExceptionMessage is null
                    ? inner
                    : new ThrowingTicketStore(inner, _commitExceptionMessage);
                return StatusAdvanceGate is null
                    ? store
                    : new OverlappingStatusStore(store, StatusAdvanceGate);
            });

            services.RemoveAll<ITicketService>();
            services.AddSingleton<TicketService>();
            services.AddSingleton<ITicketService>(provider =>
                new ObservingTicketService(provider.GetRequiredService<TicketService>(), Gate));
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Classifier.ReleaseAll(new ClassifierReply.Recognized(TicketQueue.General));
            Metrics.Dispose();
        }

        base.Dispose(disposing);
    }
}

internal static class TestClock
{
    public static readonly DateTimeOffset Start = new(2026, 12, 4, 15, 0, 0, TimeSpan.Zero);
}

internal static class TestTiming
{
    public static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(20);

    public static readonly TimeSpan ClientTimeout = TimeSpan.FromSeconds(15);

    public static readonly TimeSpan ClassificationBudget = TimeSpan.FromMilliseconds(1500);

    public static readonly TimeSpan IdempotencyLifetime = TimeSpan.FromHours(24);
}

internal sealed class CreateGate
{
    private readonly TaskCompletionSource _two = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _entries;

    public int Entries => Volatile.Read(ref _entries);

    public Task WhenTwoEntered()
    {
        if (Volatile.Read(ref _entries) >= 2)
            return Task.CompletedTask;

        return _two.Task;
    }

    public void Enter()
    {
        if (Interlocked.Increment(ref _entries) >= 2)
            _two.TrySetResult();
    }
}

internal sealed class ObservingTicketService(ITicketService inner, CreateGate gate) : ITicketService
{
    public Task<CreateResult> CreateAsync(CreateCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        gate.Enter();
        return inner.CreateAsync(command, cancellationToken);
    }

    public GetResult Get(Guid id, Caller caller) => inner.Get(id, caller);

    public ListPage List(ListQuery query, Caller caller) => inner.List(query, caller);

    public StatusResult ChangeStatus(Guid id, TicketStatus target, Caller caller) =>
        inner.ChangeStatus(id, target, caller);
}

internal sealed class OverlappingStatusStore(ITicketStore inner, CreateGate gate) : ITicketStore
{
    public void SweepExpired(DateTimeOffset now) => inner.SweepExpired(now);

    public Ticket? Find(Guid id) => inner.Find(id);

    public ListPage List(string? customerId, TicketQueue? queue, TicketStatus? status, int page, int pageSize) =>
        inner.List(customerId, queue, status, page, pageSize);

    public IdempotencyHit? FindIdempotency(string customerId, string key, DateTimeOffset now) =>
        inner.FindIdempotency(customerId, key, now);

    public void CommitCreate(Ticket ticket, IdempotencyEntry idempotency) =>
        inner.CommitCreate(ticket, idempotency);

    public bool TryAdvanceStatus(Guid id, TicketStatus expected, TicketStatus next, DateTimeOffset updatedAt)
    {
        gate.Enter();
        gate.WhenTwoEntered().GetAwaiter().GetResult();
        return inner.TryAdvanceStatus(id, expected, next, updatedAt);
    }
}

internal sealed class ThrowingTicketStore(InMemoryTicketStore inner, string message) : ITicketStore
{
    public void SweepExpired(DateTimeOffset now) => inner.SweepExpired(now);

    public Ticket? Find(Guid id) => inner.Find(id);

    public ListPage List(string? customerId, TicketQueue? queue, TicketStatus? status, int page, int pageSize) =>
        inner.List(customerId, queue, status, page, pageSize);

    public IdempotencyHit? FindIdempotency(string customerId, string key, DateTimeOffset now) =>
        inner.FindIdempotency(customerId, key, now);

    public void CommitCreate(Ticket ticket, IdempotencyEntry idempotency) =>
        throw new InvalidOperationException(message);

    public bool TryAdvanceStatus(Guid id, TicketStatus expected, TicketStatus next, DateTimeOffset updatedAt) =>
        inner.TryAdvanceStatus(id, expected, next, updatedAt);
}
