using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Outbox;

namespace DynamicApiIntegration.Core.Tests.Outbox;

public sealed class OutboxDeliveryTests
{
    // ----- Outcomes, retry schedule and dead-letter (task 3.3) ----------------------------------------------

    [Fact]
    public async Task Partner_down_for_40_minutes_recovers_without_operator_action()
    {
        using var h = new OutboxHarness();
        var (_, trigger) = h.AddRoute("a");
        h.Respond(503);
        await h.EnqueueAsync();

        await h.RunAsync();
        while (h.Time.GetUtcNow() - OutboxHarness.T0 < TimeSpan.FromMinutes(40))
        {
            Assert.Equal(OutboxDeliveryStatus.Scheduled, h.Delivery(trigger.Id).Status);
            h.AdvanceToNextAttempt();
            await h.RunAsync();
        }

        h.Respond(200);
        h.AdvanceToNextAttempt();
        await h.RunAsync();

        var delivery = h.Delivery(trigger.Id);
        Assert.Equal(OutboxDeliveryStatus.Completed, delivery.Status);
        Assert.InRange(delivery.AttemptCount, 6, 10);
        Assert.Equal(delivery.AttemptCount, h.H.Sent.Count);
        Assert.Equal(OutboxMessageStatus.Completed, h.Outbox.Messages[0].Status);
    }

    [Fact]
    public async Task Bad_request_is_dead_lettered_after_one_attempt_with_the_error_recorded()
    {
        using var h = new OutboxHarness();
        var (_, trigger) = h.AddRoute("a");
        h.Respond(400);
        await h.EnqueueAsync();

        await h.RunAsync();

        var delivery = h.Delivery(trigger.Id);
        Assert.Equal(OutboxDeliveryStatus.DeadLettered, delivery.Status);
        Assert.Equal(1, delivery.AttemptCount);
        Assert.StartsWith("HttpError (HTTP 400)", delivery.LastError, StringComparison.Ordinal);
        Assert.Equal(Assert.Single(h.H.Store.Logs).Id, delivery.LastExecutionLogId);
        Assert.Equal(OutboxHarness.T0, delivery.LastAttemptAtUtc);
        h.Time.Advance(TimeSpan.FromDays(1));
        await h.RunAsync();
        Assert.Single(h.H.Sent);
    }

    [Fact]
    public async Task Retryable_failure_is_dead_lettered_once_attempts_run_out()
    {
        using var h = new OutboxHarness();
        h.Options.MaxAttempts = 3;
        var (_, trigger) = h.AddRoute("a");
        h.Respond(503);
        await h.EnqueueAsync();

        await h.RunAsync();
        for (var i = 0; i < 2; i++)
        {
            h.AdvanceToNextAttempt();
            await h.RunAsync();
        }

        var delivery = h.Delivery(trigger.Id);
        Assert.Equal(OutboxDeliveryStatus.DeadLettered, delivery.Status);
        Assert.Equal(3, delivery.AttemptCount);
        Assert.Equal(3, h.H.Sent.Count);
    }

    [Fact]
    public async Task Partial_failure_retries_only_the_failed_delivery()
    {
        using var h = new OutboxHarness();
        var (_, a) = h.AddRoute("a");
        var (_, b) = h.AddRoute("b");
        h.Respond(503, "b");
        await h.EnqueueAsync();

        await h.RunAsync();
        Assert.Equal(OutboxDeliveryStatus.Completed, h.Delivery(a.Id).Status);
        Assert.Equal(OutboxDeliveryStatus.Scheduled, h.Delivery(b.Id).Status);

        h.Respond(200);
        h.AdvanceToNextAttempt();
        await h.RunAsync();

        Assert.Equal(OutboxDeliveryStatus.Completed, h.Delivery(b.Id).Status);
        Assert.Equal(1, h.SentPaths.Count(p => p == "/v1/a/42"));
        Assert.Equal(2, h.SentPaths.Count(p => p == "/v1/b/42"));
    }

    [Fact]
    public async Task Throwing_publisher_is_a_retryable_failure()
    {
        using var h = new OutboxHarness();
        var (_, trigger) = h.AddRoute("a");
        h.Publisher = new DelegatePublisher((_, _) => throw new InvalidOperationException("broker down"));
        await h.EnqueueAsync();

        await h.RunAsync();

        var delivery = h.Delivery(trigger.Id);
        Assert.Equal(OutboxDeliveryStatus.Scheduled, delivery.Status);
        Assert.Equal("UnhandledException: InvalidOperationException: broker down", delivery.LastError);
        Assert.InRange(delivery.NextAttemptAtUtc!.Value, OutboxHarness.T0.AddSeconds(24), OutboxHarness.T0.AddSeconds(36));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(408, true)]
    [InlineData(429, true)]
    [InlineData(500, true)]
    [InlineData(503, true)]
    [InlineData(400, false)]
    [InlineData(404, false)]
    [InlineData(409, false)]
    public void Http_errors_are_retryable_only_for_408_429_5xx_or_no_response(int? status, bool retryable) =>
        Assert.Equal(retryable, OutboxRetryPolicy.IsRetryable(new ExecutionResult { ErrorCategory = ErrorCategory.HttpError, StatusCode = status }));

    [Theory]
    [InlineData(ErrorCategory.Timeout, true)]
    [InlineData(ErrorCategory.CircuitOpen, true)]
    [InlineData(ErrorCategory.Throttled, true)]
    [InlineData(ErrorCategory.UnhandledException, true)]
    [InlineData(ErrorCategory.Configuration, false)]
    [InlineData(ErrorCategory.TokenResolution, false)]
    [InlineData(ErrorCategory.Authentication, false)]
    [InlineData(ErrorCategory.TriggerEvaluation, false)]
    public void Error_categories_are_classified(ErrorCategory category, bool retryable) =>
        Assert.Equal(retryable, OutboxRetryPolicy.IsRetryable(new ExecutionResult { ErrorCategory = category }));

    [Fact]
    public void Success_completes_and_off_skips()
    {
        Assert.Equal(OutboxDecision.Complete, OutboxRetryPolicy.Decide(new ExecutionResult { IsSuccess = true, Mode = ExecutionMode.Live }, 1, 10));
        Assert.Equal(OutboxDecision.Complete, OutboxRetryPolicy.Decide(new ExecutionResult { IsSuccess = true, Mode = ExecutionMode.Shadow }, 1, 10));
        Assert.Equal(OutboxDecision.Skip, OutboxRetryPolicy.Decide(new ExecutionResult { IsSuccess = true, Mode = ExecutionMode.Off }, 1, 10));
    }

    [Theory]
    [InlineData(1, 0.5, 30)]
    [InlineData(2, 0.5, 60)]
    [InlineData(4, 0.5, 240)]
    [InlineData(8, 0.5, 3600)]
    [InlineData(1, 0.0, 24)]
    [InlineData(1, 1.0, 36)]
    [InlineData(9, 1.0, 3600)]
    [InlineData(100, 0.5, 3600)]
    public void Retry_delay_doubles_from_the_base_with_jitter_up_to_the_cap(int attempt, double sample, int expectedSeconds) =>
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), OutboxRetryPolicy.NextDelay(attempt, new OutboxOptions(), sample));

    [Fact]
    public void Long_errors_are_truncated() =>
        Assert.Equal(OutboxRetryPolicy.MaxErrorLength, OutboxRetryPolicy.DescribeFailure(new ExecutionResult { ErrorCategory = ErrorCategory.HttpError, ErrorMessage = new string('x', 5000) }).Length);

    // ----- Idempotency keys (task 3.3) --------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("order-42-created")]
    public async Task Same_idempotency_key_after_a_crash_mid_delivery(string? callerKey)
    {
        using var h = new OutboxHarness();
        var (_, trigger) = h.AddRoute("a", configure: s => s.EnableIdempotencyKey = true);
        var id = await h.EnqueueAsync(idempotencyKey: callerKey);
        using var crash = new CancellationTokenSource();
        var engine = h.Publisher;
        h.Publisher = new DelegatePublisher(async (delivery, ct) =>
        {
            await engine.DeliverAsync(delivery, ct);
            await crash.CancelAsync();
            crash.Token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("unreachable");
        });

        await h.RunAsync("w1", crash.Token);
        Assert.Equal(OutboxDeliveryStatus.InFlight, h.Delivery(trigger.Id).Status);

        h.Publisher = engine;
        h.Time.Advance(h.Options.LeaseDuration + TimeSpan.FromSeconds(1));
        await h.RunAsync("w2");

        Assert.Equal(OutboxDeliveryStatus.Completed, h.Delivery(trigger.Id).Status);
        var keys = h.H.Sent.Select(e => e.RequestMessage!.Headers!["Idempotency-Key"].Single()).ToList();
        Assert.Equal(2, keys.Count);
        Assert.Equal(keys[0], keys[1]);
        var expected = callerKey is null ? $"{id:N}:{trigger.Id:N}" : $"{callerKey}:{trigger.Id:N}";
        Assert.Equal(expected, keys[0]);
    }

    // ----- Partition ordering (task 3.4) ------------------------------------------------------------------

    [Fact]
    public async Task Update_waits_for_create()
    {
        using var h = new OutboxHarness();
        var (_, create) = h.AddRoute("create");
        var (_, update) = h.AddRoute("update", eventName: "Order.Updated");
        h.Respond(503, "create");
        await h.EnqueueAsync("Order.Created", "order-42");
        await h.EnqueueAsync("Order.Updated", "order-42");

        await h.RunAsync();
        Assert.Equal(OutboxDeliveryStatus.Scheduled, h.Delivery(create.Id).Status);
        Assert.Equal(OutboxDeliveryStatus.Pending, h.Delivery(update.Id).Status);
        Assert.Equal(["/v1/create/42"], h.SentPaths);

        h.Respond(200);
        h.AdvanceToNextAttempt();
        await h.RunAsync();

        Assert.Equal(["/v1/create/42", "/v1/create/42", "/v1/update/42"], h.SentPaths);
        Assert.Equal(OutboxDeliveryStatus.Completed, h.Delivery(update.Id).Status);
    }

    [Theory]
    [InlineData(OutboxDeadLetterPolicy.Block)]
    [InlineData(OutboxDeadLetterPolicy.Skip)]
    public async Task Dead_letter_blocks_or_releases_the_partition(OutboxDeadLetterPolicy policy)
    {
        using var h = new OutboxHarness();
        h.Options.DeadLetterPolicy = policy;
        var (_, create) = h.AddRoute("create");
        var (_, update) = h.AddRoute("update", eventName: "Order.Updated");
        h.Respond(400, "create");
        await h.EnqueueAsync("Order.Created", "order-42");
        await h.EnqueueAsync("Order.Updated", "order-42");

        await h.RunAsync();
        h.Time.Advance(TimeSpan.FromHours(1));
        await h.RunAsync();

        Assert.Equal(OutboxDeliveryStatus.DeadLettered, h.Delivery(create.Id).Status);
        if (policy == OutboxDeadLetterPolicy.Block)
        {
            Assert.Equal(OutboxDeliveryStatus.Pending, h.Delivery(update.Id).Status);
            Assert.Equal(["/v1/create/42"], h.SentPaths);
        }
        else
        {
            Assert.Equal(OutboxDeliveryStatus.Completed, h.Delivery(update.Id).Status);
            Assert.Equal(["/v1/create/42", "/v1/update/42"], h.SentPaths);
        }
    }

    [Fact]
    public async Task Requeued_and_completed_dead_letter_releases_a_blocked_partition()
    {
        using var h = new OutboxHarness();
        var (_, create) = h.AddRoute("create");
        var (_, update) = h.AddRoute("update", eventName: "Order.Updated");
        h.Respond(401, "create");
        await h.EnqueueAsync("Order.Created", "order-42");
        await h.EnqueueAsync("Order.Updated", "order-42");
        await h.RunAsync();

        h.Respond(200);
        await h.Outbox.RequeueAsync(OutboxRequeueFilter.ForIds(h.Delivery(create.Id).Id));
        await h.RunAsync();

        Assert.Equal(OutboxDeliveryStatus.Completed, h.Delivery(create.Id).Status);
        Assert.Equal(OutboxDeliveryStatus.Completed, h.Delivery(update.Id).Status);
        Assert.Equal(["/v1/create/42", "/v1/create/42", "/v1/update/42"], h.SentPaths);
    }

    // ----- Execution mode at delivery time (task 3.5) -----------------------------------------------------

    [Fact]
    public async Task Endpoint_switched_off_before_delivery_completes_as_skipped_with_no_call()
    {
        using var h = new OutboxHarness();
        var (_, trigger) = h.AddRoute("a");
        await h.EnqueueAsync();
        var endpoint = h.Endpoint();
        endpoint.ExecutionMode = ExecutionMode.Off;
        h.H.Store.Save(endpoint);

        await h.RunAsync();

        Assert.Equal(OutboxDeliveryStatus.Skipped, h.Delivery(trigger.Id).Status);
        Assert.Equal(OutboxMessageStatus.Completed, h.Outbox.Messages[0].Status);
        Assert.Empty(h.H.Sent);
        Assert.Empty(h.H.Store.Logs);
    }

    // ----- Tenant (task 3.6) ------------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("globex")]
    public async Task Worker_uses_the_enqueued_tenant_never_its_ambient_one(string? workerAmbient)
    {
        using var h = new OutboxHarness();
        var (_, acme) = h.AddRoute("acme", tenant: "acme");
        h.AddRoute("globex", tenant: "globex");
        h.AddRoute("shared");
        h.Ambient.TenantId = "acme";
        await h.EnqueueAsync();
        h.Ambient.TenantId = workerAmbient;

        await h.RunAsync();

        var delivery = Assert.Single(h.Outbox.Deliveries);
        Assert.Equal(acme.Id, delivery.TriggerId);
        Assert.Equal(OutboxDeliveryStatus.Completed, delivery.Status);
        Assert.Equal(["/v1/acme/42"], h.SentPaths);
        Assert.Equal("acme", Assert.Single(h.H.Store.Logs).TenantId);
    }

    [Fact]
    public async Task Untenanted_message_stays_untenanted_under_a_worker_with_an_ambient_tenant()
    {
        using var h = new OutboxHarness();
        h.AddRoute("globex", tenant: "globex");
        var (_, shared) = h.AddRoute("shared");
        await h.EnqueueAsync();
        h.Ambient.TenantId = "globex";

        await h.RunAsync();

        Assert.Equal(shared.Id, Assert.Single(h.Outbox.Deliveries).TriggerId);
        Assert.Equal(["/v1/shared/42"], h.SentPaths);
        Assert.Null(Assert.Single(h.H.Store.Logs).TenantId);
    }

    [Fact]
    public async Task Same_partition_key_in_two_tenants_is_ordered_separately()
    {
        using var h = new OutboxHarness();
        var (_, acme) = h.AddRoute("acme", tenant: "acme");
        var (_, acmeUpdate) = h.AddRoute("acme-update", eventName: "Order.Updated", tenant: "acme");
        var (_, globex) = h.AddRoute("globex", eventName: "Order.Updated", tenant: "globex");
        h.Respond(400, "acme");
        await h.EnqueueAsync("Order.Created", "order-1", tenant: "acme");
        await h.EnqueueAsync("Order.Updated", "order-1", tenant: "acme");
        await h.EnqueueAsync("Order.Updated", "order-1", tenant: "globex");

        await h.RunAsync();

        Assert.Equal(OutboxDeliveryStatus.DeadLettered, h.Delivery(acme.Id).Status);
        Assert.Equal(OutboxDeliveryStatus.Pending, h.Delivery(acmeUpdate.Id).Status);
        Assert.Equal(OutboxDeliveryStatus.Completed, h.Delivery(globex.Id).Status);
    }
}

internal sealed class DelegatePublisher(Func<OutboxDeliveryContext, CancellationToken, Task<ExecutionResult>> deliver) : IOutboxDeliveryPublisher
{
    public Task<ExecutionResult> DeliverAsync(OutboxDeliveryContext delivery, CancellationToken cancellationToken) => deliver(delivery, cancellationToken);
}
