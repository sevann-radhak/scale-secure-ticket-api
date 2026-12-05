namespace TicketApi.Tests;

public sealed class Ac11ValidationTests
{
    [Theory]
    [InlineData("missing-subject")]
    [InlineData("missing-description")]
    [InlineData("whitespace-subject")]
    [InlineData("whitespace-description")]
    [InlineData("subject-too-long")]
    [InlineData("description-too-long")]
    public async Task Create_text_bounds_are_validation_errors(string name)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateApiClient();
        var payload = name switch
        {
            "missing-subject" => HttpSupport.CreatePayload(null, Samples.Description, includeSubject: false),
            "missing-description" => HttpSupport.CreatePayload(Samples.Subject, null, includeDescription: false),
            "whitespace-subject" => HttpSupport.CreatePayload("   ", Samples.Description),
            "whitespace-description" => HttpSupport.CreatePayload(Samples.Subject, "   "),
            "subject-too-long" => HttpSupport.CreatePayload(new string('s', 201), Samples.Description),
            "description-too-long" => HttpSupport.CreatePayload(Samples.Subject, new string('d', 4001)),
            _ => throw new ArgumentOutOfRangeException(nameof(name))
        };

        var result = await HttpSupport.Send(
            client,
            HttpSupport.PostTickets(Samples.RoleCustomer, Samples.CustomerA, "key-bounds", HttpSupport.JsonContent(payload)));

        result.RequireError(HttpStatusCode.BadRequest, "validation_error");
        HttpSupport.AssertEmpty(factory);
        Assert.Equal(0, factory.Classifier.CallCount);
    }

    [Theory]
    [InlineData("empty-hint")]
    [InlineData("hint-too-long")]
    [InlineData("body-customer-too-long")]
    public async Task Hint_and_body_customer_id_bounds_are_validation_errors(string name)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateApiClient();
        var payload = name switch
        {
            "empty-hint" => HttpSupport.CreatePayload(Samples.Subject, Samples.Description, categoryHint: string.Empty, includeHint: true),
            "hint-too-long" => HttpSupport.CreatePayload(Samples.Subject, Samples.Description, categoryHint: new string('h', 101), includeHint: true),
            "body-customer-too-long" => HttpSupport.CreatePayload(
                Samples.Subject,
                Samples.Description,
                bodyCustomerId: new string('b', 101),
                includeBodyCustomerId: true),
            _ => throw new ArgumentOutOfRangeException(nameof(name))
        };

        var result = await HttpSupport.Send(
            client,
            HttpSupport.PostTickets(Samples.RoleCustomer, Samples.CustomerA, "key-hint", HttpSupport.JsonContent(payload)));

        result.RequireError(HttpStatusCode.BadRequest, "validation_error");
        HttpSupport.AssertEmpty(factory);
        Assert.Null(factory.Storage.FindIdempotency(Samples.CustomerA, "key-hint", factory.Clock.GetUtcNow()));
        Assert.Equal(0, factory.Classifier.CallCount);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("patch")]
    public async Task Unknown_property_is_a_validation_error(string route)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateApiClient();
        HttpRequestMessage request = route switch
        {
            "create" => HttpSupport.PostTickets(
                Samples.RoleCustomer,
                Samples.CustomerA,
                "key-extra",
                HttpSupport.JsonContent(HttpSupport.CreatePayload(
                    Samples.Subject,
                    Samples.Description,
                    extraName: "unexpected",
                    extraValue: "nope"))),
            "patch" => HttpSupport.PatchStatus(
                Guid.NewGuid().ToString("D"),
                Statuses.InProgress,
                Samples.RoleCustomer,
                Samples.CustomerA,
                "note",
                "nope"),
            _ => throw new ArgumentOutOfRangeException(nameof(route))
        };

        var result = await HttpSupport.Send(client, request);

        result.RequireError(HttpStatusCode.BadRequest, "validation_error");
        HttpSupport.AssertEmpty(factory);
        Assert.Equal(0, factory.Classifier.CallCount);
    }

    [Fact]
    public async Task Patch_status_outside_the_enum_is_a_validation_error()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateApiClient();

        var result = await HttpSupport.Send(
            client,
            HttpSupport.PatchStatus(Guid.NewGuid().ToString("D"), "CLOSED", Samples.RoleCustomer, Samples.CustomerA));

        result.RequireError(HttpStatusCode.BadRequest, "validation_error");
        HttpSupport.AssertEmpty(factory);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("too-long")]
    [InlineData("space")]
    public async Task Illegal_idempotency_key_is_a_validation_error(string name)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateApiClient();
        string? key = name switch
        {
            "missing" => null,
            "too-long" => new string('k', 129),
            "space" => "bad key",
            _ => throw new ArgumentOutOfRangeException(nameof(name))
        };
        var request = HttpSupport.PostTickets(
            Samples.RoleCustomer,
            Samples.CustomerA,
            key,
            HttpSupport.JsonContent(HttpSupport.CreatePayload(Samples.Subject, Samples.Description)));

        var result = await HttpSupport.Send(client, request);

        result.RequireError(HttpStatusCode.BadRequest, "validation_error");
        HttpSupport.AssertEmpty(factory);
        Assert.Equal(0, factory.Classifier.CallCount);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("PATCH")]
    public async Task Unparseable_id_is_a_validation_error(string method)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateApiClient();
        var request = method == "GET"
            ? HttpSupport.GetTicket("not-a-uuid", Samples.RoleCustomer, Samples.CustomerA)
            : HttpSupport.Request(
                HttpMethod.Patch,
                "/tickets/not-a-uuid",
                Samples.RoleCustomer,
                Samples.CustomerA,
                HttpSupport.JsonContent(new Dictionary<string, object?> { ["status"] = Statuses.InProgress }),
                null);

        var result = await HttpSupport.Send(client, request);

        result.RequireError(HttpStatusCode.BadRequest, "validation_error");
        HttpSupport.AssertEmpty(factory);
    }

    [Fact]
    public async Task Agent_patch_of_an_unknown_id_with_a_status_outside_the_enum_is_a_validation_error()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateApiClient();

        var result = await HttpSupport.Send(
            client,
            HttpSupport.PatchStatus(Guid.NewGuid().ToString("D"), "CLOSED", Samples.RoleAgent, null));

        result.RequireError(HttpStatusCode.BadRequest, "validation_error");
        HttpSupport.AssertEmpty(factory);
    }

    [Fact]
    public async Task Customer_patch_of_their_own_ticket_with_a_status_outside_the_enum_is_a_validation_error()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.General);
        using var client = factory.CreateApiClient();
        var created = await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-own-invalid");
        var calls = factory.Classifier.CallCount;

        var result = await HttpSupport.Send(
            client,
            HttpSupport.PatchStatus(created.Id!, "CLOSED", Samples.RoleCustomer, Samples.CustomerA));

        result.RequireError(HttpStatusCode.BadRequest, "validation_error");
        Assert.Equal(calls, factory.Classifier.CallCount);
        var stored = factory.Storage.Find(Guid.Parse(created.Id!));
        Assert.NotNull(stored);
        Assert.Equal(TicketStatus.Open, stored.Status);
        Assert.Equal(created.UpdatedAt, stored.UpdatedAt);
    }

    [Fact]
    public async Task Customer_id_longer_than_100_code_units_is_a_validation_error()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateApiClient();
        var customerId = new string('c', 101);

        var result = await HttpSupport.Send(
            client,
            HttpSupport.PostTickets(
                Samples.RoleCustomer,
                customerId,
                "key-long-customer",
                Samples.Subject,
                Samples.Description));

        result.RequireError(HttpStatusCode.BadRequest, "validation_error");
        HttpSupport.AssertEmpty(factory);
        Assert.Equal(0, factory.Classifier.CallCount);
    }

    [Theory]
    [InlineData("?page=0")]
    [InlineData("?pageSize=0")]
    [InlineData("?pageSize=101")]
    [InlineData("?queue=payments")]
    [InlineData("?queue=PAYMENTS&queue=SHIPPING")]
    public async Task Illegal_list_query_is_a_validation_error(string query)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateApiClient();

        var result = await HttpSupport.Send(
            client,
            HttpSupport.ListTickets(Samples.RoleCustomer, Samples.CustomerA, query));

        result.RequireError(HttpStatusCode.BadRequest, "validation_error");
        HttpSupport.AssertEmpty(factory);
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PATCH")]
    public async Task Body_that_is_not_json_is_a_validation_error(string method)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateApiClient();
        var content = new StringContent("not-json", Encoding.UTF8, "application/json");
        var request = method == "POST"
            ? HttpSupport.PostTickets(Samples.RoleCustomer, Samples.CustomerA, "key-not-json", content)
            : HttpSupport.Request(
                HttpMethod.Patch,
                "/tickets/" + Guid.NewGuid().ToString("D"),
                Samples.RoleCustomer,
                Samples.CustomerA,
                content,
                null);

        var result = await HttpSupport.Send(client, request);

        result.RequireError(HttpStatusCode.BadRequest, "validation_error");
        HttpSupport.AssertEmpty(factory);
        Assert.Equal(0, factory.Classifier.CallCount);
    }

    [Theory]
    [InlineData("POST", "missing")]
    [InlineData("PATCH", "missing")]
    [InlineData("POST", "text/plain")]
    [InlineData("PATCH", "text/plain")]
    public async Task Missing_or_non_json_media_type_is_unsupported(string method, string media)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateApiClient();
        var bytes = Encoding.UTF8.GetBytes("{\"subject\":\"Card charged twice\",\"description\":\"The second charge posted today.\"}");
        if (method == "PATCH")
            bytes = Encoding.UTF8.GetBytes("{\"status\":\"IN_PROGRESS\"}");

        var content = new ByteArrayContent(bytes);
        if (media == "text/plain")
            content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");

        var path = method == "POST" ? "/tickets" : "/tickets/" + Guid.NewGuid().ToString("D");
        var request = HttpSupport.Request(
            method == "POST" ? HttpMethod.Post : HttpMethod.Patch,
            path,
            Samples.RoleCustomer,
            Samples.CustomerA,
            content,
            method == "POST" ? "key-media" : null);

        var result = await HttpSupport.Send(client, request);

        result.RequireError(HttpStatusCode.UnsupportedMediaType, "unsupported_media_type");
        HttpSupport.AssertEmpty(factory);
        Assert.Equal(0, factory.Classifier.CallCount);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(101)]
    public async Task Whitespace_only_customer_id_is_unauthorized(int length)
    {
        var customerId = new string(' ', length);
        Assert.True(string.IsNullOrWhiteSpace(customerId));
        using var factory = new ApiFactory();
        using var client = factory.CreateApiClient();

        var result = await HttpSupport.Send(
            client,
            HttpSupport.ListTickets(Samples.RoleCustomer, customerId));

        result.RequireError(HttpStatusCode.Unauthorized, "unauthorized");
        HttpSupport.AssertEmpty(factory);
        Assert.Equal(0, factory.Classifier.CallCount);
    }

    [Fact]
    public async Task Json_charset_other_than_utf8_is_unsupported()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateApiClient();
        var content = new ByteArrayContent(
            Encoding.UTF8.GetBytes("{\"subject\":\"Card charged twice\",\"description\":\"The second charge posted today.\"}"));
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json; charset=iso-8859-1");
        var request = HttpSupport.PostTickets(Samples.RoleCustomer, Samples.CustomerA, "key-charset", content);

        var result = await HttpSupport.Send(client, request);

        result.RequireError(HttpStatusCode.UnsupportedMediaType, "unsupported_media_type");
        HttpSupport.AssertEmpty(factory);
        Assert.Equal(0, factory.Classifier.CallCount);
    }

    [Fact]
    public async Task Post_body_of_exactly_65536_bytes_is_not_too_large()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.General);
        using var client = factory.CreateApiClient();
        var core = Encoding.UTF8.GetBytes(
            "{\"subject\":\"Card charged twice\",\"description\":\"The second charge posted today.\"}");
        var body = new byte[65536];
        core.CopyTo(body, 0);
        body.AsSpan(core.Length).Fill((byte)' ');
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        var request = HttpSupport.PostTickets(Samples.RoleCustomer, Samples.CustomerA, "key-exact", content);

        var result = await HttpSupport.Send(client, request);

        Assert.NotEqual(HttpStatusCode.RequestEntityTooLarge, result.Status);
        Assert.Equal(HttpStatusCode.Created, result.Status);
        Assert.Equal(1, factory.Storage.List(null, null, null, 1, 20).TotalCount);
    }

    [Fact]
    public async Task Post_body_over_65536_bytes_is_payload_too_large()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateApiClient();
        var content = new ByteArrayContent(new byte[65537]);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        var request = HttpSupport.PostTickets(Samples.RoleCustomer, Samples.CustomerA, "key-large", content);

        var result = await HttpSupport.Send(client, request);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, result.Status);
        result.RequireError(HttpStatusCode.RequestEntityTooLarge, "payload_too_large");
        HttpSupport.AssertEmpty(factory);
        Assert.Equal(0, factory.Classifier.CallCount);
    }

    [Fact]
    public async Task Agent_post_without_content_type_is_forbidden()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateApiClient();
        var content = new ByteArrayContent(
            Encoding.UTF8.GetBytes("{\"subject\":\"Card charged twice\",\"description\":\"The second charge posted today.\"}"));
        var request = HttpSupport.PostTickets(Samples.RoleAgent, null, "key-agent-media", content);

        var result = await HttpSupport.Send(client, request);

        result.RequireError(HttpStatusCode.Forbidden, "forbidden");
        HttpSupport.AssertEmpty(factory);
        Assert.Equal(0, factory.Classifier.CallCount);
    }

    [Theory]
    [InlineData("missing-role")]
    [InlineData("unknown-role")]
    [InlineData("missing-customer")]
    public async Task Missing_or_unknown_identity_is_unauthorized(string name)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateApiClient();
        HttpRequestMessage request = name switch
        {
            "missing-role" => HttpSupport.Request(HttpMethod.Get, "/tickets", null, null, null, null),
            "unknown-role" => HttpSupport.ListTickets("admin", Samples.CustomerA),
            "missing-customer" => HttpSupport.PostTickets(
                Samples.RoleCustomer,
                null,
                "key-no-customer",
                HttpSupport.JsonContent(HttpSupport.CreatePayload(Samples.Subject, Samples.Description))),
            _ => throw new ArgumentOutOfRangeException(nameof(name))
        };

        var result = await HttpSupport.Send(client, request);

        result.RequireError(HttpStatusCode.Unauthorized, "unauthorized");
        HttpSupport.AssertEmpty(factory);
        Assert.Equal(0, factory.Classifier.CallCount);
    }
}
