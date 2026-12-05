using TicketApi.Api;
using TicketApi.Domain.Tickets;
using TicketApi.Infrastructure.Classification;
using TicketApi.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddTicketPersistence();
builder.Services.AddTicketClassification(builder.Configuration);
builder.Services.AddTicketApplication();
builder.Services.AddTicketApi();

var app = builder.Build();
app.Run();

public partial class Program;
