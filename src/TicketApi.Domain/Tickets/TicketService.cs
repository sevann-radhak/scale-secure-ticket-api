using TicketApi.Domain.Contracts;

namespace TicketApi.Domain.Tickets;

public sealed class TicketService : ITicketService
{
    public TicketService(ITicketStore store, ITicketClassifier classifier, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(classifier);
        ArgumentNullException.ThrowIfNull(clock);
    }

    public Task<CreateResult> CreateAsync(CreateCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();
        throw new NotImplementedException();
    }

    public GetResult Get(Guid id, Caller caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        throw new NotImplementedException();
    }

    public ListPage List(ListQuery query, Caller caller)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(caller);
        throw new NotImplementedException();
    }

    public StatusResult ChangeStatus(Guid id, TicketStatus target, Caller caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        throw new NotImplementedException();
    }
}
