namespace TicketApi.Domain.Contracts;

public sealed record Ticket(
    Guid Id,
    string CustomerId,
    string Subject,
    string Description,
    string? CategoryHint,
    TicketQueue Queue,
    TicketStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record Caller(CallerRole Role, string? CustomerId);
