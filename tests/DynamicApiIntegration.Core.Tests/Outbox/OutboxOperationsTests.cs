using System.Diagnostics;
using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Outbox;
using DynamicApiIntegration.Core.Telemetry;
using DynamicApiIntegration.Core.Tests.Telemetry;
using Microsoft.Extensions.DependencyInjection;

namespace DynamicApiIntegration.Core.Tests.Outbox;

/// <summary>Tests that read or set the process-wide outbox gauges run one at a time.</summary>
[CollectionDefinition(Name)]
public sealed class OutboxBacklogCollection
{
    public const string Name = "Outbox backlog gauges";
}

public sealed class OutboxRequeueAndCleanupTests
{
    private static OutboxOperations Operations(OutboxHarness h) => new(h.Outbox, h.Options, h.Time);

    // ----- Requeue (task 4.1) ----------------------------------------------------------------------------

    [Fact]
    public async Task Operator_fixes_credentials_and_requeues()
    {
        using var h = new OutboxHarness();
        var (subscription, trigger) = h.AddRoute("a");
        var auth = (await ((IEndpointAuthStore)h.H.Store).GetByEndpointIdAsync(Core.Tenancy.TenantScope.Shared, h.Endpoint().Id))!;
        auth.BearerToken = "kv://missing";
        h.H.Store.Save(auth);
        await h.EnqueueAsync();

        await h.RunAsync();
        var dead = h.Delivery(trigger.Id);
        Assert.Equal(OutboxDeliveryStatus.DeadLettered, dead.Status);
        Assert.StartsWith("Authentication", dead.LastError, StringComparison.Ordinal);
        Assert.Empty(h.H.Sent);

        auth.BearerToken = "kv://token";
        h.H.Store.Save(auth);
        Assert.Equal(1, await Operations(h).RequeueAsync(new OutboxRequeueFilter { SubscriptionId = subscription.Id }));
        await h.RunAsync();

        var delivered = h.Delivery(trigger.Id);
        Assert.Equal(OutboxDeliveryStatus.Completed, delivered.Status);
        Assert.Equal(1, delivered.AttemptCount);
        Assert.Equal("Bearer tok-123", Assert.Single(h.H.Sent).RequestMessage!.Headers!["Authorization"].Single());
    }

    [Fact]
    public async Task Requeue_resets_the_attempt_count_and_keeps_the_idempotency_key()
    {
        using var h = new OutboxHarness();
        h.Options.MaxAttempts = 2;
        var (_, trigger) = h.AddRoute("a", configure: s => s.EnableIdempotencyKey = true);
        h.Respond(503);
        await h.EnqueueAsync(idempotencyKey: "order-42-created");
        await h.RunAsync();
        h.AdvanceToNextAttempt();
        await h.RunAsync();
        Assert.Equal(OutboxDeliveryStatus.DeadLettered, h.Delivery(trigger.Id).Status);
        Assert.Equal(2, h.Delivery(trigger.Id).AttemptCount);

        h.Respond(200);
        Assert.Equal(1, await Operations(h).RequeueAsync(new OutboxRequeueFilter { EventName = "order.created" }));
        Assert.Equal(0, h.Delivery(trigger.Id).AttemptCount);
        await h.RunAsync();

        Assert.Equal(OutboxDeliveryStatus.Completed, h.Delivery(trigger.Id).Status);
        var keys = h.H.Sent.Select(e => e.RequestMessage!.Headers!["Idempotency-Key"].Single()).Distinct();
        Assert.Equal([$"order-42-created:{trigger.Id:N}"], keys);
        Assert.Equal(3, h.H.Sent.Count);
    }

    [Fact]
    public async Task Requeue_by_id_touches_only_the_named_dead_letter()
    {
        using var h = new OutboxHarness();
        var (_, a) = h.AddRoute("a");
        var (_, b) = h.AddRoute("b");
        h.Respond(400);
        await h.EnqueueAsync();
        await h.RunAsync();

        Assert.Equal(1, await Operations(h).RequeueAsync(OutboxRequeueFilter.ForIds(h.Delivery(a.Id).Id)));

        Assert.Equal(OutboxDeliveryStatus.Pending, h.Delivery(a.Id).Status);
        Assert.Equal(OutboxDeliveryStatus.DeadLettered, h.Delivery(b.Id).Status);
    }

    [Fact]
    public async Task Requeue_rejects_a_reversed_range_or_an_empty_id_list()
    {
        using var h = new OutboxHarness();
        var operations = Operations(h);

        await Assert.ThrowsAsync<ArgumentException>(() => operations.RequeueAsync(new OutboxRequeueFilter { FromUtc = OutboxHarness.T0.AddHours(1), ToUtc = OutboxHarness.T0 }));
        await Assert.ThrowsAsync<ArgumentException>(() => operations.RequeueAsync(OutboxRequeueFilter.ForIds()));
    }

    [Fact]
    public async Task Operator_discards_a_dead_letter_and_the_blocked_partition_moves_on()
    {
        using var telemetry = new TelemetryCollector();
        using var h = new OutboxHarness();
        var (_, create) = h.AddRoute("create");
        var (_, update) = h.AddRoute("update", eventName: "Order.Updated");
        h.Respond(400, "create");
        await h.EnqueueAsync("Order.Created", "order-42");
        await h.EnqueueAsync("Order.Updated", "order-42");
        await h.RunAsync();
        Assert.Equal(OutboxDeliveryStatus.DeadLettered, h.Delivery(create.Id).Status);
        Assert.Equal(OutboxDeliveryStatus.Pending, h.Delivery(update.Id).Status);

        Assert.Equal(1, await Operations(h).DiscardAsync(OutboxRequeueFilter.ForIds(h.Delivery(create.Id).Id)));
        await h.RunAsync();

        Assert.Equal(OutboxDeliveryStatus.Discarded, h.Delivery(create.Id).Status);
        Assert.Equal(OutboxDeliveryStatus.Completed, h.Delivery(update.Id).Status);
        Assert.Equal(["/v1/create/42", "/v1/update/42"], h.SentPaths);
        Assert.Contains(telemetry.Measurements, m => m.Instrument == "dynamic_api.outbox.discarded" && m.Value == 1);
    }

    [Fact]
    public async Task Discard_rejects_a_reversed_range_or_an_empty_id_list()
    {
        using var h = new OutboxHarness();
        var operations = Operations(h);

        await Assert.ThrowsAsync<ArgumentException>(() => operations.DiscardAsync(new OutboxRequeueFilter { FromUtc = OutboxHarness.T0.AddHours(1), ToUtc = OutboxHarness.T0 }));
        await Assert.ThrowsAsync<ArgumentException>(() => operations.DiscardAsync(OutboxRequeueFilter.ForIds()));
    }

    // ----- Cleanup (task 4.1) ----------------------------------------------------------------------------

    [Fact]
    public async Task Cleanup_deletes_only_completed_messages_past_retention()
    {
        using var h = new OutboxHarness();
        h.AddRoute("a", eventName: "A.Done");
        h.AddRoute("b", eventName: "B.Dead");
        h.Respond(400, "b");
        var expired = await h.EnqueueAsync("A.Done");
        var deadLettered = await h.EnqueueAsync("B.Dead");
        await h.RunAsync();
        h.Time.Advance(TimeSpan.FromDays(7));
        var recent = await h.EnqueueAsync("A.Done");
        await h.RunAsync();
        var pending = await h.EnqueueAsync("A.Done");
        h.Time.Advance(TimeSpan.FromDays(1));

        Assert.Equal(1, await Operations(h).PurgeExpiredAsync());

        Assert.Equal([deadLettered, recent, pending], h.Outbox.Messages.Select(m => m.Id));
        Assert.DoesNotContain(h.Outbox.Deliveries, d => d.MessageId == expired);
        Assert.Contains(h.Outbox.Deliveries, d => d.MessageId == deadLettered);
    }

    [Fact]
    public async Task Cleanup_repeats_until_every_expired_message_is_gone()
    {
        using var h = new OutboxHarness();
        h.Options.CleanupBatchSize = 2;
        for (var i = 0; i < 5; i++)
        {
            await h.EnqueueAsync("Nothing.Subscribed");
        }

        await h.RunAsync();
        h.Time.Advance(TimeSpan.FromDays(8));

        Assert.Equal(5, await Operations(h).PurgeExpiredAsync());
        Assert.Empty(h.Outbox.Messages);
    }

    [Fact]
    public async Task Cleanup_worker_runs_at_start_and_then_every_interval()
    {
        using var h = new OutboxHarness();
        await h.EnqueueAsync("Nothing.Subscribed");
        await h.RunAsync();
        h.Time.Advance(TimeSpan.FromDays(8));
        await using var services = new ServiceCollection().AddSingleton<IOutboxStore>(h.Outbox).BuildServiceProvider();
        using var worker = new OutboxCleanupWorker(services.GetRequiredService<IServiceScopeFactory>(), h.Options, h.Time);

        await worker.StartAsync(CancellationToken.None);
        await Eventually.TrueAsync(() => h.Outbox.Messages.Count == 0);

        await h.EnqueueAsync("Nothing.Subscribed");
        await h.RunAsync();
        h.Time.Advance(TimeSpan.FromDays(8));
        await Eventually.TrueAsync(() => h.Outbox.Messages.Count == 0);
        await worker.StopAsync(CancellationToken.None);
    }
}

[Collection(OutboxBacklogCollection.Name)]
public sealed class OutboxTelemetryTests
{
    private static string UniqueEvent() => "Telemetry." + Guid.NewGuid().ToString("N");

    [Fact]
    public async Task Attempts_dead_letters_and_lag_are_measured_by_event_and_outcome()
    {
        using var telemetry = new TelemetryCollector();
        using var h = new OutboxHarness();
        var ok = UniqueEvent();
        var bad = UniqueEvent();
        h.AddRoute("ok", eventName: ok);
        h.AddRoute("bad", eventName: bad);
        h.Respond(503, "ok");
        await h.EnqueueAsync(ok);
        await h.RunAsync();
        h.Respond(400, "bad");
        h.Time.Advance(TimeSpan.FromMinutes(5));
        await h.EnqueueAsync(bad);
        await h.RunAsync();

        var okAttempts = telemetry.Tagged(DynamicApiTelemetry.Tags.Event, ok).Where(m => m.Instrument == "dynamic_api.outbox.attempts").ToList();
        Assert.Equal(["scheduled", "completed"], okAttempts.Select(m => m.Tags[DynamicApiTelemetry.Tags.OutboxOutcome]));
        var lag = Assert.Single(telemetry.Tagged(DynamicApiTelemetry.Tags.Event, ok), m => m.Instrument == "dynamic_api.outbox.delivery.lag");
        Assert.Equal(300, lag.Value);

        var badMeasurements = telemetry.Tagged(DynamicApiTelemetry.Tags.Event, bad);
        Assert.Equal("dead_lettered", Assert.Single(badMeasurements, m => m.Instrument == "dynamic_api.outbox.attempts").Tags[DynamicApiTelemetry.Tags.OutboxOutcome]);
        Assert.Equal(1, Assert.Single(badMeasurements, m => m.Instrument == "dynamic_api.outbox.dead_letters").Value);
        Assert.DoesNotContain(badMeasurements, m => m.Instrument == "dynamic_api.outbox.delivery.lag");
        Assert.All(okAttempts, m => Assert.False(m.Tags.ContainsKey(DynamicApiTelemetry.Tags.Tenant)));
    }

    [Fact]
    public async Task Blocked_partition_shows_in_the_gauges()
    {
        using var telemetry = new TelemetryCollector();
        using var h = new OutboxHarness();
        h.AddRoute("create");
        h.AddRoute("update", eventName: "Order.Updated");
        h.Respond(400, "create");
        await h.EnqueueAsync("Order.Created", "order-42");
        await h.EnqueueAsync("Order.Updated", "order-42");
        await h.RunAsync();

        var statistics = await h.Processor().RefreshStatisticsAsync(CancellationToken.None);
        telemetry.RecordObservables();

        Assert.Equal(new OutboxStatistics(PendingMessages: 1, DeadLetteredDeliveries: 1, BlockedPartitions: 1), statistics);
        Assert.Equal(statistics, await new OutboxOperations(h.Outbox, h.Options, h.Time).GetStatisticsAsync());
        Assert.Equal(1, telemetry.Measurements.Last(m => m.Instrument == "dynamic_api.outbox.blocked_partitions").Value);
        Assert.Equal(1, telemetry.Measurements.Last(m => m.Instrument == "dynamic_api.outbox.pending").Value);
        Assert.Equal(1, telemetry.Measurements.Last(m => m.Instrument == "dynamic_api.outbox.dead_lettered").Value);
    }

    [Fact]
    public async Task Delivery_span_is_linked_to_the_trace_that_enqueued_the_message()
    {
        using var telemetry = new TelemetryCollector();
        using var h = new OutboxHarness();
        var eventName = UniqueEvent();
        h.AddRoute("a", eventName: eventName);
        ActivityContext request;
        using (var activity = TelemetryCollector.TestSource.StartActivity("POST /orders"))
        {
            request = activity!.Context;
            await h.EnqueueAsync(eventName);
        }

        await h.RunAsync();

        var deliver = Assert.Single(telemetry.Activities, a => a.OperationName == "dynamic_api.outbox.deliver" && Equals(a.GetTagItem(DynamicApiTelemetry.Tags.Event), eventName));
        var link = Assert.Single(deliver.Links);
        Assert.Equal(request.TraceId, link.Context.TraceId);
        Assert.Equal(request.SpanId, link.Context.SpanId);
        Assert.NotEqual(request.TraceId, deliver.TraceId);
        Assert.Equal(ActivityKind.Consumer, deliver.Kind);
        Assert.Equal("completed", deliver.GetTagItem(DynamicApiTelemetry.Tags.OutboxOutcome));
        Assert.Equal(1, deliver.GetTagItem(DynamicApiTelemetry.Tags.Attempt));
        var execute = Assert.Single(telemetry.InTrace(deliver.TraceId), a => a.OperationName == "dynamic_api.execute");
        Assert.Equal(deliver.SpanId, execute.ParentSpanId);
    }

    [Fact]
    public async Task Failed_attempt_marks_the_span_as_an_error()
    {
        using var telemetry = new TelemetryCollector();
        using var h = new OutboxHarness();
        var eventName = UniqueEvent();
        h.AddRoute("a", eventName: eventName);
        h.Respond(503);
        await h.EnqueueAsync(eventName);

        await h.RunAsync();

        var deliver = Assert.Single(telemetry.Activities, a => a.OperationName == "dynamic_api.outbox.deliver" && Equals(a.GetTagItem(DynamicApiTelemetry.Tags.Event), eventName));
        Assert.Empty(deliver.Links);
        Assert.Equal(ActivityStatusCode.Error, deliver.Status);
        Assert.Equal("scheduled", deliver.GetTagItem(DynamicApiTelemetry.Tags.OutboxOutcome));
        Assert.Equal(nameof(ErrorCategory.HttpError), deliver.GetTagItem(DynamicApiTelemetry.Tags.ErrorType));
    }
}
