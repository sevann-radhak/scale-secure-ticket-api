using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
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

        services.AddSingleton<IValidateOptions<ClassificationOptions>, ClassificationOptionsValidator>();
        services.AddOptions<ClassificationOptions>()
            .Bind(configuration.GetSection(ClassificationOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<ITicketClassifier, SimulatedTicketClassifier>();
        return services;
    }
}
