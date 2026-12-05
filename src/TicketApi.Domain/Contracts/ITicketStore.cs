namespace TicketApi.Domain.Contracts;

public interface ITicketStore
{
    void SweepExpired(DateTimeOffset now);

    Ticket? Find(Guid id);

    ListPage List(
        string? customerId,
        TicketQueue? queue,
        TicketStatus? status,
        int page,
        int pageSize);

    IdempotencyHit? FindIdempotency(string customerId, string key, DateTimeOffset now);

    void CommitCreate(Ticket ticket, IdempotencyEntry idempotency);

    bool TryAdvanceStatus(Guid id, TicketStatus expected, TicketStatus next, DateTimeOffset updatedAt);
}
