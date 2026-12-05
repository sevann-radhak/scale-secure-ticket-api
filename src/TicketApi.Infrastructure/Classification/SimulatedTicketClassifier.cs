using Microsoft.Extensions.Options;
using TicketApi.Domain.Contracts;

namespace TicketApi.Infrastructure.Classification;

public sealed class SimulatedClassificationException : Exception
{
    public SimulatedClassificationException()
        : base("Simulated classification failed.")
    {
    }
}

public sealed class SimulatedTicketClassifier : ITicketClassifier
{
    private readonly TimeProvider _timeProvider;
    private readonly string _mode;
    private readonly TicketQueue _queue;
    private readonly TimeSpan _latency;

    public SimulatedTicketClassifier(IOptions<ClassificationOptions> options, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var value = options.Value;
        if (!value.TryValidate(out var error))
            throw new InvalidOperationException(error);

        _timeProvider = timeProvider;
        _mode = value.Mode;
        _queue = ToQueue(value.Queue);
        _latency = TimeSpan.FromMilliseconds(value.SimulatedLatencyMilliseconds);
    }

    public async Task<ClassifierReply> ClassifyAsync(
        string subject,
        string description,
        string? categoryHint,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(description);
        _ = categoryHint;

        cancellationToken.ThrowIfCancellationRequested();

        if (_mode == ClassificationOptions.HangMode)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, _timeProvider, cancellationToken);
            throw new InvalidOperationException("Classification hang ended without cancellation.");
        }

        if (_latency > TimeSpan.Zero)
            await Task.Delay(_latency, _timeProvider, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        if (_mode == ClassificationOptions.FailMode)
            throw new SimulatedClassificationException();

        return new ClassifierReply.Recognized(_queue);
    }

    private static TicketQueue ToQueue(string queue) => queue switch
    {
        "PAYMENTS" => TicketQueue.Payments,
        "SHIPPING" => TicketQueue.Shipping,
        "ACCOUNT" => TicketQueue.Account,
        "GENERAL" => TicketQueue.General,
        _ => throw new InvalidOperationException(
            "Classification:Queue must be PAYMENTS, SHIPPING, ACCOUNT, or GENERAL.")
    };
}
