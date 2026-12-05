using TicketApi.Domain.Contracts;

namespace TicketApi.Infrastructure.Persistence;

public sealed class InMemoryTicketStore : ITicketStore
{
    private readonly object _mutex = new();
    private readonly Dictionary<Guid, Ticket> _tickets = new();
    private readonly Dictionary<IdempotencySlot, IdempotencyEntry> _idempotency = new();
    private bool _failNextCommit;

    /// <summary>
    /// The next <see cref="CommitCreate"/> throws <see cref="TicketCommitFailedException"/> and writes nothing.
    /// </summary>
    public void FailNextCommit()
    {
        lock (_mutex)
        {
            _failNextCommit = true;
        }
    }

    public void SweepExpired(DateTimeOffset now)
    {
        lock (_mutex)
        {
            List<IdempotencySlot>? expired = null;
            foreach (var pair in _idempotency)
            {
                if (now >= pair.Value.ExpiresAt)
                {
                    expired ??= [];
                    expired.Add(pair.Key);
                }
            }

            if (expired is null)
            {
                return;
            }

            foreach (var slot in expired)
            {
                _idempotency.Remove(slot);
            }
        }
    }

    public Ticket? Find(Guid id)
    {
        lock (_mutex)
        {
            return _tickets.TryGetValue(id, out var ticket) ? ticket : null;
        }
    }

    public ListPage List(
        string? customerId,
        TicketQueue? queue,
        TicketStatus? status,
        int page,
        int pageSize)
    {
        lock (_mutex)
        {
            IEnumerable<Ticket> query = _tickets.Values;
            if (customerId is not null)
            {
                query = query.Where(ticket => string.Equals(ticket.CustomerId, customerId, StringComparison.Ordinal));
            }

            if (queue is not null)
            {
                query = query.Where(ticket => ticket.Queue == queue.Value);
            }

            if (status is not null)
            {
                query = query.Where(ticket => ticket.Status == status.Value);
            }

            var filtered = query
                .OrderByDescending(ticket => ticket.CreatedAt)
                .ThenBy(ticket => ticket.Id.ToString("D"), StringComparer.Ordinal)
                .ToList();

            if (page < 1 || pageSize < 1)
            {
                return new ListPage(Array.Empty<Ticket>(), filtered.Count);
            }

            var skip = (long)(page - 1) * pageSize;
            if (skip >= filtered.Count)
            {
                return new ListPage(Array.Empty<Ticket>(), filtered.Count);
            }

            var items = filtered.Skip((int)skip).Take(pageSize).ToList();
            return new ListPage(items, filtered.Count);
        }
    }

    public IdempotencyHit? FindIdempotency(string customerId, string key, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(customerId);
        ArgumentNullException.ThrowIfNull(key);

        lock (_mutex)
        {
            if (!_idempotency.TryGetValue(new IdempotencySlot(customerId, key), out var entry))
            {
                return null;
            }

            if (now >= entry.ExpiresAt)
            {
                return null;
            }

            return new IdempotencyHit(entry.BodyFingerprint, entry.TicketId, entry.StoredAt, entry.ExpiresAt);
        }
    }

    public void CommitCreate(Ticket ticket, IdempotencyEntry idempotency)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        ArgumentNullException.ThrowIfNull(idempotency);

        lock (_mutex)
        {
            if (_failNextCommit)
            {
                _failNextCommit = false;
                throw new TicketCommitFailedException();
            }

            if (ticket.Id != idempotency.TicketId
                || !string.Equals(ticket.CustomerId, idempotency.CustomerId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The ticket and the idempotency record do not refer to the same create.");
            }

            var slot = new IdempotencySlot(idempotency.CustomerId, idempotency.Key);
            if (_idempotency.TryGetValue(slot, out var existing) && idempotency.StoredAt < existing.ExpiresAt)
            {
                throw new InvalidOperationException("An unexpired idempotency record already exists.");
            }

            if (_tickets.ContainsKey(ticket.Id))
            {
                throw new InvalidOperationException("A ticket with this id already exists.");
            }

            _tickets.Add(ticket.Id, ticket);
            try
            {
                _idempotency[slot] = idempotency;
            }
            catch
            {
                _tickets.Remove(ticket.Id);
                throw;
            }
        }
    }

    public bool TryAdvanceStatus(Guid id, TicketStatus expected, TicketStatus next, DateTimeOffset updatedAt)
    {
        lock (_mutex)
        {
            if (!_tickets.TryGetValue(id, out var current) || current.Status != expected)
            {
                return false;
            }

            _tickets[id] = current with { Status = next, UpdatedAt = updatedAt };
            return true;
        }
    }

    private readonly record struct IdempotencySlot(string CustomerId, string Key);
}

/// <summary>
/// Commit failure whose message is safe to treat as a log sentinel. The message is not ticket data.
/// </summary>
public sealed class TicketCommitFailedException : Exception
{
    public const string DefaultMessage = "The ticket commit failed.";

    public TicketCommitFailedException()
        : base(DefaultMessage)
    {
    }
}
