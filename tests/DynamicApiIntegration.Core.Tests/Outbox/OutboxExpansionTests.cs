using System.Text.Json;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Outbox;

namespace DynamicApiIntegration.Core.Tests.Outbox;

public sealed class OutboxExpansionTests
{
    [Fact]
    public async Task Message_with_no_matching_triggers_completes_with_zero_deliveries()
    {
        using var h = new OutboxHarness();
        h.AddRoute("a", eventName: "Order.Shipped");
        var id = await h.EnqueueAsync("Order.Created");

        Assert.True(await h.RunAsync());

        var message = Assert.Single(h.Outbox.Messages);
        Assert.Equal(id, message.Id);
        Assert.Equal(OutboxMessageStatus.Completed, message.Status);
        Assert.Empty(h.Outbox.Deliveries);
        Assert.Empty(h.H.Sent);
    }

    [Fact]
    public async Task One_delivery_per_firing_trigger_with_tokens_mapped_once()
    {
        using var h = new OutboxHarness();
        var (subscription, fires) = h.AddRoute("a");
        h.AddRoute("b", condition: """{"path":"order.total","op":"gt","value":1000}""");
        h.AddRoute("c", configure: s => s.IsActive = false);
        await h.EnqueueAsync();

        await h.RunAsync();

        var delivery = Assert.Single(h.Outbox.Deliveries);
        Assert.Equal(fires.Id, delivery.TriggerId);
        Assert.Equal(subscription.Id, delivery.SubscriptionId);
        Assert.Equal("""{"OrderId":42}""", delivery.MappedTokensJson);
        Assert.Equal(OutboxDeliveryStatus.Completed, delivery.Status);
        Assert.Equal(["/v1/a/42"], h.SentPaths);
    }

    [Fact]
    public async Task Trigger_changes_after_expansion_do_not_change_the_deliveries()
    {
        using var h = new OutboxHarness();
        var (_, trigger) = h.AddRoute("a");
        h.Respond(503);
        await h.EnqueueAsync();
        await h.RunAsync();

        trigger.IsActive = false;
        trigger.TokenMappingsJson = """{"OrderId":"order.total"}""";
        h.H.Store.Save(trigger);
        h.AddRoute("b");
        h.Respond(200);
        h.AdvanceToNextAttempt();
        await h.RunAsync();

        var delivery = Assert.Single(h.Outbox.Deliveries);
        Assert.Equal(OutboxDeliveryStatus.Completed, delivery.Status);
        Assert.Equal(["/v1/a/42", "/v1/a/42"], h.SentPaths);
    }

    [Fact]
    public async Task Concurrent_expansion_writes_the_deliveries_once()
    {
        using var h = new OutboxHarness();
        h.AddRoute("a");
        h.AddRoute("b");
        await h.EnqueueAsync();
        var message = Assert.Single(h.Outbox.Messages);

        var results = await Task.WhenAll(h.Processor("w1").ExpandAsync(message, default), h.Processor("w2").ExpandAsync(message, default));

        Assert.Single(results, r => r);
        Assert.Equal(2, h.Outbox.Deliveries.Count);
    }

    [Fact]
    public async Task Partial_failure_at_expansion_dead_letters_only_the_broken_trigger_and_requeue_reevaluates_it()
    {
        using var h = new OutboxHarness();
        h.AddRoute("a");
        var (_, broken) = h.AddRoute("b", mappings: """["not an object"]""");
        await h.EnqueueAsync();

        await h.RunAsync();

        var dead = h.Delivery(broken.Id);
        Assert.Equal(OutboxDeliveryStatus.DeadLettered, dead.Status);
        Assert.True(dead.RequiresEvaluation);
        Assert.StartsWith("TriggerEvaluation:", dead.LastError, StringComparison.Ordinal);
        Assert.Equal(0, dead.AttemptCount);
        Assert.Equal(["/v1/a/42"], h.SentPaths);
        Assert.Equal(OutboxMessageStatus.Expanded, h.Outbox.Messages[0].Status);

        broken.TokenMappingsJson = """{"OrderId":"order.id"}""";
        h.H.Store.Save(broken);
        await h.Outbox.RequeueAsync(OutboxRequeueFilter.ForIds(dead.Id));
        await h.RunAsync();

        Assert.Equal(OutboxDeliveryStatus.Completed, h.Delivery(broken.Id).Status);
        Assert.Equal(["/v1/a/42", "/v1/b/42"], h.SentPaths);
        Assert.Equal(OutboxMessageStatus.Completed, h.Outbox.Messages[0].Status);
    }

    [Fact]
    public async Task Requeued_unevaluated_delivery_whose_condition_no_longer_holds_is_skipped()
    {
        using var h = new OutboxHarness();
        var (_, broken) = h.AddRoute("b", condition: "{not json");
        await h.EnqueueAsync();
        await h.RunAsync();
        Assert.Equal(OutboxDeliveryStatus.DeadLettered, h.Delivery(broken.Id).Status);

        broken.ConditionExpressionJson = """{"path":"order.total","op":"gt","value":1000}""";
        h.H.Store.Save(broken);
        await h.Outbox.RequeueAsync(new OutboxRequeueFilter());
        await h.RunAsync();

        Assert.Equal(OutboxDeliveryStatus.Skipped, h.Delivery(broken.Id).Status);
        Assert.Empty(h.H.Sent);
    }

    [Fact]
    public async Task Caller_tokens_and_mode_override_reach_the_execution()
    {
        using var h = new OutboxHarness();
        h.AddRoute("a", mappings: null, configure: s => s.PayloadTemplate = """{"note":"{{Note}}","id":{{OrderId}}}""");
        await h.Enqueuer.EnqueueAsync(new OutboxEnqueueRequest
        {
            EventName = "Order.Created",
            Payload = OutboxHarness.Payload,
            Tokens = new Dictionary<string, object?> { ["OrderId"] = 7, ["Note"] = "rush" },
            SensitiveTokens = ["Note"],
            CorrelationId = "corr-7",
        });

        await h.RunAsync();

        var sent = Assert.Single(h.H.Sent).RequestMessage!;
        Assert.Equal("/v1/a/7", sent.Path);
        using var body = JsonDocument.Parse(sent.Body!);
        Assert.Equal("rush", body.RootElement.GetProperty("note").GetString());
        var log = Assert.Single(h.H.Store.Logs);
        Assert.Equal("corr-7", log.CorrelationId);
        Assert.Equal("Order.Created", log.TriggerEventName);
        Assert.DoesNotContain("rush", log.RequestBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sensitive_token_that_cannot_be_decrypted_dead_letters_without_sending()
    {
        using var h = new OutboxHarness();
        h.AddRoute("a", mappings: null, configure: s => s.PayloadTemplate = """{"note":"{{Note}}"}""");
        await h.Enqueuer.EnqueueAsync(new OutboxEnqueueRequest
        {
            EventName = "Order.Created",
            Payload = OutboxHarness.Payload,
            Tokens = new Dictionary<string, object?> { ["Note"] = "rush" },
            SensitiveTokens = ["Note"],
        });

        // A worker with a different key ring, as when the key ring is not shared between servers.
        h.Publisher = new EngineOutboxDeliveryPublisher(h.H.Engine, new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
        await h.RunAsync();

        var delivery = Assert.Single(h.Outbox.Deliveries);
        Assert.Equal(OutboxDeliveryStatus.DeadLettered, delivery.Status);
        Assert.StartsWith("TokenResolution", delivery.LastError, StringComparison.Ordinal);
        Assert.Contains("key ring", delivery.LastError, StringComparison.Ordinal);
        Assert.Empty(h.H.Sent);
    }

    [Fact]
    public async Task Shadow_override_completes_without_sending()
    {
        using var h = new OutboxHarness(e => e.Options.AllowRuntimeModeOverride = true);
        h.AddRoute("a");
        await h.Enqueuer.EnqueueAsync(new OutboxEnqueueRequest { EventName = "Order.Created", Payload = OutboxHarness.Payload, ModeOverride = ExecutionMode.Shadow });

        await h.RunAsync();

        Assert.Equal(OutboxDeliveryStatus.Completed, Assert.Single(h.Outbox.Deliveries).Status);
        Assert.Empty(h.H.Sent);
        Assert.Equal(ExecutionMode.Shadow, Assert.Single(h.H.Store.Logs).ExecutionMode);
    }
}
