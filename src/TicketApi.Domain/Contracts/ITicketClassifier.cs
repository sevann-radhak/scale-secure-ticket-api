namespace TicketApi.Domain.Contracts;

public interface ITicketClassifier
{
    Task<ClassifierReply> ClassifyAsync(
        string subject,
        string description,
        string? categoryHint,
        CancellationToken cancellationToken);
}
