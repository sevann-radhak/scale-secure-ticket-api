namespace TicketApi.Tests;

public sealed class Ac10ObservabilityTests
{
    [Fact]
    public async Task Successful_create_logs_the_request_id_and_one_assigned_sample_without_sentinels()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.Payments);
        using var client = factory.CreateApiClient();

        var result = await HttpSupport.Send(client, SentinelCreate());

        Assert.Equal(HttpStatusCode.Created, result.Status);
        var ticket = result.Ticket();
        var entry = factory.Logs.RequireEvent("TicketCreateCompleted");
        Assert.Equal(result.RequestId, entry.Property("requestId"));
        Assert.Equal(ticket.Id, entry.Property("ticketId"));
        Assert.Equal(ticket.Queue, entry.Property("queue"));
        Assert.Equal("assigned", entry.Property("classificationResult"));
        Assert.True(entry.Number("classificationLatencyMs") >= 0);
        Assert.Equal(201, entry.Number("httpStatus"));
        Assert.True(entry.Number("durationMs") >= 0);
        Assert.Equal(Samples.RoleCustomer, entry.Property("role"));
        factory.Metrics.AssertSingleResult("assigned");
        HttpSupport.AssertLogsAndMetricsClean(factory, Sentinels.Request);
    }

    [Fact]
    public async Task Validation_error_message_and_logs_do_not_contain_sentinels()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateApiClient();
        var payload = HttpSupport.CreatePayload(
            Sentinels.Subject,
            Sentinels.Description,
            categoryHint: Sentinels.Hint,
            includeHint: true,
            extraName: "unexpected",
            extraValue: "nope");
        var request = HttpSupport.PostTickets(
            Samples.RoleCustomer,
            Sentinels.Customer,
            Sentinels.Key,
            HttpSupport.JsonContent(payload));

        var result = await HttpSupport.Send(client, request);

        var error = result.RequireError(HttpStatusCode.BadRequest, "validation_error", Sentinels.Request);
        Assert.DoesNotContain(Sentinels.Subject, error.Message ?? string.Empty, StringComparison.Ordinal);
        var entry = factory.Logs.RequireEvent("RequestRejected");
        Assert.Equal(result.RequestId, entry.Property("requestId"));
        Assert.Equal(400, entry.Number("httpStatus"));
        Assert.Equal("validation_error", entry.Property("errorCode"));
        HttpSupport.AssertNoLeak(factory, result.Body, Sentinels.Request);
    }

    [Fact]
    public async Task Get_and_list_events_do_not_contain_sentinels()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.General);
        using var client = factory.CreateApiClient();
        var created = await HttpSupport.Send(client, SentinelCreate());
        Assert.Equal(HttpStatusCode.Created, created.Status);
        var ticket = created.Ticket();
        var samplesAfterCreate = factory.Metrics.Samples().Count;

        var fetched = await HttpSupport.Send(
            client,
            HttpSupport.GetTicket(ticket.Id!, Samples.RoleCustomer, Sentinels.Customer));
        var listed = await HttpSupport.Send(
            client,
            HttpSupport.ListTickets(Samples.RoleAgent, null));

        Assert.Equal(HttpStatusCode.OK, fetched.Status);
        Assert.Equal(HttpStatusCode.OK, listed.Status);
        var getEvent = factory.Logs.RequireEvent("TicketGetCompleted");
        var listEvent = factory.Logs.RequireEvent("TicketListCompleted");
        Assert.Equal(fetched.RequestId, getEvent.Property("requestId"));
        Assert.Equal(ticket.Id, getEvent.Property("ticketId"));
        Assert.Equal(200, getEvent.Number("httpStatus"));
        Assert.Equal(listed.RequestId, listEvent.Property("requestId"));
        Assert.Equal(200, listEvent.Number("httpStatus"));
        Assert.Equal(1, listEvent.Number("resultCount"));
        Assert.Equal(samplesAfterCreate, factory.Metrics.Samples().Count);
        HttpSupport.AssertLogsAndMetricsClean(factory, Sentinels.Request);
        foreach (var sentinel in Sentinels.Request)
        {
            Assert.DoesNotContain(sentinel, getEvent.Dump(), StringComparison.Ordinal);
            Assert.DoesNotContain(sentinel, listEvent.Dump(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Store_failure_logs_exception_type_and_stack_without_the_exception_message()
    {
        using var factory = new ApiFactory(Sentinels.ExceptionMessage);
        factory.Classifier.Return(TicketQueue.General);
        using var client = factory.CreateApiClient();

        var result = await HttpSupport.Send(client, SentinelCreate());

        result.RequireError(HttpStatusCode.InternalServerError, "internal_error", Sentinels.Request.Append(Sentinels.ExceptionMessage).ToArray());
        var entry = factory.Logs.RequireEvent("RequestFailed");
        Assert.Equal(result.RequestId, entry.Property("requestId"));
        Assert.Equal(500, entry.Number("httpStatus"));
        Assert.Equal("internal_error", entry.Property("errorCode"));
        Assert.Equal(typeof(InvalidOperationException).FullName, entry.Property("exceptionType"));
        var stack = entry.Property("stackTrace");
        Assert.False(string.IsNullOrWhiteSpace(stack));
        Assert.DoesNotContain(Sentinels.ExceptionMessage, stack, StringComparison.Ordinal);
        HttpSupport.AssertNoLeak(factory, result.Body, Sentinels.Request.Append(Sentinels.ExceptionMessage).ToArray());
        HttpSupport.AssertEmpty(factory);
    }

    [Fact]
    public async Task Real_commit_failure_hides_its_message_from_the_log_and_body()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.General);
        factory.FailNextCommit();
        using var client = factory.CreateApiClient();

        var result = await HttpSupport.Send(
            client,
            HttpSupport.PostTickets(
                Samples.RoleCustomer,
                Samples.CustomerA,
                "key-commit",
                Samples.Subject,
                Samples.Description));

        var message = TicketCommitFailedException.DefaultMessage;
        result.RequireError(HttpStatusCode.InternalServerError, "internal_error", message, Samples.Subject);
        var entry = factory.Logs.RequireEvent("RequestFailed");
        Assert.Equal(typeof(TicketCommitFailedException).FullName, entry.Property("exceptionType"));
        Assert.DoesNotContain(message, entry.Property("stackTrace"), StringComparison.Ordinal);
        Assert.DoesNotContain(message, factory.Logs.Dump(), StringComparison.Ordinal);
        Assert.DoesNotContain(message, result.Body, StringComparison.Ordinal);
        HttpSupport.AssertEmpty(factory);
    }

    [Fact]
    public async Task Client_supplied_request_id_does_not_remove_per_request_uniqueness()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateApiClient();
        var first = await HttpSupport.Send(client, HealthWithClientRequestId());
        var second = await HttpSupport.Send(client, HealthWithClientRequestId());

        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal(HttpStatusCode.OK, second.Status);
        Assert.False(string.IsNullOrWhiteSpace(first.RequestId));
        Assert.False(string.IsNullOrWhiteSpace(second.RequestId));
        Assert.NotEqual(first.RequestId, second.RequestId);
        Assert.NotEqual(ClientRequestId, first.RequestId);
        Assert.NotEqual(ClientRequestId, second.RequestId);

        var listed = await HttpSupport.Send(client, ListWithClientRequestId());
        Assert.Equal(HttpStatusCode.OK, listed.Status);
        Assert.NotEqual(ClientRequestId, listed.RequestId);
        var entry = factory.Logs.RequireEvent("TicketListCompleted");
        Assert.Equal(listed.RequestId, entry.Property("requestId"));
        Assert.DoesNotContain(ClientRequestId, factory.Logs.Dump(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Classification:SimulatedLatencyMilliseconds", "-1")]
    [InlineData("Classification:Mode", "Nope")]
    [InlineData("Classification:Queue", "Nope")]
    public void Invalid_classification_configuration_fails_startup(string key, string value)
    {
        using var factory = new ApiFactory
        {
            ConfigurationOverrides = new Dictionary<string, string?> { [key] = value }
        };

        var thrown = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("Classification", ExceptionText(thrown), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Health_without_auth_returns_only_healthy_and_no_sentinels()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateApiClient();
        var before = factory.Logs.Entries.Count;

        var result = await HttpSupport.Send(
            client,
            HttpSupport.Request(HttpMethod.Get, "/health", null, null, null, null));

        Assert.Equal(HttpStatusCode.OK, result.Status);
        Assert.Equal("application/json", result.ContentType);
        Assert.False(string.IsNullOrWhiteSpace(result.RequestId));
        using var document = JsonDocument.Parse(result.Body);
        var properties = document.RootElement.EnumerateObject().ToArray();
        var only = Assert.Single(properties);
        Assert.Equal("status", only.Name);
        Assert.Equal("healthy", only.Value.GetString());
        foreach (var sentinel in Sentinels.Request)
            Assert.DoesNotContain(sentinel, result.Body, StringComparison.Ordinal);

        Assert.Equal(before, factory.Logs.Entries.Count);
        Assert.DoesNotContain(factory.Logs.Entries, entry => entry.IsNamed("TicketCreateCompleted"));
        Assert.Empty(factory.Metrics.Samples());
    }

    private static HttpRequestMessage HealthWithClientRequestId()
    {
        var request = HttpSupport.Request(HttpMethod.Get, "/health", null, null, null, null);
        request.Headers.TryAddWithoutValidation("X-Request-Id", ClientRequestId);
        return request;
    }

    private static HttpRequestMessage ListWithClientRequestId()
    {
        var request = HttpSupport.ListTickets(Samples.RoleAgent, null);
        request.Headers.TryAddWithoutValidation("X-Request-Id", ClientRequestId);
        return request;
    }

    private const string ClientRequestId = "client-supplied-id";

    private static string ExceptionText(Exception exception)
    {
        var seen = new HashSet<Exception>();
        var text = new StringBuilder();
        Collect(exception, text, seen);
        return text.ToString();
    }

    private static void Collect(Exception exception, StringBuilder text, HashSet<Exception> seen)
    {
        if (!seen.Add(exception))
            return;

        text.AppendLine(exception.ToString());
        if (exception is AggregateException aggregate)
        {
            foreach (var inner in aggregate.InnerExceptions)
                Collect(inner, text, seen);
        }
        else if (exception.InnerException is not null)
        {
            Collect(exception.InnerException, text, seen);
        }
    }

    private static HttpRequestMessage SentinelCreate() =>
        HttpSupport.PostTickets(
            Samples.RoleCustomer,
            Sentinels.Customer,
            Sentinels.Key,
            Sentinels.Subject,
            Sentinels.Description,
            Sentinels.Hint,
            includeHint: true);
}
