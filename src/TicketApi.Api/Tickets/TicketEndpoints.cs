using System.Text.Json;
using TicketApi.Api.Auth;
using TicketApi.Api.Errors;
using TicketApi.Domain.Contracts;

namespace TicketApi.Api.Tickets;

public static class TicketEndpoints
{
    public static IEndpointRouteBuilder MapTicketEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost("/tickets", CreateTicket);
        endpoints.MapGet("/tickets/{id}", GetTicket);
        endpoints.MapGet("/tickets", ListTickets);
        endpoints.MapPatch("/tickets/{id}", PatchTicket);
        endpoints.MapGet("/health", Health);
        return endpoints;
    }

    private static async Task<IResult> CreateTicket(
        HttpContext http,
        ITicketService tickets,
        TimeProvider clock,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger("TicketApi.Tickets");
        var authentication = RoleHeaders.Authenticate(http.Request);
        if (authentication.Caller is not Caller caller)
            return Reject(http, logger, clock, authentication.StatusCode, authentication.ErrorCode, role: null);

        var role = TicketHttp.RoleName(caller);
        if (caller.Role == CallerRole.Agent)
            return Reject(http, logger, clock, StatusCodes.Status403Forbidden, ErrorCodes.Forbidden, role);

        if (!TicketHttp.IsJsonContentType(http.Request))
            return Reject(http, logger, clock, StatusCodes.Status415UnsupportedMediaType, ErrorCodes.UnsupportedMediaType, role);

        var body = await TicketHttp.ReadBodyAsync(http.Request, cancellationToken);
        if (body.ExceededLimit)
            return Reject(http, logger, clock, StatusCodes.Status413PayloadTooLarge, ErrorCodes.PayloadTooLarge, role);

        CreateTicketBody? payload;
        try
        {
            payload = TicketHttp.Deserialize<CreateTicketBody>(body.Content);
        }
        catch (JsonException)
        {
            return Reject(http, logger, clock, StatusCodes.Status400BadRequest, ErrorCodes.ValidationError, role);
        }

        if (!TicketHttp.TryReadIdempotencyKey(http.Request, out var idempotencyKey)
            || !TicketHttp.TryNormalizeCreate(payload, out var subject, out var description, out var categoryHint, out var bodyCustomerId))
            return Reject(http, logger, clock, StatusCodes.Status400BadRequest, ErrorCodes.ValidationError, role);

        if (bodyCustomerId is not null
            && !string.Equals(bodyCustomerId, caller.CustomerId, StringComparison.Ordinal))
            return Reject(http, logger, clock, StatusCodes.Status403Forbidden, ErrorCodes.Forbidden, role);

        var result = await tickets.CreateAsync(
            new CreateCommand(caller, idempotencyKey, subject, description, bodyCustomerId, categoryHint),
            cancellationToken);

        return MapCreate(http, logger, clock, caller, role, result);
    }

    private static IResult GetTicket(
        HttpContext http,
        string id,
        ITicketService tickets,
        TimeProvider clock,
        ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("TicketApi.Tickets");
        var authentication = RoleHeaders.Authenticate(http.Request);
        if (authentication.Caller is not Caller caller)
            return Reject(http, logger, clock, authentication.StatusCode, authentication.ErrorCode, role: null);

        var role = TicketHttp.RoleName(caller);
        if (!Guid.TryParse(id, out var ticketId))
            return Reject(http, logger, clock, StatusCodes.Status400BadRequest, ErrorCodes.ValidationError, role);

        return tickets.Get(ticketId, caller) switch
        {
            GetResult.Visible visible when !TicketHttp.BelongsToCustomer(caller, visible.Ticket) =>
                Reject(http, logger, clock, StatusCodes.Status404NotFound, ErrorCodes.NotFound, role),
            GetResult.Visible visible => JsonTicket(
                http,
                logger,
                clock,
                visible.Ticket,
                StatusCodes.Status200OK,
                role,
                static (log, requestId, ticket, status, duration, roleName) =>
                    TicketEvents.GetCompleted(log, requestId, ticket.Id.ToString("D"), status, duration, roleName)),
            GetResult.Hidden => Reject(http, logger, clock, StatusCodes.Status404NotFound, ErrorCodes.NotFound, role),
            _ => throw new InvalidOperationException("Get result is not recognized.")
        };
    }

    private static IResult ListTickets(
        HttpContext http,
        ITicketService tickets,
        TimeProvider clock,
        ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("TicketApi.Tickets");
        var authentication = RoleHeaders.Authenticate(http.Request);
        if (authentication.Caller is not Caller caller)
            return Reject(http, logger, clock, authentication.StatusCode, authentication.ErrorCode, role: null);

        var role = TicketHttp.RoleName(caller);
        if (!TicketHttp.TryParseList(http.Request.Query, out var query))
            return Reject(http, logger, clock, StatusCodes.Status400BadRequest, ErrorCodes.ValidationError, role);

        var page = tickets.List(query, caller);
        if (page.Items is null)
            throw new InvalidOperationException("Ticket list is missing items.");

        var items = new List<TicketResponse>(page.Items.Count);
        foreach (var item in page.Items)
        {
            if (!TicketHttp.BelongsToCustomer(caller, item))
                throw new InvalidOperationException("Ticket list included another customer.");

            items.Add(TicketHttp.ToResponse(item));
        }

        TicketEvents.ListCompleted(
            logger,
            RequestTiming.RequestId(http),
            StatusCodes.Status200OK,
            RequestTiming.ElapsedMilliseconds(http, clock),
            role,
            items.Count);

        return Results.Json(
            new TicketListResponse(items, query.Page, query.PageSize, page.TotalCount),
            TicketJson.Options);
    }

    private static async Task<IResult> PatchTicket(
        HttpContext http,
        string id,
        ITicketService tickets,
        TimeProvider clock,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger("TicketApi.Tickets");
        var authentication = RoleHeaders.Authenticate(http.Request);
        if (authentication.Caller is not Caller caller)
            return Reject(http, logger, clock, authentication.StatusCode, authentication.ErrorCode, role: null);

        var role = TicketHttp.RoleName(caller);
        if (!Guid.TryParse(id, out var ticketId))
            return Reject(http, logger, clock, StatusCodes.Status400BadRequest, ErrorCodes.ValidationError, role);

        if (!TicketHttp.IsJsonContentType(http.Request))
            return Reject(http, logger, clock, StatusCodes.Status415UnsupportedMediaType, ErrorCodes.UnsupportedMediaType, role);

        var body = await TicketHttp.ReadBodyAsync(http.Request, cancellationToken);
        if (body.ExceededLimit)
            return Reject(http, logger, clock, StatusCodes.Status413PayloadTooLarge, ErrorCodes.PayloadTooLarge, role);

        StatusPatchBody? payload;
        try
        {
            payload = TicketHttp.Deserialize<StatusPatchBody>(body.Content);
        }
        catch (JsonException)
        {
            return Reject(http, logger, clock, StatusCodes.Status400BadRequest, ErrorCodes.ValidationError, role);
        }

        if (payload is null || !TicketHttp.TryParseStatus(payload.Status, out var target))
            return Reject(http, logger, clock, StatusCodes.Status400BadRequest, ErrorCodes.ValidationError, role);

        return tickets.ChangeStatus(ticketId, target, caller) switch
        {
            StatusResult.Updated updated when caller.Role == CallerRole.Customer
                && TicketHttp.BelongsToCustomer(caller, updated.Ticket) =>
                Reject(http, logger, clock, StatusCodes.Status403Forbidden, ErrorCodes.Forbidden, role),
            StatusResult.Updated updated when !TicketHttp.BelongsToCustomer(caller, updated.Ticket) =>
                Reject(http, logger, clock, StatusCodes.Status404NotFound, ErrorCodes.NotFound, role),
            StatusResult.Updated updated => JsonTicket(
                http,
                logger,
                clock,
                updated.Ticket,
                StatusCodes.Status200OK,
                role,
                static (log, requestId, ticket, statusCode, duration, roleName) =>
                    TicketEvents.StatusChanged(
                        log,
                        requestId,
                        ticket.Id.ToString("D"),
                        TicketHttp.PreviousStatusName(ticket.Status),
                        TicketHttp.FormatStatus(ticket.Status),
                        statusCode,
                        duration,
                        roleName)),
            StatusResult.Hidden => Reject(http, logger, clock, StatusCodes.Status404NotFound, ErrorCodes.NotFound, role),
            StatusResult.Forbidden => Reject(http, logger, clock, StatusCodes.Status403Forbidden, ErrorCodes.Forbidden, role),
            StatusResult.Conflict => Reject(http, logger, clock, StatusCodes.Status409Conflict, ErrorCodes.StatusConflict, role),
            _ => throw new InvalidOperationException("Status result is not recognized.")
        };
    }

    private static IResult Health() =>
        Results.Json(new HealthResponse("healthy"), TicketJson.Options);

    private static IResult MapCreate(
        HttpContext http,
        ILogger logger,
        TimeProvider clock,
        Caller caller,
        string? role,
        CreateResult result)
    {
        switch (result.Outcome)
        {
            case CreateOutcome.Created:
            case CreateOutcome.Replay:
                if (result.Ticket is null)
                    throw new InvalidOperationException("Create result is missing the ticket.");

                if (!TicketHttp.BelongsToCustomer(caller, result.Ticket))
                    throw new InvalidOperationException("Created ticket does not match the caller.");

                var statusCode = result.Outcome == CreateOutcome.Created
                    ? StatusCodes.Status201Created
                    : StatusCodes.Status200OK;
                return JsonTicket(
                    http,
                    logger,
                    clock,
                    result.Ticket,
                    statusCode,
                    role,
                    (log, requestId, ticket, httpStatus, duration, roleName) =>
                        TicketEvents.CreateCompleted(
                            log,
                            requestId,
                            ticket.Id.ToString("D"),
                            TicketHttp.FormatQueue(ticket.Queue),
                            ClassificationName(result),
                            ClassificationLatency(result),
                            httpStatus,
                            duration,
                            roleName),
                    includeLocation: true);
            case CreateOutcome.IdempotencyConflict:
                return Reject(http, logger, clock, StatusCodes.Status409Conflict, ErrorCodes.IdempotencyConflict, role);
            case CreateOutcome.Forbidden:
                return Reject(http, logger, clock, StatusCodes.Status403Forbidden, ErrorCodes.Forbidden, role);
            case CreateOutcome.StoreFailed:
                TicketEvents.Failed(
                    logger,
                    RequestTiming.RequestId(http),
                    TicketHttp.DescribeRoute(http),
                    RequestTiming.ElapsedMilliseconds(http, clock),
                    result.ExceptionType ?? string.Empty,
                    result.StackTrace ?? string.Empty);
                return Results.Json(
                    ErrorBody.Create(ErrorCodes.InternalError),
                    TicketJson.Options,
                    statusCode: StatusCodes.Status500InternalServerError);
            default:
                throw new InvalidOperationException("Create result is not recognized.");
        }
    }

    private static string ClassificationName(CreateResult result)
    {
        if (result.Outcome == CreateOutcome.Replay)
            return "replay";

        return result.Classification switch
        {
            ClassificationOutcome.Assigned => "assigned",
            ClassificationOutcome.FallbackTimeout => "fallback_timeout",
            ClassificationOutcome.FallbackError => "fallback_error",
            ClassificationOutcome.FallbackInvalid => "fallback_invalid",
            ClassificationOutcome.CallerCancelled => "caller_cancelled",
            ClassificationOutcome.Replay => "replay",
            null => "missing",
            _ => "missing"
        };
    }

    private static long ClassificationLatency(CreateResult result)
    {
        if (result.Outcome == CreateOutcome.Replay || result.ClassificationLatency <= TimeSpan.Zero)
            return 0;

        return result.ClassificationLatency.Ticks / TimeSpan.TicksPerMillisecond;
    }

    private static IResult JsonTicket(
        HttpContext http,
        ILogger logger,
        TimeProvider clock,
        Ticket ticket,
        int statusCode,
        string? role,
        Action<ILogger, string, Ticket, int, long, string?> log,
        bool includeLocation = false)
    {
        log(
            logger,
            RequestTiming.RequestId(http),
            ticket,
            statusCode,
            RequestTiming.ElapsedMilliseconds(http, clock),
            role);

        if (includeLocation)
            http.Response.Headers.Location = "/tickets/" + ticket.Id.ToString("D");

        return Results.Json(TicketHttp.ToResponse(ticket), TicketJson.Options, statusCode: statusCode);
    }

    private static IResult Reject(
        HttpContext http,
        ILogger logger,
        TimeProvider clock,
        int statusCode,
        string errorCode,
        string? role)
    {
        TicketEvents.Rejected(
            logger,
            RequestTiming.RequestId(http),
            TicketHttp.DescribeRoute(http),
            statusCode,
            errorCode,
            RequestTiming.ElapsedMilliseconds(http, clock),
            role);
        return Results.Json(ErrorBody.Create(errorCode), TicketJson.Options, statusCode: statusCode);
    }
}
