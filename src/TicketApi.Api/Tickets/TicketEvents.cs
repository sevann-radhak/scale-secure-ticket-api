using TicketApi.Api.Errors;

namespace TicketApi.Api.Tickets;

internal static class TicketEvents
{
    public static void CreateCompleted(
        ILogger logger,
        string requestId,
        string ticketId,
        string queue,
        string classificationResult,
        long classificationLatencyMs,
        int httpStatus,
        long durationMs,
        string? role)
    {
        logger.LogInformation(
            "TicketCreateCompleted {requestId} {ticketId} {queue} {classificationResult} {classificationLatencyMs} {httpStatus} {durationMs} {role}",
            requestId,
            ticketId,
            queue,
            classificationResult,
            classificationLatencyMs,
            httpStatus,
            durationMs,
            role);
    }

    public static void GetCompleted(
        ILogger logger,
        string requestId,
        string ticketId,
        int httpStatus,
        long durationMs,
        string? role)
    {
        logger.LogInformation(
            "TicketGetCompleted {requestId} {ticketId} {httpStatus} {durationMs} {role}",
            requestId,
            ticketId,
            httpStatus,
            durationMs,
            role);
    }

    public static void ListCompleted(
        ILogger logger,
        string requestId,
        int httpStatus,
        long durationMs,
        string? role,
        int resultCount)
    {
        logger.LogInformation(
            "TicketListCompleted {requestId} {httpStatus} {durationMs} {role} {resultCount}",
            requestId,
            httpStatus,
            durationMs,
            role,
            resultCount);
    }

    public static void StatusChanged(
        ILogger logger,
        string requestId,
        string ticketId,
        string previousStatus,
        string newStatus,
        int httpStatus,
        long durationMs,
        string? role)
    {
        logger.LogInformation(
            "TicketStatusChanged {requestId} {ticketId} {previousStatus} {newStatus} {httpStatus} {durationMs} {role}",
            requestId,
            ticketId,
            previousStatus,
            newStatus,
            httpStatus,
            durationMs,
            role);
    }

    public static void Rejected(
        ILogger logger,
        string requestId,
        string route,
        int httpStatus,
        string errorCode,
        long durationMs,
        string? role)
    {
        if (role is null)
        {
            logger.LogInformation(
                "RequestRejected {requestId} {route} {httpStatus} {errorCode} {durationMs}",
                requestId,
                route,
                httpStatus,
                errorCode,
                durationMs);
            return;
        }

        logger.LogInformation(
            "RequestRejected {requestId} {route} {httpStatus} {errorCode} {durationMs} {role}",
            requestId,
            route,
            httpStatus,
            errorCode,
            durationMs,
            role);
    }

    public static void Failed(
        ILogger logger,
        string requestId,
        string route,
        long durationMs,
        string exceptionType,
        string stackTrace)
    {
        logger.LogError(
            "RequestFailed {requestId} {route} {httpStatus} {errorCode} {exceptionType} {stackTrace} {durationMs}",
            requestId,
            route,
            StatusCodes.Status500InternalServerError,
            ErrorCodes.InternalError,
            exceptionType,
            stackTrace,
            durationMs);
    }
}
