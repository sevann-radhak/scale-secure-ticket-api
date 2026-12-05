namespace TicketApi.Tests;

public sealed class Ac03IdempotencyConflictTests
{
    [Fact]
    public async Task Different_body_while_the_key_is_live_is_a_conflict_and_does_not_classify_again()
    {
        const string subjectA = "SubjectAlpha9F3A";
        const string subjectB = "SubjectBeta9F3A";
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.Payments);
        using var client = factory.CreateApiClient();
        var created = await HttpSupport.CreateTicket(
            client,
            Samples.CustomerA,
            "K",
            subjectA,
            Samples.Description);

        var calls = factory.Classifier.CallCount;
        var conflict = await HttpSupport.Send(
            client,
            HttpSupport.PostTickets(
                Samples.RoleCustomer,
                Samples.CustomerA,
                "K",
                subjectB,
                Samples.Description));

        conflict.RequireError(HttpStatusCode.Conflict, "idempotency_conflict", subjectA, subjectB, created.Id!);
        Assert.Equal(calls, factory.Classifier.CallCount);
        var stored = factory.Storage.Find(Guid.Parse(created.Id!));
        Assert.NotNull(stored);
        Assert.Equal(subjectA, stored.Subject);
        Assert.Equal(1, factory.Storage.List(null, null, null, 1, 20).TotalCount);
    }

    [Fact]
    public async Task Concurrent_different_bodies_store_one_ticket_and_classify_once()
    {
        const string subjectA = "SubjectAlpha9F3A";
        const string subjectB = "SubjectBeta9F3A";
        using var factory = new ApiFactory();
        using var client = factory.CreateApiClient();
        var (left, right) = await HttpSupport.SendPair(
            factory,
            client,
            HttpSupport.PostTickets(Samples.RoleCustomer, Samples.CustomerA, "K", subjectA, Samples.Description),
            HttpSupport.PostTickets(Samples.RoleCustomer, Samples.CustomerA, "K", subjectB, Samples.Description),
            new ClassifierReply.Recognized(TicketQueue.Shipping));

        var results = new[] { left, right };
        var created = Assert.Single(results, result => result.Status == HttpStatusCode.Created);
        var conflict = Assert.Single(results, result => result.Status == HttpStatusCode.Conflict);
        var ticket = created.Ticket();
        conflict.RequireError(
            HttpStatusCode.Conflict,
            "idempotency_conflict",
            subjectA,
            subjectB,
            ticket.Id!);
        Assert.Equal(1, factory.Classifier.CallCount);
        Assert.Equal(1, factory.Storage.List(null, null, null, 1, 20).TotalCount);
        var stored = factory.Storage.Find(Guid.Parse(ticket.Id!));
        Assert.NotNull(stored);
        Assert.Equal(ticket.Subject, stored.Subject);
        Assert.Contains(stored.Subject, new[] { subjectA, subjectB });
    }
}
