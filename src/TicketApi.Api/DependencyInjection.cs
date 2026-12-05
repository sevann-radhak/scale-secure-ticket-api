using TicketApi.Api.Pipeline;
using TicketApi.Api.Tickets;

namespace TicketApi.Api;

public static class TicketApiServiceCollectionExtensions
{
    public static IServiceCollection AddTicketApi(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(options =>
        {
            TicketJson.Apply(options.SerializerOptions);
        });
        return services;
    }

    public static WebApplication UseTicketPipeline(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.Use(RequestPipeline.Invoke);
        app.MapTicketEndpoints();
        return app;
    }
}
