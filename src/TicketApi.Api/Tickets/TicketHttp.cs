using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Net.Http.Headers;
using TicketApi.Domain.Contracts;

namespace TicketApi.Api.Tickets;

internal static class TicketLimits
{
    public const int MaxBodyBytes = 65536;

    public const int MaxSubjectLength = 200;

    public const int MaxDescriptionLength = 4000;

    public const int MaxHintLength = 100;

    public const int MaxCustomerIdLength = 100;

    public const int MaxIdempotencyKeyLength = 128;

    public const int DefaultPage = 1;

    public const int DefaultPageSize = 20;

    public const int MaxPageSize = 100;
}

internal readonly record struct LimitedBody(bool ExceededLimit, ReadOnlyMemory<byte> Content)
{
    public static LimitedBody OverLimit() => new(true, ReadOnlyMemory<byte>.Empty);

    public static LimitedBody Within(byte[] buffer, int length) => new(false, buffer.AsMemory(0, length));
}

internal static class TicketHttp
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";

    public static bool IsJsonContentType(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Headers.TryGetValue(HeaderNames.ContentType, out var values) || values.Count != 1)
            return false;

        if (!MediaTypeHeaderValue.TryParse(values[0], out var mediaType))
            return false;

        if (!mediaType.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase))
            return false;

        var charsetSeen = false;
        foreach (var parameter in mediaType.Parameters)
        {
            if (!parameter.Name.Equals("charset", StringComparison.OrdinalIgnoreCase) || charsetSeen)
                return false;

            charsetSeen = true;
            var charset = parameter.Value.ToString().Trim().Trim('"');
            if (!charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }

    public static async Task<LimitedBody> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ContentLength is > TicketLimits.MaxBodyBytes)
            return LimitedBody.OverLimit();

        var buffer = new byte[TicketLimits.MaxBodyBytes + 1];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await request.Body.ReadAsync(buffer.AsMemory(total), cancellationToken);
            if (read == 0)
                break;

            total += read;
        }

        if (total > TicketLimits.MaxBodyBytes)
            return LimitedBody.OverLimit();

        return LimitedBody.Within(buffer, total);
    }

    public static T? Deserialize<T>(ReadOnlyMemory<byte> json) =>
        JsonSerializer.Deserialize<T>(json.Span, TicketJson.Options);

    public static bool TryReadIdempotencyKey(HttpRequest request, out string key)
    {
        ArgumentNullException.ThrowIfNull(request);
        key = string.Empty;
        if (!request.Headers.TryGetValue(IdempotencyKeyHeader, out var values) || values.Count != 1)
            return false;

        key = values[0] ?? string.Empty;
        if (key.Length is < 1 or > TicketLimits.MaxIdempotencyKeyLength)
            return false;

        foreach (var character in key)
        {
            if (character is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '~' or '-')
                continue;

            return false;
        }

        return true;
    }

    public static bool TryNormalizeCreate(
        CreateTicketBody? body,
        out string subject,
        out string description,
        out string? categoryHint,
        out string? bodyCustomerId)
    {
        subject = string.Empty;
        description = string.Empty;
        categoryHint = null;
        bodyCustomerId = null;
        if (body is null
            || !IsRequiredText(body.Subject, TicketLimits.MaxSubjectLength)
            || !IsRequiredText(body.Description, TicketLimits.MaxDescriptionLength)
            || !IsOptionalHint(body.CategoryHint)
            || !IsOptionalCustomerId(body.CustomerId))
            return false;

        subject = body.Subject!;
        description = body.Description!;
        categoryHint = body.CategoryHint;
        bodyCustomerId = body.CustomerId;
        return true;
    }

    public static bool TryParseStatus(string? value, out TicketStatus status)
    {
        switch (value)
        {
            case "OPEN":
                status = TicketStatus.Open;
                return true;
            case "IN_PROGRESS":
                status = TicketStatus.InProgress;
                return true;
            case "RESOLVED":
                status = TicketStatus.Resolved;
                return true;
            default:
                status = default;
                return false;
        }
    }

    public static bool TryParseList(IQueryCollection query, out ListQuery listQuery)
    {
        ArgumentNullException.ThrowIfNull(query);
        listQuery = new ListQuery(null, null, TicketLimits.DefaultPage, TicketLimits.DefaultPageSize);
        foreach (var pair in query)
        {
            if (pair.Value.Count > 1)
                return false;
        }

        TicketQueue? queue = null;
        if (query.TryGetValue("queue", out var queueValues))
        {
            if (queueValues.Count != 1 || !TryParseQueue(queueValues[0], out var parsedQueue))
                return false;

            queue = parsedQueue;
        }

        TicketStatus? status = null;
        if (query.TryGetValue("status", out var statusValues))
        {
            if (statusValues.Count != 1 || !TryParseStatus(statusValues[0], out var parsedStatus))
                return false;

            status = parsedStatus;
        }

        var page = TicketLimits.DefaultPage;
        if (query.TryGetValue("page", out var pageValues))
        {
            if (pageValues.Count != 1 || !TryParseBoundedInt(pageValues[0], minimum: 1, int.MaxValue, out page))
                return false;
        }

        var pageSize = TicketLimits.DefaultPageSize;
        if (query.TryGetValue("pageSize", out var pageSizeValues))
        {
            if (pageSizeValues.Count != 1
                || !TryParseBoundedInt(pageSizeValues[0], minimum: 1, TicketLimits.MaxPageSize, out pageSize))
                return false;
        }

        listQuery = new ListQuery(queue, status, page, pageSize);
        return true;
    }

    public static TicketResponse ToResponse(Ticket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        return new TicketResponse(
            ticket.Id.ToString("D"),
            ticket.CustomerId,
            ticket.Subject,
            ticket.Description,
            ticket.CategoryHint,
            FormatQueue(ticket.Queue),
            FormatStatus(ticket.Status),
            FormatTimestamp(ticket.CreatedAt),
            FormatTimestamp(ticket.UpdatedAt));
    }

    public static string FormatQueue(TicketQueue queue) => queue switch
    {
        TicketQueue.Payments => "PAYMENTS",
        TicketQueue.Shipping => "SHIPPING",
        TicketQueue.Account => "ACCOUNT",
        TicketQueue.General => "GENERAL",
        _ => throw new InvalidOperationException("Ticket queue is not recognized.")
    };

    public static string FormatStatus(TicketStatus status) => status switch
    {
        TicketStatus.Open => "OPEN",
        TicketStatus.InProgress => "IN_PROGRESS",
        TicketStatus.Resolved => "RESOLVED",
        _ => throw new InvalidOperationException("Ticket status is not recognized.")
    };

    public static string PreviousStatusName(TicketStatus updated) => updated switch
    {
        TicketStatus.InProgress => "OPEN",
        TicketStatus.Resolved => "IN_PROGRESS",
        _ => "OPEN"
    };

    public static string? RoleName(Caller caller) => caller.Role switch
    {
        CallerRole.Customer => "customer",
        CallerRole.Agent => "agent",
        _ => null
    };

    public static string DescribeRoute(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (http.GetEndpoint() is RouteEndpoint endpoint && !string.IsNullOrEmpty(endpoint.RoutePattern.RawText))
            return $"{http.Request.Method} {endpoint.RoutePattern.RawText}";

        return http.Request.Method;
    }

    public static string FormatTimestamp(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        var ticks = utc.UtcTicks - (utc.UtcTicks % TimeSpan.TicksPerMillisecond);
        var truncated = new DateTimeOffset(ticks, TimeSpan.Zero);
        return truncated.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
    }

    public static bool BelongsToCustomer(Caller caller, Ticket ticket)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(ticket);
        return caller.Role != CallerRole.Customer
            || string.Equals(ticket.CustomerId, caller.CustomerId, StringComparison.Ordinal);
    }

    private static bool TryParseQueue(string? value, out TicketQueue queue)
    {
        switch (value)
        {
            case "PAYMENTS":
                queue = TicketQueue.Payments;
                return true;
            case "SHIPPING":
                queue = TicketQueue.Shipping;
                return true;
            case "ACCOUNT":
                queue = TicketQueue.Account;
                return true;
            case "GENERAL":
                queue = TicketQueue.General;
                return true;
            default:
                queue = default;
                return false;
        }
    }

    private static bool TryParseBoundedInt(string? text, int minimum, int maximum, out int value)
    {
        value = 0;
        if (string.IsNullOrEmpty(text))
            return false;

        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value))
            return false;

        return value >= minimum && value <= maximum;
    }

    private static bool IsRequiredText(string? value, int maximum) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maximum;

    private static bool IsOptionalHint(string? value) =>
        value is null || value.Length is >= 1 and <= TicketLimits.MaxHintLength;

    private static bool IsOptionalCustomerId(string? value) =>
        value is null || value.Length is >= 1 and <= TicketLimits.MaxCustomerIdLength;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class CreateTicketBody
{
    [JsonPropertyName("subject")]
    public string? Subject { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("customerId")]
    public string? CustomerId { get; set; }

    [JsonPropertyName("categoryHint")]
    public string? CategoryHint { get; set; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class StatusPatchBody
{
    [JsonPropertyName("status")]
    public string? Status { get; set; }
}

internal sealed record TicketResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("customerId")] string CustomerId,
    [property: JsonPropertyName("subject")] string Subject,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("categoryHint")] string? CategoryHint,
    [property: JsonPropertyName("queue")] string Queue,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("createdAt")] string CreatedAt,
    [property: JsonPropertyName("updatedAt")] string UpdatedAt);

internal sealed record TicketListResponse(
    [property: JsonPropertyName("items")] IReadOnlyList<TicketResponse> Items,
    [property: JsonPropertyName("page")] int Page,
    [property: JsonPropertyName("pageSize")] int PageSize,
    [property: JsonPropertyName("totalCount")] int TotalCount);

internal sealed record HealthResponse([property: JsonPropertyName("status")] string Status);
