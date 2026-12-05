namespace TicketApi.Tests;

public sealed class Ac01CreateTests
{
    [Fact]
    public async Task Create_with_hint_and_matching_customer_id_returns_201()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.Payments);
        using var client = factory.CreateApiClient();

        var result = await HttpSupport.Send(
            client,
            HttpSupport.PostTickets(
                Samples.RoleCustomer,
                Samples.CustomerA,
                "key-create-1",
                Samples.Subject,
                Samples.Description,
                Samples.Hint,
                includeHint: true,
                bodyCustomerId: Samples.CustomerA,
                includeBodyCustomerId: true));

        Assert.Equal(HttpStatusCode.Created, result.Status);
        var ticket = result.Ticket();
        Assert.False(string.IsNullOrWhiteSpace(result.RequestId));
        Assert.NotNull(result.Location);
        Assert.EndsWith(ticket.Id, result.Location, StringComparison.Ordinal);
        Assert.Contains("/tickets/", result.Location, StringComparison.Ordinal);
        Assert.Matches("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", ticket.Id);
        Assert.Equal(Statuses.Open, ticket.Status);
        Assert.Equal("PAYMENTS", ticket.Queue);
        Assert.Equal(Samples.CustomerA, ticket.CustomerId);
        Assert.Equal(Samples.Subject, ticket.Subject);
        Assert.Equal(Samples.Description, ticket.Description);
        Assert.Equal(Samples.Hint, ticket.CategoryHint);
        Assert.Equal(TestClock.Start, ticket.CreatedAt);
        Assert.Equal(ticket.CreatedAt, ticket.UpdatedAt);
        AssertTimestamp(result.Body, "createdAt");
        AssertTimestamp(result.Body, "updatedAt");
        HttpSupport.AssertStored(factory, ticket);
        var call = Assert.Single(factory.Classifier.Calls);
        Assert.Equal(Samples.Subject, call.Subject);
        Assert.Equal(Samples.Description, call.Description);
        Assert.Equal(Samples.Hint, call.CategoryHint);
    }

    [Fact]
    public async Task Create_without_customer_id_or_hint_stores_the_header_and_a_null_hint()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.General);
        using var client = factory.CreateApiClient();

        var result = await HttpSupport.Send(
            client,
            HttpSupport.PostTickets(
                Samples.RoleCustomer,
                Samples.CustomerA,
                "key-create-2",
                Samples.Subject,
                Samples.Description));

        Assert.Equal(HttpStatusCode.Created, result.Status);
        var ticket = result.Ticket();
        Assert.Equal(Samples.CustomerA, ticket.CustomerId);
        Assert.Null(ticket.CategoryHint);
        using var document = JsonDocument.Parse(result.Body);
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("categoryHint").ValueKind);
        Assert.False(document.RootElement.TryGetProperty("customerId", out var bodyCustomer) && bodyCustomer.ValueKind == JsonValueKind.Null);
        HttpSupport.AssertStored(factory, ticket);
        var call = Assert.Single(factory.Classifier.Calls);
        Assert.Null(call.CategoryHint);
    }

    private static void AssertTimestamp(string json, string property)
    {
        using var document = JsonDocument.Parse(json);
        var text = document.RootElement.GetProperty(property).GetString();
        Assert.NotNull(text);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$", text);
    }
}
