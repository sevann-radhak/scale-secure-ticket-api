namespace TicketApi.Domain.Contracts;

public sealed record IdempotencyEntry(
    string CustomerId,
    string Key,
    string BodyFingerprint,
    Guid TicketId,
    DateTimeOffset StoredAt,
    DateTimeOffset ExpiresAt);

public sealed record IdempotencyHit(
    string BodyFingerprint,
    Guid TicketId,
    DateTimeOffset StoredAt,
    DateTimeOffset ExpiresAt);
