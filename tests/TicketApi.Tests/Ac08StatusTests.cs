namespace TicketApi.Tests;

public sealed class Ac08StatusTests
{
    [Fact]
    public async Task Two_legal_steps_record_the_advanced_clock()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.General);
        using var client = factory.CreateApiClient();
        var created = await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-status");
        var firstInstant = factory.Clock.GetUtcNow();

        var first = await Patch(client, created.Id!, Statuses.InProgress);
        Assert.Equal(HttpStatusCode.OK, first.Status);
        var inProgress = first.Ticket();
        Assert.Equal(Statuses.InProgress, inProgress.Status);
        Assert.Equal(firstInstant, inProgress.UpdatedAt);

        factory.Clock.Advance(TimeSpan.FromMilliseconds(1));
        var second = await Patch(client, created.Id!, Statuses.Resolved);
        Assert.Equal(HttpStatusCode.OK, second.Status);
        var resolved = second.Ticket();
        Assert.Equal(Statuses.Resolved, resolved.Status);
        Assert.Equal(factory.Clock.GetUtcNow(), resolved.UpdatedAt);
        Assert.True(resolved.UpdatedAt > inProgress.UpdatedAt);
        Assert.Equal(created.CreatedAt, resolved.CreatedAt);
        HttpSupport.AssertStored(factory, resolved);
    }

    [Fact]
    public async Task Skip_to_resolved_from_open_is_a_status_conflict()
    {
        await AssertConflictLeavesStatus(Statuses.Open, Statuses.Resolved, Statuses.Open);
    }

    [Fact]
    public async Task Open_target_is_a_status_conflict()
    {
        await AssertConflictLeavesStatus(Statuses.Open, Statuses.Open, Statuses.Open);
    }

    [Fact]
    public async Task Backward_move_from_in_progress_is_a_status_conflict()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.General);
        using var client = factory.CreateApiClient();
        var created = await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-back");
        var moved = await Patch(client, created.Id!, Statuses.InProgress);
        Assert.Equal(HttpStatusCode.OK, moved.Status);
        var before = factory.Storage.Find(Guid.Parse(created.Id!));
        Assert.NotNull(before);

        var conflict = await Patch(client, created.Id!, Statuses.Open);

        conflict.RequireError(HttpStatusCode.Conflict, "status_conflict", created.Subject!);
        var stored = factory.Storage.Find(Guid.Parse(created.Id!));
        Assert.NotNull(stored);
        Assert.Equal(TicketStatus.InProgress, stored.Status);
        Assert.Equal(before.UpdatedAt, stored.UpdatedAt);
    }

    [Fact]
    public async Task Backward_move_from_resolved_is_a_status_conflict()
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.General);
        using var client = factory.CreateApiClient();
        var created = await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-resolved");
        Assert.Equal(HttpStatusCode.OK, (await Patch(client, created.Id!, Statuses.InProgress)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Patch(client, created.Id!, Statuses.Resolved)).Status);
        var before = factory.Storage.Find(Guid.Parse(created.Id!));
        Assert.NotNull(before);

        var conflict = await Patch(client, created.Id!, Statuses.InProgress);

        Assert.Equal(HttpStatusCode.Conflict, conflict.Status);
        conflict.RequireError(HttpStatusCode.Conflict, "status_conflict", created.Subject!);
        var stored = factory.Storage.Find(Guid.Parse(created.Id!));
        Assert.NotNull(stored);
        Assert.Equal(TicketStatus.Resolved, stored.Status);
        Assert.Equal(before.UpdatedAt, stored.UpdatedAt);
    }

    [Fact]
    public async Task Concurrent_same_step_yields_one_success_and_one_conflict()
    {
        var gate = new CreateGate();
        using var factory = new ApiFactory { StatusAdvanceGate = gate };
        factory.Classifier.Return(TicketQueue.General);
        using var client = factory.CreateApiClient();
        var created = await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-race");
        var before = factory.Storage.Find(Guid.Parse(created.Id!))!.UpdatedAt;
        var leftTask = client.SendAsync(HttpSupport.PatchStatus(created.Id!, Statuses.InProgress, Samples.RoleAgent, null));
        var rightTask = client.SendAsync(HttpSupport.PatchStatus(created.Id!, Statuses.InProgress, Samples.RoleAgent, null));
        var left = await HttpSupport.Read(leftTask);
        var right = await HttpSupport.Read(rightTask);

        var statuses = new[] { left.Status, right.Status };
        Assert.Contains(HttpStatusCode.OK, statuses);
        Assert.Contains(HttpStatusCode.Conflict, statuses);
        var winner = (left.Status == HttpStatusCode.OK ? left : right).Ticket();
        var loser = left.Status == HttpStatusCode.Conflict ? left : right;
        loser.RequireError(HttpStatusCode.Conflict, "status_conflict", created.Subject!);
        Assert.Equal(Statuses.InProgress, winner.Status);
        var stored = factory.Storage.Find(Guid.Parse(created.Id!));
        Assert.NotNull(stored);
        Assert.Equal(TicketStatus.InProgress, stored.Status);
        Assert.Equal(winner.UpdatedAt, stored.UpdatedAt);
        Assert.True(stored.UpdatedAt >= before);
        Assert.Equal(2, gate.Entries);
    }

    private static async Task AssertConflictLeavesStatus(string current, string target, string expectedJson)
    {
        using var factory = new ApiFactory();
        factory.Classifier.Return(TicketQueue.General);
        using var client = factory.CreateApiClient();
        var created = await HttpSupport.CreateTicket(client, Samples.CustomerA, "key-" + target);
        Assert.Equal(current, created.Status);
        var before = factory.Storage.Find(Guid.Parse(created.Id!));
        Assert.NotNull(before);

        var conflict = await Patch(client, created.Id!, target);

        conflict.RequireError(HttpStatusCode.Conflict, "status_conflict", created.Subject!);
        var stored = factory.Storage.Find(Guid.Parse(created.Id!));
        Assert.NotNull(stored);
        Assert.Equal(expectedJson, Statuses.ToJson(stored.Status));
        Assert.Equal(before.UpdatedAt, stored.UpdatedAt);
        Assert.Equal(before.Status, stored.Status);
    }

    private static Task<ApiResult> Patch(HttpClient client, string id, string status) =>
        HttpSupport.Send(client, HttpSupport.PatchStatus(id, status, Samples.RoleAgent, null));
}
