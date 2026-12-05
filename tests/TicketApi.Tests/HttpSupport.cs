namespace TicketApi.Tests;

internal static class Samples
{
    public const string RoleCustomer = "customer";

    public const string RoleAgent = "agent";

    public const string CustomerA = "cust-a";

    public const string CustomerB = "cust-b";

    public const string CustomerC = "cust-c";

    public const string Subject = "Card charged twice";

    public const string Description = "The second charge posted today.";

    public const string Hint = "payments";
}

internal static class Sentinels
{
    public const string Subject = "SUBJECTSENTINEL9F3A";

    public const string Description = "DESCRIPTIONSENTINEL9F3A";

    public const string Hint = "HINTSENTINEL9F3A";

    public const string Customer = "CUSTOMERSENTINEL9F3A";

    public const string Key = "KEYSENTINEL9F3A";

    public const string ExceptionMessage = "EXCEPTIONSENTINEL9F3A";

    public static readonly string[] Request = [Subject, Description, Hint, Customer, Key];
}

internal static class Queues
{
    public static string ToJson(TicketQueue queue) => queue switch
    {
        TicketQueue.Payments => "PAYMENTS",
        TicketQueue.Shipping => "SHIPPING",
        TicketQueue.Account => "ACCOUNT",
        TicketQueue.General => "GENERAL",
        _ => throw new ArgumentOutOfRangeException(nameof(queue))
    };

    public static TicketQueue Parse(string queue) => queue switch
    {
        "PAYMENTS" => TicketQueue.Payments,
        "SHIPPING" => TicketQueue.Shipping,
        "ACCOUNT" => TicketQueue.Account,
        "GENERAL" => TicketQueue.General,
        _ => throw new ArgumentOutOfRangeException(nameof(queue))
    };
}

internal static class Statuses
{
    public const string Open = "OPEN";

    public const string InProgress = "IN_PROGRESS";

    public const string Resolved = "RESOLVED";

    public static string ToJson(TicketStatus status) => status switch
    {
        TicketStatus.Open => Open,
        TicketStatus.InProgress => InProgress,
        TicketStatus.Resolved => Resolved,
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    };
}

internal sealed record TicketDto(
    string? Id,
    string? CustomerId,
    string? Subject,
    string? Description,
    string? CategoryHint,
    string? Queue,
    string? Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

internal sealed record TicketListDto(
    List<TicketDto>? Items,
    int Page,
    int PageSize,
    int TotalCount);

internal sealed record ErrorDto(string? Code, string? Message);

internal sealed record ApiResult(
    HttpStatusCode Status,
    string Body,
    string? RequestId,
    string? Location,
    string? ContentType)
{
    public TicketDto Ticket()
    {
        Assert.Equal("application/json", ContentType);
        var ticket = JsonSerializer.Deserialize<TicketDto>(Body, HttpSupport.Json);
        Assert.NotNull(ticket);
        Assert.False(string.IsNullOrWhiteSpace(ticket.Id));
        using var document = JsonDocument.Parse(Body);
        foreach (var name in new[]
        {
            "id", "customerId", "subject", "description", "categoryHint", "queue", "status", "createdAt", "updatedAt"
        })
        {
            Assert.True(document.RootElement.TryGetProperty(name, out _), "Missing JSON property " + name);
        }

        return ticket;
    }

    public TicketListDto List()
    {
        Assert.Equal("application/json", ContentType);
        var list = JsonSerializer.Deserialize<TicketListDto>(Body, HttpSupport.Json);
        Assert.NotNull(list);
        Assert.NotNull(list.Items);
        using var document = JsonDocument.Parse(Body);
        foreach (var name in new[] { "items", "page", "pageSize", "totalCount" })
            Assert.True(document.RootElement.TryGetProperty(name, out _), "Missing JSON property " + name);

        return list;
    }

    public ErrorDto RequireError(HttpStatusCode status, string code, params string[] absent)
    {
        if (Status != status)
        {
            Assert.Fail(
                $"Expected {(int)status} {code} but got {(int)Status}. Body: {HttpSupport.Preview(Body)}");
        }

        Assert.Equal("application/json", ContentType);
        Assert.False(string.IsNullOrWhiteSpace(RequestId));
        using var document = JsonDocument.Parse(Body);
        var names = document.RootElement.EnumerateObject().Select(property => property.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(new[] { "code", "message" }, names);
        var error = JsonSerializer.Deserialize<ErrorDto>(Body, HttpSupport.Json);
        Assert.NotNull(error);
        Assert.Equal(code, error.Code);
        foreach (var fragment in absent)
            Assert.DoesNotContain(fragment, Body, StringComparison.Ordinal);

        return error;
    }
}

internal static class HttpSupport
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static HttpRequestMessage Request(
        HttpMethod method,
        string path,
        string? role,
        string? customerId,
        HttpContent? content,
        string? idempotencyKey)
    {
        var request = new HttpRequestMessage(method, path);
        if (content is not null)
            request.Content = content;

        if (role is not null)
            request.Headers.TryAddWithoutValidation("X-Role", role);

        if (customerId is not null)
            request.Headers.TryAddWithoutValidation("X-Customer-Id", customerId);

        if (idempotencyKey is not null)
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);

        return request;
    }

    public static StringContent JsonContent(IReadOnlyDictionary<string, object?> payload) =>
        new(JsonSerializer.Serialize(payload, Json), Encoding.UTF8, "application/json");

    public static Dictionary<string, object?> CreatePayload(
        string? subject,
        string? description,
        bool includeSubject = true,
        bool includeDescription = true,
        string? categoryHint = null,
        bool includeHint = false,
        string? bodyCustomerId = null,
        bool includeBodyCustomerId = false,
        string? extraName = null,
        string? extraValue = null)
    {
        var payload = new Dictionary<string, object?>();
        if (includeSubject)
            payload["subject"] = subject;

        if (includeDescription)
            payload["description"] = description;

        if (includeBodyCustomerId)
            payload["customerId"] = bodyCustomerId;

        if (includeHint)
            payload["categoryHint"] = categoryHint;

        if (extraName is not null)
            payload[extraName] = extraValue;

        return payload;
    }

    public static HttpRequestMessage PostTickets(
        string? role,
        string? customerId,
        string? idempotencyKey,
        HttpContent? content) =>
        Request(HttpMethod.Post, "/tickets", role, customerId, content, idempotencyKey);

    public static HttpRequestMessage PostTickets(
        string role,
        string customerId,
        string idempotencyKey,
        string subject,
        string description,
        string? categoryHint = null,
        bool includeHint = false,
        string? bodyCustomerId = null,
        bool includeBodyCustomerId = false) =>
        PostTickets(
            role,
            customerId,
            idempotencyKey,
            JsonContent(CreatePayload(
                subject,
                description,
                categoryHint: categoryHint,
                includeHint: includeHint,
                bodyCustomerId: bodyCustomerId,
                includeBodyCustomerId: includeBodyCustomerId)));

    public static HttpRequestMessage GetTicket(string id, string role, string? customerId) =>
        Request(HttpMethod.Get, "/tickets/" + id, role, customerId, null, null);

    public static HttpRequestMessage ListTickets(string role, string? customerId, string query = "") =>
        Request(HttpMethod.Get, "/tickets" + query, role, customerId, null, null);

    public static HttpRequestMessage PatchStatus(
        string id,
        string status,
        string role,
        string? customerId,
        string? extraName = null,
        string? extraValue = null)
    {
        var payload = new Dictionary<string, object?> { ["status"] = status };
        if (extraName is not null)
            payload[extraName] = extraValue;

        return Request(HttpMethod.Patch, "/tickets/" + id, role, customerId, JsonContent(payload), null);
    }

    public static async Task<ApiResult> Send(HttpClient client, HttpRequestMessage request)
    {
        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        response.Headers.TryGetValues("X-Request-Id", out var requestIds);
        response.Headers.TryGetValues("Location", out var locations);
        return new ApiResult(
            response.StatusCode,
            body,
            requestIds?.SingleOrDefault(),
            locations?.SingleOrDefault(),
            response.Content.Headers.ContentType?.MediaType);
    }

    public static async Task<ApiResult> Read(Task<HttpResponseMessage> responseTask)
    {
        using var response = await responseTask;
        var body = await response.Content.ReadAsStringAsync();
        response.Headers.TryGetValues("X-Request-Id", out var requestIds);
        response.Headers.TryGetValues("Location", out var locations);
        return new ApiResult(
            response.StatusCode,
            body,
            requestIds?.SingleOrDefault(),
            locations?.SingleOrDefault(),
            response.Content.Headers.ContentType?.MediaType);
    }

    public static async Task<TicketDto> CreateTicket(
        HttpClient client,
        string customerId,
        string key,
        string? subject = null,
        string? description = null,
        string? categoryHint = null,
        bool includeHint = false,
        string? bodyCustomerId = null,
        bool includeBodyCustomerId = false)
    {
        var result = await Send(
            client,
            PostTickets(
                Samples.RoleCustomer,
                customerId,
                key,
                subject ?? Samples.Subject,
                description ?? Samples.Description,
                categoryHint,
                includeHint,
                bodyCustomerId,
                includeBodyCustomerId));
        if (result.Status != HttpStatusCode.Created)
        {
            Assert.Fail(
                $"Expected 201 but got {(int)result.Status}. Body: {Preview(result.Body)}");
        }

        var ticket = result.Ticket();
        Assert.False(string.IsNullOrWhiteSpace(result.RequestId));
        return ticket;
    }

    public static async Task<(ApiResult Left, ApiResult Right)> SendPair(
        ApiFactory factory,
        HttpClient client,
        HttpRequestMessage left,
        HttpRequestMessage right,
        ClassifierReply release)
    {
        factory.Classifier.Hold();
        var leftTask = client.SendAsync(left);
        var rightTask = client.SendAsync(right);
        try
        {
            var ready = Task.WhenAll(factory.Classifier.WhenCalled(1), factory.Gate.WhenTwoEntered());
            var settled = Task.WhenAll(leftTask, rightTask);
            await AwaitReady(ready, settled);
            factory.Classifier.ReleaseAll(release);
            return (await Read(leftTask), await Read(rightTask));
        }
        finally
        {
            factory.Classifier.ReleaseAll(release);
        }
    }

    public static async Task AwaitReady(Task ready, Task settled)
    {
        var guard = Task.Delay(TestTiming.HangGuard);
        var winner = await Task.WhenAny(ready, settled, guard);
        if (ReferenceEquals(winner, guard))
        {
            Assert.Fail(
                "In-process handshake was not reached and the HTTP calls did not finish within the hang guard. Virtual time was not the limit.");
        }
    }

    public static void AssertStored(ApiFactory factory, TicketDto ticket)
    {
        var stored = factory.Storage.Find(Guid.Parse(ticket.Id!));
        Assert.NotNull(stored);
        Assert.Equal(ticket.CustomerId, stored.CustomerId);
        Assert.Equal(ticket.Subject, stored.Subject);
        Assert.Equal(ticket.Description, stored.Description);
        Assert.Equal(ticket.CategoryHint, stored.CategoryHint);
        Assert.Equal(ticket.Queue, Queues.ToJson(stored.Queue));
        Assert.Equal(ticket.Status, Statuses.ToJson(stored.Status));
        Assert.Equal(ticket.CreatedAt, stored.CreatedAt);
        Assert.Equal(ticket.UpdatedAt, stored.UpdatedAt);
    }

    public static void AssertEmpty(ApiFactory factory)
    {
        var page = factory.Storage.List(null, null, null, 1, 100);
        Assert.Empty(page.Items);
        Assert.Equal(0, page.TotalCount);
    }

    public static void AssertLogsAndMetricsClean(ApiFactory factory, params string[] sentinels)
    {
        var dump = factory.Logs.Dump() + Environment.NewLine + factory.Metrics.Dump();
        foreach (var sentinel in sentinels)
            Assert.DoesNotContain(sentinel, dump, StringComparison.Ordinal);
    }

    public static void AssertNoLeak(ApiFactory factory, string body, params string[] sentinels)
    {
        AssertLogsAndMetricsClean(factory, sentinels);
        foreach (var sentinel in sentinels)
            Assert.DoesNotContain(sentinel, body, StringComparison.Ordinal);
    }

    public static string Preview(string body) => body.Length <= 500 ? body : body[..500] + "...";
}
