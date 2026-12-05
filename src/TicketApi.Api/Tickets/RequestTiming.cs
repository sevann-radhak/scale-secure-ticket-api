namespace TicketApi.Api.Tickets;

internal static class RequestTiming
{
    public const string RequestIdKey = "TicketApi.RequestId";

    public const string StartedAtKey = "TicketApi.StartedAt";

    public static string RequestId(HttpContext http) =>
        http.Items[RequestIdKey] as string ?? string.Empty;

    public static long ElapsedMilliseconds(HttpContext http, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(clock);
        if (http.Items[StartedAtKey] is not DateTimeOffset startedAt)
            return 0;

        var elapsed = clock.GetUtcNow() - startedAt;
        if (elapsed <= TimeSpan.Zero)
            return 0;

        return elapsed.Ticks / TimeSpan.TicksPerMillisecond;
    }
}
