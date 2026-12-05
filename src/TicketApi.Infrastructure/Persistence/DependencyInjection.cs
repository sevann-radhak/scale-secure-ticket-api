using Microsoft.Extensions.DependencyInjection;
using TicketApi.Domain.Contracts;

namespace TicketApi.Infrastructure.Persistence;

public static class TicketPersistenceServiceCollectionExtensions
{
    public static IServiceCollection AddTicketPersistence(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<ITicketStore, InMemoryTicketStore>();
        return services;
    }
}
