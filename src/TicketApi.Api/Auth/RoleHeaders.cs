using TicketApi.Api.Errors;
using TicketApi.Domain.Contracts;

namespace TicketApi.Api.Auth;

// Local stand-in. Production must take role and customer id from a signed token.
public static class RoleHeaders
{
    public const string Role = "X-Role";

    public const string CustomerId = "X-Customer-Id";

    public const int MaxCustomerIdLength = 100;

    public static HeaderAuthentication Authenticate(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!TryReadSingle(request, Role, out var role) || role is not ("customer" or "agent"))
            return HeaderAuthentication.Failure(StatusCodes.Status401Unauthorized, ErrorCodes.Unauthorized);

        if (role == "agent")
            return HeaderAuthentication.Success(new Caller(CallerRole.Agent, null));

        if (!TryReadSingle(request, CustomerId, out var customerId) || string.IsNullOrWhiteSpace(customerId))
            return HeaderAuthentication.Failure(StatusCodes.Status401Unauthorized, ErrorCodes.Unauthorized);

        if (customerId.Length > MaxCustomerIdLength)
            return HeaderAuthentication.Failure(StatusCodes.Status400BadRequest, ErrorCodes.ValidationError);

        return HeaderAuthentication.Success(new Caller(CallerRole.Customer, customerId));
    }

    private static bool TryReadSingle(HttpRequest request, string name, out string value)
    {
        value = string.Empty;
        if (!request.Headers.TryGetValue(name, out var values) || values.Count != 1)
            return false;

        value = values[0] ?? string.Empty;
        return true;
    }
}

public readonly record struct HeaderAuthentication(Caller? Caller, int StatusCode, string ErrorCode)
{
    public static HeaderAuthentication Success(Caller caller) =>
        new(caller, StatusCodes.Status200OK, string.Empty);

    public static HeaderAuthentication Failure(int statusCode, string errorCode) =>
        new(null, statusCode, errorCode);
}
