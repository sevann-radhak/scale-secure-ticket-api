using System.Text.Json.Serialization;

namespace TicketApi.Api.Errors;

public sealed record ErrorBody(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("message")] string Message)
{
    public static ErrorBody Create(string code) => new(code, ErrorMessages.For(code));
}

public static class ErrorCodes
{
    public const string ValidationError = "validation_error";

    public const string Unauthorized = "unauthorized";

    public const string Forbidden = "forbidden";

    public const string NotFound = "not_found";

    public const string IdempotencyConflict = "idempotency_conflict";

    public const string StatusConflict = "status_conflict";

    public const string PayloadTooLarge = "payload_too_large";

    public const string UnsupportedMediaType = "unsupported_media_type";

    public const string InternalError = "internal_error";
}

public static class ErrorMessages
{
    public static string For(string code) => code switch
    {
        ErrorCodes.ValidationError => "The request is invalid.",
        ErrorCodes.Unauthorized => "Authentication is required.",
        ErrorCodes.Forbidden => "The caller is not allowed to perform this action.",
        ErrorCodes.NotFound => "The ticket was not found.",
        ErrorCodes.IdempotencyConflict => "The idempotency key was already used with a different request.",
        ErrorCodes.StatusConflict => "The requested status change conflicts with the current status.",
        ErrorCodes.PayloadTooLarge => "The request body exceeds the maximum size.",
        ErrorCodes.UnsupportedMediaType => "The request content type is not supported.",
        ErrorCodes.InternalError => "The request could not be completed.",
        _ => "The request could not be completed."
    };
}
