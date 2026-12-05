using Microsoft.Extensions.Options;
using TicketApi.Api;
using TicketApi.Domain.Tickets;
using TicketApi.Infrastructure.Classification;
using TicketApi.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(static server =>
{
    server.Limits.MaxRequestBodySize = null;
});
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddTicketPersistence();
builder.Services.AddTicketClassification(builder.Configuration);
builder.Services.AddTicketApplication();
builder.Services.AddTicketApi();
builder.Services.AddOptions<ClassificationOptions>()
    .Bind(builder.Configuration.GetSection(ClassificationOptions.SectionName))
    .Validate(IsValidClassification, "Classification configuration is invalid.")
    .ValidateOnStart();

var app = builder.Build();
_ = app.Services.GetRequiredService<IOptions<ClassificationOptions>>().Value;
app.UseTicketPipeline();
app.Run();

static bool IsValidClassification(ClassificationOptions options)
{
    if (options.SimulatedLatencyMilliseconds < 0)
        return false;

    if (options.Mode is not ("ReturnQueue" or "Fail" or "Hang"))
        return false;

    return options.Queue is "PAYMENTS" or "SHIPPING" or "ACCOUNT" or "GENERAL";
}

public partial class Program;
