using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TicketApi.Domain.Contracts;

namespace TicketApi.Infrastructure.Classification;

public static class TicketClassificationServiceCollectionExtensions
{
    public static IServiceCollection AddTicketClassification(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.Configure<ClassificationOptions>(configuration.GetSection(ClassificationOptions.SectionName));
        services.AddSingleton<ITicketClassifier, SimulatedTicketClassifier>();
        return services;
    }
}
