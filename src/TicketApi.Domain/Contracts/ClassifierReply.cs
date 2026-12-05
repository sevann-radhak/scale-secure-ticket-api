namespace TicketApi.Domain.Contracts;

public abstract record ClassifierReply
{
    private ClassifierReply()
    {
    }

    public sealed record Recognized(TicketQueue Queue) : ClassifierReply;

    public sealed record Unrecognized : ClassifierReply;
}
