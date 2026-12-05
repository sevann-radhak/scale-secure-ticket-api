namespace TicketApi.Domain.Contracts;

public interface ITicketService
{
    Task<CreateResult> CreateAsync(CreateCommand command, CancellationToken cancellationToken);

    GetResult Get(Guid id, Caller caller);

    ListPage List(ListQuery query, Caller caller);

    StatusResult ChangeStatus(Guid id, TicketStatus target, Caller caller);
}
