using Microsoft.Extensions.DependencyInjection;

namespace TicketApi.Api;

public static class TicketApiServiceCollectionExtensions
{
    public static IServiceCollection AddTicketApi(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services;
    }
}
