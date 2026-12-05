namespace TicketApi.Tests;

public sealed class Ac05FallbackTests
{
    [Fact]
    public async Task Internal_timeout_stores_general_inside_the_virtual_budget_and_ignores_a_late_result()
    {
        using var factory = new ApiFactory();
        factory.Classifier.ReturnAfterCancel(TicketQueue.Payments);
        using var client = factory.CreateApiClient();
        var started = factory.Clock.GetUtcNow();
        var pending = client.SendAsync(Request("key-timeout"));
        try
        {
            var entered = factory.Classifier.WhenCalled(1);
            await Task.WhenAny(entered, pending);
            if (!entered.IsCompleted)
            {
                var early = await HttpSupport.Read(pending);
                Assert.Fail(
                    $"Create finished before classification started: {(int)early.Status} {HttpSupport.Preview(early.Body)}");
            }

            factory.Clock.Advance(TestTiming.ClassificationBudget - TimeSpan.FromMilliseconds(1));
            await Task.Yield();
            Assert.False(pending.IsCompleted);
            Assert.Equal(0, factory.Classifier.CancellationCount);

            factory.Clock.Advance(TimeSpan.FromMilliseconds(1));
            var result = await HttpSupport.Read(pending);
            Assert.Equal(HttpStatusCode.Created, result.Status);
            var ticket = result.Ticket();
            Assert.Equal("GENERAL", ticket.Queue);
            Assert.Equal(1, factory.Classifier.CallCount);
            Assert.True(factory.Classifier.CancellationCount >= 1);
            Assert.True(factory.Clock.GetUtcNow() - started <= TimeSpan.FromSeconds(2));
            Assert.Equal(TestTiming.ClassificationBudget, factory.Clock.GetUtcNow() - started);
            HttpSupport.AssertStored(factory, ticket);
            Assert.Equal("fallback_timeout", factory.Logs.RequireEvent("TicketCreateCompleted").Property("classificationResult"));
            factory.Metrics.AssertSingleResult("fallback_timeout");

            var fetched = await HttpSupport.Send(
                client,
                HttpSupport.GetTicket(ticket.Id!, Samples.RoleCustomer, Samples.CustomerA));
            Assert.Equal(HttpStatusCode.OK, fetched.Status);
            Assert.Equal("GENERAL", fetched.Ticket().Queue);
            Assert.Equal(TicketQueue.General, factory.Storage.Find(Guid.Parse(ticket.Id!))!.Queue);
        }
        finally
        {
            factory.Classifier.ReleaseAll(new ClassifierReply.Recognized(TicketQueue.General));
        }
    }

    [Fact]
    public async Task Classifier_throw_stores_general_with_fallback_error()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Throw(new InvalidOperationException("classifier-down"));
        using var client = factory.CreateApiClient();

        var ticket = await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-error");

        Assert.Equal("GENERAL", ticket.Queue);
        Assert.Equal(1, factory.Classifier.CallCount);
        HttpSupport.AssertStored(factory, ticket);
        Assert.Equal("fallback_error", factory.Logs.RequireEvent("TicketCreateCompleted").Property("classificationResult"));
        factory.Metrics.AssertSingleResult("fallback_error");
    }

    [Fact]
    public async Task Unrecognized_classifier_value_stores_general_with_fallback_invalid()
    {
        using var factory = new ApiFactory();
        factory.Classifier.ReturnUnrecognized();
        using var client = factory.CreateApiClient();

        var ticket = await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-invalid");

        Assert.Equal("GENERAL", ticket.Queue);
        Assert.Equal(1, factory.Classifier.CallCount);
        HttpSupport.AssertStored(factory, ticket);
        Assert.Equal("fallback_invalid", factory.Logs.RequireEvent("TicketCreateCompleted").Property("classificationResult"));
        factory.Metrics.AssertSingleResult("fallback_invalid");
    }

    [Fact]
    public async Task Caller_cancel_before_commit_stores_nothing_and_a_later_create_returns_201()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Hold();
        using var client = factory.CreateApiClient();
        using var cancellation = new CancellationTokenSource();
        var pending = client.SendAsync(Request("key-cancel"), cancellation.Token);
        try
        {
            var entered = factory.Classifier.WhenCalled(1);
            await Task.WhenAny(entered, pending);
            if (!entered.IsCompleted)
            {
                var early = await HttpSupport.Read(pending);
                Assert.Fail(
                    $"Create finished before classification started: {(int)early.Status} {HttpSupport.Preview(early.Body)}");
            }

            cancellation.Cancel();
            await ObserveAborted(pending);
            HttpSupport.AssertEmpty(factory);
            Assert.Null(factory.Storage.FindIdempotency(Samples.CustomerA, "key-cancel", factory.Clock.GetUtcNow()));
            factory.Metrics.AssertSingleResult("caller_cancelled");

            factory.Classifier.Return(TicketQueue.Payments);
            var created = await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-cancel");
            Assert.Equal("PAYMENTS", created.Queue);
            Assert.Equal(2, factory.Classifier.CallCount);
            Assert.Equal(1, factory.Storage.List(null, null, null, 1, 20).TotalCount);
        }
        finally
        {
            factory.Classifier.ReleaseAll(new ClassifierReply.Recognized(TicketQueue.Payments));
        }
    }

    [Fact]
    public async Task Leader_cancellation_stores_one_ticket_and_the_committer_classifies_at_most_once()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Hold();
        using var client = factory.CreateApiClient();
        using var leaderCancellation = new CancellationTokenSource();
        var leader = client.SendAsync(Request("key-promote"), leaderCancellation.Token);
        try
        {
            var entered = factory.Classifier.WhenCalled(1);
            await Task.WhenAny(entered, leader);
            if (!entered.IsCompleted)
            {
                var early = await HttpSupport.Read(leader);
                Assert.Fail(
                    $"Leader finished before classification started: {(int)early.Status} {HttpSupport.Preview(early.Body)}");
            }

            var waiter = client.SendAsync(Request("key-promote"));
            await HttpSupport.AwaitReady(factory.Gate.WhenTwoEntered(), waiter);
            var callsBeforeCancel = factory.Classifier.CallCount;
            leaderCancellation.Cancel();
            await ObserveAborted(leader);

            var secondCall = factory.Classifier.WhenCalled(2);
            await HttpSupport.AwaitReady(secondCall, waiter);
            if (secondCall.IsCompleted)
                factory.Classifier.ReleaseAll(new ClassifierReply.Recognized(TicketQueue.Payments));

            ApiResult waiterResult;
            try
            {
                waiterResult = await HttpSupport.Read(waiter);
            }
            catch (OperationCanceledException)
            {
                Assert.Fail("The waiter was cancelled with the leader.");
                throw;
            }

            Assert.Equal(HttpStatusCode.Created, waiterResult.Status);
            var ticket = waiterResult.Ticket();
            Assert.True(factory.Classifier.CallCount - callsBeforeCancel <= 1);
            Assert.Equal(1, factory.Storage.List(null, null, null, 1, 20).TotalCount);
            var hit = factory.Storage.FindIdempotency(Samples.CustomerA, "key-promote", factory.Clock.GetUtcNow());
            Assert.NotNull(hit);
            Assert.Equal(Guid.Parse(ticket.Id!), hit.TicketId);
        }
        finally
        {
            factory.Classifier.ReleaseAll(new ClassifierReply.Recognized(TicketQueue.Payments));
        }
    }

    [Fact]
    public async Task Fallback_queue_stays_general_on_get_and_replay_does_not_classify()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Throw(new InvalidOperationException("classifier-down"));
        using var client = factory.CreateApiClient();
        var created = await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-fallback");
        Assert.Equal("GENERAL", created.Queue);
        var samples = factory.Metrics.Samples().Count;

        var fetched = await HttpSupport.Send(
            client,
            HttpSupport.GetTicket(created.Id!, Samples.RoleCustomer, Samples.CustomerA));
        Assert.Equal(HttpStatusCode.OK, fetched.Status);
        Assert.Equal("GENERAL", fetched.Ticket().Queue);

        var replay = await HttpSupport.Send(
            client,
            HttpSupport.PostTickets(
                Samples.RoleCustomer,
                Samples.CustomerA,
                "key-fallback",
                Samples.Subject,
                Samples.Description));
        Assert.Equal(HttpStatusCode.OK, replay.Status);
        var ticket = replay.Ticket();
        Assert.Equal(created.Id, ticket.Id);
        Assert.Equal("GENERAL", ticket.Queue);
        Assert.Equal(1, factory.Classifier.CallCount);
        Assert.Equal(samples, factory.Metrics.Samples().Count);
        Assert.Equal(TicketQueue.General, factory.Storage.Find(Guid.Parse(created.Id!))!.Queue);
    }

    private static HttpRequestMessage Request(string key) =>
        HttpSupport.PostTickets(
            Samples.RoleCustomer,
            Samples.CustomerA,
            key,
            Samples.Subject,
            Samples.Description,
            Samples.Hint,
            includeHint: true);

    private static async Task ObserveAborted(Task<HttpResponseMessage> pending)
    {
        try
        {
            using var response = await pending;
        }
        catch (OperationCanceledException)
        {
        }
    }
}
