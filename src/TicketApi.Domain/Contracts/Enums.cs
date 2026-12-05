namespace TicketApi.Domain.Contracts;

public enum TicketQueue
{
    Payments,
    Shipping,
    Account,
    General
}

public enum TicketStatus
{
    Open,
    InProgress,
    Resolved
}

public enum CallerRole
{
    Customer,
    Agent
}

public enum ClassificationOutcome
{
    Assigned,
    FallbackTimeout,
    FallbackError,
    FallbackInvalid,
    CallerCancelled,
    Replay
}

public enum CreateOutcome
{
    Created,
    Replay,
    IdempotencyConflict,
    Forbidden,
    StoreFailed
}
