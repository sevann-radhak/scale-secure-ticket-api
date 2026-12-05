namespace TicketApi.Tests;

public sealed class Ac09AuthorizationTests
{
    [Fact]
    public async Task Customer_cannot_see_another_customers_ticket_and_lists_only_their_own()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.General);
        using var client = factory.CreateApiClient();
        var owned = await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-a", "owned", Samples.Description);
        var other = await HttpSupport.CreateTicket(client, Samples.CustomerB, "key-b", "other", Samples.Description);
        var missing = Guid.NewGuid().ToString("D");

        var hidden = await HttpSupport.Send(
            client,
            HttpSupport.GetTicket(other.Id!, Samples.RoleCustomer, Samples.CustomerA));
        var unknown = await HttpSupport.Send(
            client,
            HttpSupport.GetTicket(missing, Samples.RoleCustomer, Samples.CustomerA));
        var listed = await HttpSupport.Send(
            client,
            HttpSupport.ListTickets(Samples.RoleCustomer, Samples.CustomerA));
        var agentList = await HttpSupport.Send(
            client,
            HttpSupport.ListTickets(Samples.RoleAgent, null));

        var hiddenError = hidden.RequireError(HttpStatusCode.NotFound, "not_found", other.Subject!);
        var unknownError = unknown.RequireError(HttpStatusCode.NotFound, "not_found");
        Assert.Equal(unknownError.Code, hiddenError.Code);
        Assert.Equal(HttpStatusCode.OK, listed.Status);
        var page = listed.List();
        Assert.Equal(1, page.TotalCount);
        var visible = Assert.Single(page.Items!);
        Assert.Equal(owned.Id, visible.Id);
        Assert.Equal(Samples.CustomerA, visible.CustomerId);
        Assert.Equal(HttpStatusCode.OK, agentList.Status);
        Assert.Equal(2, agentList.List().TotalCount);
        Assert.Equal(
            new[] { owned.Id, other.Id }.OrderBy(id => id, StringComparer.Ordinal).ToArray(),
            agentList.List().Items!.Select(item => item.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task Body_customer_id_mismatch_is_forbidden_and_does_not_consume_the_key()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.Payments);
        using var client = factory.CreateApiClient();

        var rejected = await HttpSupport.Send(
            client,
            HttpSupport.PostTickets(
                Samples.RoleCustomer,
                Samples.CustomerA,
                "key-mismatch",
                Samples.Subject,
                Samples.Description,
                bodyCustomerId: Samples.CustomerB,
                includeBodyCustomerId: true));

        rejected.RequireError(HttpStatusCode.Forbidden, "forbidden", Samples.Subject, Samples.CustomerB);
        HttpSupport.AssertEmpty(factory);
        Assert.Null(factory.Storage.FindIdempotency(Samples.CustomerA, "key-mismatch", factory.Clock.GetUtcNow()));
        Assert.Equal(0, factory.Classifier.CallCount);

        var created = await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-mismatch");
        Assert.Equal(Samples.CustomerA, created.CustomerId);
        Assert.Equal(1, factory.Storage.List(null, null, null, 1, 20).TotalCount);
    }

    [Fact]
    public async Task Agent_cannot_create_and_can_patch_the_legal_next_status()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.General);
        using var client = factory.CreateApiClient();

        var rejected = await HttpSupport.Send(
            client,
            HttpSupport.PostTickets(
                Samples.RoleAgent,
                Samples.CustomerA,
                "key-agent",
                Samples.Subject,
                Samples.Description));
        rejected.RequireError(HttpStatusCode.Forbidden, "forbidden", Samples.Subject);
        HttpSupport.AssertEmpty(factory);
        Assert.Equal(0, factory.Classifier.CallCount);

        var created = await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-agent");
        var patched = await HttpSupport.Send(
            client,
            HttpSupport.PatchStatus(created.Id!, Statuses.InProgress, Samples.RoleAgent, null));
        Assert.Equal(HttpStatusCode.OK, patched.Status);
        Assert.Equal(Statuses.InProgress, patched.Ticket().Status);
        Assert.Equal(TicketStatus.InProgress, factory.Storage.Find(Guid.Parse(created.Id!))!.Status);
    }

    [Fact]
    public async Task Customer_patch_of_their_own_ticket_is_forbidden_and_another_customers_id_is_hidden()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.General);
        using var client = factory.CreateApiClient();
        var owned = await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-own", "owned-subject", Samples.Description);
        var other = await HttpSupport.CreateTicket(client, Samples.CustomerB, "key-other", "other-subject", Samples.Description);

        var own = await HttpSupport.Send(
            client,
            HttpSupport.PatchStatus(owned.Id!, Statuses.InProgress, Samples.RoleCustomer, Samples.CustomerA));
        var hidden = await HttpSupport.Send(
            client,
            HttpSupport.PatchStatus(other.Id!, Statuses.InProgress, Samples.RoleCustomer, Samples.CustomerA));

        own.RequireError(HttpStatusCode.Forbidden, "forbidden", owned.Subject!);
        hidden.RequireError(HttpStatusCode.NotFound, "not_found", other.Subject!);
        Assert.Equal(TicketStatus.Open, factory.Storage.Find(Guid.Parse(owned.Id!))!.Status);
        Assert.Equal(TicketStatus.Open, factory.Storage.Find(Guid.Parse(other.Id!))!.Status);
    }
}
