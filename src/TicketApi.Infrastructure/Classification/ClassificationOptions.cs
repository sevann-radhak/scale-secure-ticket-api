namespace TicketApi.Infrastructure.Classification;

public sealed class ClassificationOptions
{
    public const string SectionName = "Classification";

    public string Mode { get; set; } = "ReturnQueue";

    public string Queue { get; set; } = "GENERAL";

    public int SimulatedLatencyMilliseconds { get; set; }
}
