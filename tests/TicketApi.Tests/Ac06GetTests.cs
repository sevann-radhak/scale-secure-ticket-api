namespace TicketApi.Tests;

public sealed class Ac06GetTests
{
    [Fact]
    public async Task Owner_and_agent_get_the_stored_ticket_including_an_uppercase_id()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.Account);
        using var client = factory.CreateApiClient();
        var created = await HttpSupport.CreateTicket(
            client,
            Samples.CustomerA,
            "key-get",
            Samples.Subject,
            Samples.Description,
            Samples.Hint,
            includeHint: true);

        var asOwner = await HttpSupport.Send(
            client,
            HttpSupport.GetTicket(created.Id!, Samples.RoleCustomer, Samples.CustomerA));
        var asAgent = await HttpSupport.Send(
            client,
            HttpSupport.GetTicket(created.Id!.ToUpperInvariant(), Samples.RoleAgent, null));

        Assert.Equal(HttpStatusCode.OK, asOwner.Status);
        Assert.Equal(HttpStatusCode.OK, asAgent.Status);
        var ownerTicket = asOwner.Ticket();
        var agentTicket = asAgent.Ticket();
        AssertSame(created, ownerTicket);
        AssertSame(created, agentTicket);
        Assert.Equal(created.Id, agentTicket.Id);
        HttpSupport.AssertStored(factory, ownerTicket);
        HttpSupport.AssertStored(factory, agentTicket);
    }

    [Fact]
    public async Task Unknown_id_is_not_found_for_the_owner_and_the_agent()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateApiClient();
        var missing = Guid.NewGuid().ToString("D");

        var asOwner = await HttpSupport.Send(
            client,
            HttpSupport.GetTicket(missing, Samples.RoleCustomer, Samples.CustomerA));
        var asAgent = await HttpSupport.Send(
            client,
            HttpSupport.GetTicket(missing, Samples.RoleAgent, null));

        asOwner.RequireError(HttpStatusCode.NotFound, "not_found");
        asAgent.RequireError(HttpStatusCode.NotFound, "not_found");
        Assert.Equal("not_found", asOwner.RequireError(HttpStatusCode.NotFound, "not_found").Code);
        Assert.Equal(asOwner.RequireError(HttpStatusCode.NotFound, "not_found").Code, asAgent.RequireError(HttpStatusCode.NotFound, "not_found").Code);
    }

    private static void AssertSame(TicketDto expected, TicketDto actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.CustomerId, actual.CustomerId);
        Assert.Equal(expected.Subject, actual.Subject);
        Assert.Equal(expected.Description, actual.Description);
        Assert.Equal(expected.CategoryHint, actual.CategoryHint);
        Assert.Equal(expected.Queue, actual.Queue);
        Assert.Equal(expected.Status, actual.Status);
        Assert.Equal(expected.CreatedAt, actual.CreatedAt);
        Assert.Equal(expected.UpdatedAt, actual.UpdatedAt);
    }
}
