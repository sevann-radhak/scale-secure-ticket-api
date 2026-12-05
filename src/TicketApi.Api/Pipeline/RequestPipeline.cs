using System.Text.Json;
using TicketApi.Api.Errors;
using TicketApi.Api.Tickets;

namespace TicketApi.Api.Pipeline;

internal static class RequestPipeline
{
    public static async Task Invoke(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var requestId = Guid.NewGuid().ToString("D");
        context.Items[RequestTiming.RequestIdKey] = requestId;
        context.Response.Headers["X-Request-Id"] = requestId;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers["X-Request-Id"] = requestId;
            return Task.CompletedTask;
        });

        var clock = context.RequestServices.GetRequiredService<TimeProvider>();
        context.Items[RequestTiming.StartedAtKey] = clock.GetUtcNow();

        try
        {
            await next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("TicketApi.Tickets");
            TicketEvents.Failed(
                logger,
                requestId,
                TicketHttp.DescribeRoute(context),
                RequestTiming.ElapsedMilliseconds(context, clock),
                exception.GetType().FullName ?? exception.GetType().Name,
                exception.StackTrace ?? string.Empty);

            if (context.Response.HasStarted)
                throw;

            await WriteInternalErrorAsync(context, requestId);
        }
    }

    private static async Task WriteInternalErrorAsync(HttpContext context, string requestId)
    {
        context.Response.Clear();
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.Headers["X-Request-Id"] = requestId;
        var payload = JsonSerializer.SerializeToUtf8Bytes(ErrorBody.Create(ErrorCodes.InternalError), TicketJson.Options);
        await context.Response.Body.WriteAsync(payload);
    }
}
