using Microsoft.Extensions.Options;

namespace TicketApi.Infrastructure.Classification;

public sealed class ClassificationOptions
{
    public const string SectionName = "Classification";

    public const string ReturnQueueMode = "ReturnQueue";

    public const string FailMode = "Fail";

    public const string HangMode = "Hang";

    public string Mode { get; set; } = ReturnQueueMode;

    public string Queue { get; set; } = "GENERAL";

    public int SimulatedLatencyMilliseconds { get; set; }

    public bool TryValidate(out string error)
    {
        if (Mode is not (ReturnQueueMode or FailMode or HangMode))
        {
            error = "Classification:Mode must be ReturnQueue, Fail, or Hang.";
            return false;
        }

        if (Queue is not ("PAYMENTS" or "SHIPPING" or "ACCOUNT" or "GENERAL"))
        {
            error = "Classification:Queue must be PAYMENTS, SHIPPING, ACCOUNT, or GENERAL.";
            return false;
        }

        if (SimulatedLatencyMilliseconds < 0)
        {
            error = "Classification:SimulatedLatencyMilliseconds must be greater than or equal to 0.";
            return false;
        }

        error = string.Empty;
        return true;
    }
}

public sealed class ClassificationOptionsValidator : IValidateOptions<ClassificationOptions>
{
    public ValidateOptionsResult Validate(string? name, ClassificationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.TryValidate(out var error)
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(error);
    }
}
