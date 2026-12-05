namespace TicketApi.Tests;

public sealed class Ac07ListTests
{
    [Fact]
    public async Task Default_page_returns_twenty_newest_and_page_two_returns_the_oldest()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.General);
        using var client = factory.CreateApiClient();
        var ids = new List<string>();
        for (var index = 0; index < 21; index++)
        {
            if (index > 0)
                factory.Clock.Advance(TimeSpan.FromMilliseconds(1));

            var ticket = await HttpSupport.CreateTicket(
                client,
                Samples.CustomerA,
                "key-" + index,
                "ticket-" + index.ToString("00", CultureInfo.InvariantCulture),
                Samples.Description);
            ids.Add(ticket.Id!);
        }

        var first = await HttpSupport.Send(
            client,
            HttpSupport.ListTickets(Samples.RoleAgent, null));
        Assert.Equal(HttpStatusCode.OK, first.Status);
        var page = first.List();
        Assert.Equal(1, page.Page);
        Assert.Equal(20, page.PageSize);
        Assert.Equal(21, page.TotalCount);
        Assert.Equal(20, page.Items!.Count);
        for (var index = 1; index < page.Items.Count; index++)
            Assert.True(page.Items[index - 1].CreatedAt >= page.Items[index].CreatedAt);

        var second = await HttpSupport.Send(
            client,
            HttpSupport.ListTickets(Samples.RoleAgent, null, "?page=2"));
        Assert.Equal(HttpStatusCode.OK, second.Status);
        var rest = second.List();
        var only = Assert.Single(rest.Items!);
        Assert.Equal(21, rest.TotalCount);
        Assert.Equal(ids[0], only.Id);
    }

    [Fact]
    public async Task Equal_created_at_orders_canonical_ids_ascending()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.General);
        using var client = factory.CreateApiClient();
        var first = await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-tie-1", "first", Samples.Description);
        var second = await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-tie-2", "second", Samples.Description);

        var result = await HttpSupport.Send(client, HttpSupport.ListTickets(Samples.RoleAgent, null));
        Assert.Equal(HttpStatusCode.OK, result.Status);
        var page = result.List();
        Assert.Equal(2, page.Items!.Count);
        Assert.Equal(first.CreatedAt, second.CreatedAt);
        Assert.Equal(page.Items[0].CreatedAt, page.Items[1].CreatedAt);
        var expected = new[] { first.Id!, second.Id! }.OrderBy(id => id, StringComparer.Ordinal).ToArray();
        Assert.Equal(expected, page.Items.Select(item => item.Id).ToArray());
    }

    [Fact]
    public async Task Queue_and_status_filter_together_and_total_count_is_the_match_count()
    {
        using var factory = new ApiFactory();
        var queues = new[] { TicketQueue.Payments, TicketQueue.Payments, TicketQueue.Shipping };
        var index = 0;
        factory.Classifier.Return(queues[0]);
        using var client = factory.CreateApiClient();
        var openPayments = await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-filter-1");
        index++;
        factory.Classifier.Return(queues[index]);
        var movedPayments = await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-filter-2", "moved", Samples.Description);
        factory.Classifier.Return(queues[2]);
        await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-filter-3", "shipping", Samples.Description);
        var patched = await HttpSupport.Send(
            client,
            HttpSupport.PatchStatus(movedPayments.Id!, Statuses.InProgress, Samples.RoleAgent, null));
        Assert.Equal(HttpStatusCode.OK, patched.Status);

        var result = await HttpSupport.Send(
            client,
            HttpSupport.ListTickets(Samples.RoleAgent, null, "?queue=PAYMENTS&status=OPEN"));

        Assert.Equal(HttpStatusCode.OK, result.Status);
        var page = result.List();
        Assert.Equal(1, page.TotalCount);
        var item = Assert.Single(page.Items!);
        Assert.Equal(openPayments.Id, item.Id);
        Assert.Equal("PAYMENTS", item.Queue);
        Assert.Equal(Statuses.Open, item.Status);
        Assert.All(page.Items!, candidate =>
        {
            Assert.Equal("PAYMENTS", candidate.Queue);
            Assert.Equal(Statuses.Open, candidate.Status);
        });
    }

    [Fact]
    public async Task Page_size_of_100_is_accepted_when_fewer_tickets_exist()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.General);
        using var client = factory.CreateApiClient();
        await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-pagesize");

        var result = await HttpSupport.Send(
            client,
            HttpSupport.ListTickets(Samples.RoleAgent, null, "?pageSize=100"));

        Assert.Equal(HttpStatusCode.OK, result.Status);
        var page = result.List();
        Assert.Equal(100, page.PageSize);
        Assert.Equal(1, page.TotalCount);
        Assert.Single(page.Items!);
    }

    [Fact]
    public async Task Filter_with_no_match_returns_an_empty_page()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.Payments);
        using var client = factory.CreateApiClient();
        await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-empty-filter");

        var result = await HttpSupport.Send(
            client,
            HttpSupport.ListTickets(Samples.RoleAgent, null, "?queue=SHIPPING"));

        Assert.Equal(HttpStatusCode.OK, result.Status);
        var page = result.List();
        Assert.Empty(page.Items!);
        Assert.Equal(0, page.TotalCount);
    }

    [Fact]
    public async Task Page_past_the_end_is_empty_and_keeps_the_filtered_total()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.General);
        using var client = factory.CreateApiClient();
        for (var index = 0; index < 21; index++)
        {
            await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-past-" + index);
        }

        var result = await HttpSupport.Send(
            client,
            HttpSupport.ListTickets(Samples.RoleAgent, null, "?page=3&pageSize=20"));

        Assert.Equal(HttpStatusCode.OK, result.Status);
        var page = result.List();
        Assert.Empty(page.Items!);
        Assert.Equal(21, page.TotalCount);
        Assert.Equal(3, page.Page);
        Assert.Equal(20, page.PageSize);
    }
}
