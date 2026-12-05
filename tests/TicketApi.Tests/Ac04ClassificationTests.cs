using System.Reflection;

namespace TicketApi.Tests;

public sealed class Ac04ClassificationTests
{
    [Theory]
    [InlineData(TicketQueue.Payments, "PAYMENTS")]
    [InlineData(TicketQueue.Shipping, "SHIPPING")]
    [InlineData(TicketQueue.Account, "ACCOUNT")]
    [InlineData(TicketQueue.General, "GENERAL")]
    public async Task Stored_queue_matches_the_classifier_and_the_port_does_not_receive_customer_id(
        TicketQueue queue,
        string jsonQueue)
    {
        var subject = "subject-" + jsonQueue;
        var description = "description-" + jsonQueue;
        const string hint = "hint-value";
        using var factory = new ApiFactory();
        factory.Classifier.Return(queue);
        using var client = factory.CreateApiClient();

        var ticket = await HttpSupport.CreateTicket(
            client,
            Samples.CustomerA,
            "key-" + jsonQueue,
            subject,
            description,
            hint,
            includeHint: true);

        Assert.Equal(jsonQueue, ticket.Queue);
        Assert.Equal(Statuses.Open, ticket.Status);
        HttpSupport.AssertStored(factory, ticket);
        var call = Assert.Single(factory.Classifier.Calls);
        Assert.Equal(subject, call.Subject);
        Assert.Equal(description, call.Description);
        Assert.Equal(hint, call.CategoryHint);
        Assert.NotEqual(Samples.CustomerA, call.Subject);
        Assert.NotEqual(Samples.CustomerA, call.Description);
        Assert.NotEqual(Samples.CustomerA, call.CategoryHint);
        AssertPortHasNoCustomerId();
    }

    private static void AssertPortHasNoCustomerId()
    {
        var method = typeof(ITicketClassifier).GetMethod(nameof(ITicketClassifier.ClassifyAsync));
        Assert.NotNull(method);
        var names = method.GetParameters().Select(parameter => parameter.Name).ToArray();
        Assert.Equal(new string?[] { "subject", "description", "categoryHint", "cancellationToken" }, names);
        Assert.DoesNotContain("customerId", names);
        Assert.Equal(4, method.GetParameters().Length);
        Assert.Equal(typeof(CancellationToken), method.GetParameters()[3].ParameterType);
    }
}
