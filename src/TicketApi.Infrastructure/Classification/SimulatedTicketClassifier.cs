using Microsoft.Extensions.Options;
using TicketApi.Domain.Contracts;

namespace TicketApi.Infrastructure.Classification;

public sealed class SimulatedTicketClassifier : ITicketClassifier
{
    public SimulatedTicketClassifier(IOptions<ClassificationOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
    }

    public Task<ClassifierReply> ClassifyAsync(
        string subject,
        string description,
        string? categoryHint,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        throw new NotImplementedException();
    }
}
