using DynamicApiIntegration.Core.Outbox;

namespace DynamicApiIntegration.Core.Tests.Outbox;

public class OutboxDefaultsTests
{
    [Fact]
    public void Outbox_options_defaults()
    {
        var options = new OutboxOptions();

        Assert.Equal(TimeSpan.FromSeconds(1), options.PollingInterval);
        Assert.Equal(TimeSpan.FromSeconds(10), options.MaxIdlePollingInterval);
        Assert.Equal(50, options.BatchSize);
        Assert.Equal(4, options.MaxDegreeOfParallelism);
        Assert.Equal(TimeSpan.FromMinutes(10), options.LeaseDuration);
        Assert.Empty(options.Validate(new(), new()));
        Assert.Equal(TimeSpan.FromSeconds(30), options.RetryBaseDelay);
        Assert.Equal(TimeSpan.FromHours(1), options.RetryMaxDelay);
        Assert.Equal(10, options.MaxAttempts);
        Assert.Equal(OutboxDeadLetterPolicy.Block, options.DeadLetterPolicy);
        Assert.Equal(TimeSpan.FromDays(7), options.Retention);
        Assert.Equal(TimeSpan.FromHours(1), options.CleanupInterval);
        Assert.Equal(500, options.CleanupBatchSize);
        Assert.Equal(TimeSpan.FromSeconds(30), options.StatisticsInterval);
    }

    [Fact]
    public void Outbox_models_start_pending()
    {
        var message = new OutboxMessage();
        Assert.Equal(OutboxMessageStatus.Pending, message.Status);
        Assert.Equal(string.Empty, message.EventName);
        Assert.Null(message.PartitionKey);
        Assert.Null(message.TenantId);
        Assert.Null(message.ModeOverride);

        var delivery = new OutboxDelivery();
        Assert.Equal(OutboxDeliveryStatus.Pending, delivery.Status);
        Assert.Equal(0, delivery.AttemptCount);
        Assert.Null(delivery.LeaseOwner);
        Assert.Null(delivery.NextAttemptAtUtc);
    }

    [Fact]
    public void Enqueue_request_and_claim_defaults()
    {
        var request = new OutboxEnqueueRequest { EventName = "Order.Created" };
        Assert.Empty(request.Tokens);
        Assert.Empty(request.SensitiveTokens);
        Assert.Null(request.IdempotencyKey);

        var claim = new OutboxClaimRequest { Owner = "w1", NowUtc = DateTimeOffset.UnixEpoch, LeaseDuration = TimeSpan.FromMinutes(2), MaxCount = 1 };
        Assert.Equal(OutboxDeadLetterPolicy.Block, claim.DeadLetterPolicy);

        var ids = new[] { Guid.NewGuid() };
        Assert.Equal(ids, OutboxRequeueFilter.ForIds(ids).DeliveryIds);
    }
}
