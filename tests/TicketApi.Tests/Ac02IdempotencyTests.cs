namespace TicketApi.Tests;

public sealed class Ac02IdempotencyTests
{
    [Fact]
    public async Task Replay_before_expiry_returns_the_current_ticket_without_classifying_again()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.Payments);
        using var client = factory.CreateApiClient();
        var created = await Create(client, "K");
        var patched = await HttpSupport.Send(
            client,
            HttpSupport.PatchStatus(created.Id!, Statuses.InProgress, Samples.RoleAgent, null));
        Assert.Equal(HttpStatusCode.OK, patched.Status);

        factory.Clock.Advance(TestTiming.IdempotencyLifetime - TimeSpan.FromMilliseconds(1));
        var calls = factory.Classifier.CallCount;
        var replay = await HttpSupport.Send(client, SameRequest());

        Assert.Equal(HttpStatusCode.OK, replay.Status);
        var ticket = replay.Ticket();
        Assert.Equal(created.Id, ticket.Id);
        Assert.Equal(Statuses.InProgress, ticket.Status);
        Assert.NotNull(replay.Location);
        Assert.EndsWith(ticket.Id, replay.Location, StringComparison.Ordinal);
        Assert.Equal(calls, factory.Classifier.CallCount);
        Assert.Equal(1, factory.Storage.List(null, null, null, 1, 20).TotalCount);
        var hit = factory.Storage.FindIdempotency(Samples.CustomerA, "K", factory.Clock.GetUtcNow());
        Assert.NotNull(hit);
        Assert.Equal(Guid.Parse(created.Id!), hit.TicketId);
    }

    [Fact]
    public async Task Replay_at_exact_expiry_creates_a_new_ticket_and_keeps_the_original()
    {
        await AssertExpiredReplay(TestTiming.IdempotencyLifetime);
    }

    [Fact]
    public async Task Replay_after_expiry_creates_a_new_ticket_and_keeps_the_original()
    {
        await AssertExpiredReplay(TestTiming.IdempotencyLifetime + TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task Same_key_for_another_customer_creates_a_different_ticket()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.Shipping);
        using var client = factory.CreateApiClient();
        var owned = await Create(client, "K");

        var other = await HttpSupport.Send(
            client,
            HttpSupport.PostTickets(
                Samples.RoleCustomer,
                Samples.CustomerB,
                "K",
                Samples.Subject,
                Samples.Description));

        Assert.Equal(HttpStatusCode.Created, other.Status);
        var created = other.Ticket();
        Assert.NotEqual(owned.Id, created.Id);
        Assert.Equal(2, factory.Classifier.CallCount);
        var again = await HttpSupport.Send(
            client,
            HttpSupport.GetTicket(owned.Id!, Samples.RoleCustomer, Samples.CustomerA));
        Assert.Equal(HttpStatusCode.OK, again.Status);
        var reread = again.Ticket();
        Assert.Equal(owned.Id, reread.Id);
        Assert.Equal(owned.Subject, reread.Subject);
        Assert.Equal(Statuses.Open, reread.Status);
        var hitA = factory.Storage.FindIdempotency(Samples.CustomerA, "K", factory.Clock.GetUtcNow());
        var hitB = factory.Storage.FindIdempotency(Samples.CustomerB, "K", factory.Clock.GetUtcNow());
        Assert.NotNull(hitA);
        Assert.NotNull(hitB);
        Assert.Equal(Guid.Parse(owned.Id!), hitA.TicketId);
        Assert.Equal(Guid.Parse(created.Id!), hitB.TicketId);
    }

    [Fact]
    public async Task Concurrent_same_body_creates_one_ticket_and_classifies_once()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateApiClient();
        var release = new ClassifierReply.Recognized(TicketQueue.Payments);
        var (left, right) = await HttpSupport.SendPair(
            factory,
            client,
            SameRequest(),
            SameRequest(),
            release);

        var statuses = new[] { left.Status, right.Status };
        Assert.Contains(HttpStatusCode.Created, statuses);
        Assert.Contains(HttpStatusCode.OK, statuses);
        var leftTicket = left.Ticket();
        var rightTicket = right.Ticket();
        Assert.Equal(leftTicket.Id, rightTicket.Id);
        Assert.Equal(1, factory.Classifier.CallCount);
        Assert.Equal(1, factory.Storage.List(null, null, null, 1, 20).TotalCount);
        var hit = factory.Storage.FindIdempotency(Samples.CustomerA, "K", factory.Clock.GetUtcNow());
        Assert.NotNull(hit);
        Assert.Equal(Guid.Parse(leftTicket.Id!), hit.TicketId);
    }

    [Fact]
    public async Task Store_failure_during_concurrent_create_rolls_back_and_a_retry_commits()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateApiClient();
        var started = factory.Clock.GetUtcNow();
        factory.FailNextCommit();
        var release = new ClassifierReply.Recognized(TicketQueue.Account);
        var (left, right) = await HttpSupport.SendPair(
            factory,
            client,
            SameRequest(),
            SameRequest(),
            release);

        left.RequireError(HttpStatusCode.InternalServerError, "internal_error", Samples.Subject);
        right.RequireError(HttpStatusCode.InternalServerError, "internal_error", Samples.Subject);
        Assert.Equal(1, factory.Classifier.CallCount);
        HttpSupport.AssertEmpty(factory);
        Assert.Null(factory.Storage.FindIdempotency(Samples.CustomerA, "K", factory.Clock.GetUtcNow()));
        Assert.True(factory.Clock.GetUtcNow() - started <= TimeSpan.FromSeconds(2));

        factory.Classifier.Return(TicketQueue.Account);
        var retry = await HttpSupport.Send(client, SameRequest());
        Assert.Equal(HttpStatusCode.Created, retry.Status);
        Assert.Equal(2, factory.Classifier.CallCount);
        Assert.Equal(1, factory.Storage.List(null, null, null, 1, 20).TotalCount);
        var ticket = retry.Ticket();
        var hit = factory.Storage.FindIdempotency(Samples.CustomerA, "K", factory.Clock.GetUtcNow());
        Assert.NotNull(hit);
        Assert.Equal(Guid.Parse(ticket.Id!), hit.TicketId);
    }

    [Fact]
    public async Task Create_sweeps_an_expired_record_keeps_the_ticket_and_leaves_a_live_record()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.General);
        using var client = factory.CreateApiClient();
        var expired = await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-a");
        factory.Clock.Advance(TimeSpan.FromHours(23));
        var live = await HttpSupport.CreateTicket(client, Samples.CustomerB, "key-b");
        factory.Clock.Advance(TimeSpan.FromHours(1));

        var third = await HttpSupport.CreateTicket(client, Samples.CustomerC, "key-c");
        var now = factory.Clock.GetUtcNow();

        Assert.Null(factory.Storage.FindIdempotency(Samples.CustomerA, "key-a", now));
        var expiredTicket = factory.Storage.Find(Guid.Parse(expired.Id!));
        Assert.NotNull(expiredTicket);
        Assert.Equal(expired.Subject, expiredTicket.Subject);
        var liveHit = factory.Storage.FindIdempotency(Samples.CustomerB, "key-b", now);
        Assert.NotNull(liveHit);
        Assert.Equal(Guid.Parse(live.Id!), liveHit.TicketId);
        var thirdHit = factory.Storage.FindIdempotency(Samples.CustomerC, "key-c", now);
        Assert.NotNull(thirdHit);
        Assert.Equal(Guid.Parse(third.Id!), thirdHit.TicketId);
        Assert.NotEqual(expired.Id, third.Id);
    }

    [Fact]
    public async Task Sweep_deletes_an_expired_row_instead_of_only_hiding_it()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.General);
        using var client = factory.CreateApiClient();
        var created = await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-a");
        var storedAt = factory.Clock.GetUtcNow();
        Assert.NotNull(factory.Storage.FindIdempotency(Samples.CustomerA, "key-a", storedAt));

        factory.Clock.Advance(TimeSpan.FromHours(24));
        Assert.NotNull(factory.Storage.FindIdempotency(Samples.CustomerA, "key-a", storedAt));
        Assert.Null(factory.Storage.FindIdempotency(Samples.CustomerA, "key-a", factory.Clock.GetUtcNow()));

        await HttpSupport.CreateTicket(client, Samples.CustomerB, "key-b");

        Assert.Null(factory.Storage.FindIdempotency(Samples.CustomerA, "key-a", storedAt));
        Assert.NotNull(factory.Storage.Find(Guid.Parse(created.Id!)));
        Assert.NotNull(factory.Storage.FindIdempotency(Samples.CustomerB, "key-b", factory.Clock.GetUtcNow()));
    }

    private static async Task AssertExpiredReplay(TimeSpan age)
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.Payments);
        using var client = factory.CreateApiClient();
        var original = await Create(client, "K");
        var calls = factory.Classifier.CallCount;
        factory.Clock.Advance(age);

        var replay = await HttpSupport.Send(client, SameRequest());

        Assert.Equal(HttpStatusCode.Created, replay.Status);
        var created = replay.Ticket();
        Assert.NotEqual(original.Id, created.Id);
        Assert.Equal(calls + 1, factory.Classifier.CallCount);
        Assert.NotNull(factory.Storage.Find(Guid.Parse(original.Id!)));
        Assert.Equal(2, factory.Storage.List(null, null, null, 1, 20).TotalCount);
        var hit = factory.Storage.FindIdempotency(Samples.CustomerA, "K", factory.Clock.GetUtcNow());
        Assert.NotNull(hit);
        Assert.Equal(Guid.Parse(created.Id!), hit.TicketId);
    }

    private static Task<TicketDto> Create(HttpClient client, string key) =>
        HttpSupport.CreateTicket(client, Samples.CustomerA, key);

    private static HttpRequestMessage SameRequest() =>
        HttpSupport.PostTickets(
            Samples.RoleCustomer,
            Samples.CustomerA,
            "K",
            Samples.Subject,
            Samples.Description);
}
