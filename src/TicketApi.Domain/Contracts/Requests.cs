namespace TicketApi.Domain.Contracts;

public sealed record CreateCommand(
    Caller Caller,
    string IdempotencyKey,
    string Subject,
    string Description,
    string? BodyCustomerId,
    string? CategoryHint);

public sealed record ListQuery(
    TicketQueue? Queue,
    TicketStatus? Status,
    int Page,
    int PageSize);

public sealed record ListPage(IReadOnlyList<Ticket> Items, int TotalCount);
