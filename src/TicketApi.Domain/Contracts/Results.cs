namespace TicketApi.Domain.Contracts;

public sealed record CreateResult(
    CreateOutcome Outcome,
    Ticket? Ticket,
    ClassificationOutcome? Classification,
    TimeSpan ClassificationLatency,
    string? ExceptionType,
    string? StackTrace);

public abstract record GetResult
{
    private GetResult()
    {
    }

    public sealed record Visible(Ticket Ticket) : GetResult;

    public sealed record Hidden : GetResult;
}

public abstract record StatusResult
{
    private StatusResult()
    {
    }

    public sealed record Updated(Ticket Ticket) : StatusResult;

    public sealed record Hidden : StatusResult;

    public sealed record Forbidden : StatusResult;

    public sealed record Conflict : StatusResult;
}
