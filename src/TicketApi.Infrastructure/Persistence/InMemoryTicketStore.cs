using TicketApi.Domain.Contracts;

namespace TicketApi.Infrastructure.Persistence;

public sealed class InMemoryTicketStore : ITicketStore
{
    public void FailNextCommit()
    {
        throw new NotImplementedException();
    }

    public void SweepExpired(DateTimeOffset now)
    {
        throw new NotImplementedException();
    }

    public Ticket? Find(Guid id)
    {
        throw new NotImplementedException();
    }

    public ListPage List(
        string? customerId,
        TicketQueue? queue,
        TicketStatus? status,
        int page,
        int pageSize)
    {
        throw new NotImplementedException();
    }

    public IdempotencyHit? FindIdempotency(string customerId, string key, DateTimeOffset now)
    {
        throw new NotImplementedException();
    }

    public void CommitCreate(Ticket ticket, IdempotencyEntry idempotency)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        ArgumentNullException.ThrowIfNull(idempotency);
        throw new NotImplementedException();
    }

    public bool TryAdvanceStatus(Guid id, TicketStatus expected, TicketStatus next, DateTimeOffset updatedAt)
    {
        throw new NotImplementedException();
    }
}
