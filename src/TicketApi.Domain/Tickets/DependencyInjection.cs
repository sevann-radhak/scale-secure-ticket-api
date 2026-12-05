using Microsoft.Extensions.DependencyInjection;
using TicketApi.Domain.Contracts;

namespace TicketApi.Domain.Tickets;

public static class TicketApplicationServiceCollectionExtensions
{
    public static IServiceCollection AddTicketApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<ITicketService, TicketService>();
        return services;
    }
}
