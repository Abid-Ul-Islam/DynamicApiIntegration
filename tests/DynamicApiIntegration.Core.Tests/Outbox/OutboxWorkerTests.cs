using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Outbox;
using Microsoft.Extensions.DependencyInjection;

namespace DynamicApiIntegration.Core.Tests.Outbox;

[Collection(OutboxBacklogCollection.Name)]
public sealed class OutboxWorkerTests
{
    private static (OutboxDeliveryWorker Worker, ServiceProvider Services) Worker(OutboxHarness h, IOutboxDeliveryPublisher publisher)
    {
        var services = new ServiceCollection()
            .AddSingleton<IOutboxStore>(h.Outbox)
            .AddSingleton(publisher)
            .AddSingleton<ITriggerStore>(h.H.Store)
            .AddSingleton<ISubscriptionStore>(h.H.Store)
            .BuildServiceProvider(validateScopes: true);
        return (new OutboxDeliveryWorker(services.GetRequiredService<IServiceScopeFactory>(), h.Options, h.Time), services);
    }

    /// <summary>Blocks every attempt until released (or cancelled), then delivers through the engine.</summary>
    private sealed class GatedPublisher(IOutboxDeliveryPublisher inner) : IOutboxDeliveryPublisher
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<ExecutionResult> DeliverAsync(OutboxDeliveryContext delivery, CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return await inner.DeliverAsync(delivery, cancellationToken);
        }
    }

    [Fact]
    public async Task Pending_message_is_delivered_by_a_worker_started_after_the_commit()
    {
        using var h = new OutboxHarness();
        var (_, trigger) = h.AddRoute("a");
        await h.EnqueueAsync();
        var (worker, services) = Worker(h, h.Publisher);
        await using var _ = services;

        await worker.StartAsync(CancellationToken.None);
        await Eventually.TrueAsync(() => h.Outbox.Messages[0].Status == OutboxMessageStatus.Completed);
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(OutboxDeliveryStatus.Completed, h.Delivery(trigger.Id).Status);
        Assert.Equal(["/v1/a/42"], h.SentPaths);
        worker.Dispose();
    }

    [Fact]
    public async Task Worker_stopped_mid_delivery_leaves_the_lease_to_expire_and_another_worker_reclaims_it()
    {
        using var h = new OutboxHarness();
        var (_, trigger) = h.AddRoute("a");
        await h.EnqueueAsync();
        var gate = new GatedPublisher(h.Publisher);
        var (worker, services) = Worker(h, gate);
        await using var _ = services;

        await worker.StartAsync(CancellationToken.None);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await worker.StopAsync(new CancellationToken(canceled: true));
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        worker.Dispose();

        var abandoned = h.Delivery(trigger.Id);
        Assert.Equal(OutboxDeliveryStatus.InFlight, abandoned.Status);
        Assert.Equal(worker.Owner, abandoned.LeaseOwner);
        Assert.Empty(h.H.Sent);

        Assert.False(await h.RunAsync("w2"));
        h.Time.Advance(h.Options.LeaseDuration + TimeSpan.FromSeconds(1));
        Assert.True(await h.RunAsync("w2"));

        var delivered = h.Delivery(trigger.Id);
        Assert.Equal(OutboxDeliveryStatus.Completed, delivered.Status);
        Assert.Equal(2, delivered.AttemptCount);
        Assert.Equal(["/v1/a/42"], h.SentPaths);
    }

    [Fact]
    public async Task Graceful_stop_finishes_the_attempt_in_progress()
    {
        using var h = new OutboxHarness();
        var (_, trigger) = h.AddRoute("a");
        await h.EnqueueAsync();
        var gate = new GatedPublisher(h.Publisher);
        var (worker, services) = Worker(h, gate);
        await using var _ = services;

        await worker.StartAsync(CancellationToken.None);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var stop = worker.StopAsync(CancellationToken.None);
        gate.Release.SetResult();
        await stop.WaitAsync(TimeSpan.FromSeconds(10));
        worker.Dispose();

        Assert.Equal(OutboxDeliveryStatus.Completed, h.Delivery(trigger.Id).Status);
        Assert.Equal(["/v1/a/42"], h.SentPaths);
    }

    [Fact]
    public async Task Attempts_run_in_parallel_up_to_the_limit()
    {
        using var h = new OutboxHarness();
        h.Options.MaxDegreeOfParallelism = 2;
        h.AddRoute("a");
        var running = 0;
        var peak = 0;
        h.Publisher = new DelegatePublisher(async (_, _) =>
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref peak, now);
            await Task.Delay(30);
            Interlocked.Decrement(ref running);
            return new ExecutionResult { IsSuccess = true, Mode = ExecutionMode.Live };
        });
        for (var i = 0; i < 5; i++)
        {
            await h.EnqueueAsync();
        }

        await h.RunAsync();

        Assert.All(h.Outbox.Deliveries, d => Assert.Equal(OutboxDeliveryStatus.Completed, d.Status));
        Assert.Equal(5, h.Outbox.Deliveries.Count);
        Assert.Equal(2, peak);
    }

    [Fact]
    public async Task One_cycle_attempts_at_most_a_batch()
    {
        using var h = new OutboxHarness();
        h.Options.BatchSize = 3;
        h.AddRoute("a");
        for (var i = 0; i < 5; i++)
        {
            await h.EnqueueAsync();
        }

        await h.RunAsync();
        Assert.Equal(3, h.H.Sent.Count);
        await h.RunAsync();
        Assert.Equal(5, h.H.Sent.Count);
    }

    [Fact]
    public void Idle_polling_backs_off_to_the_maximum_and_resets_after_work()
    {
        var options = new OutboxOptions();
        var delay = options.PollingInterval;
        var delays = new List<double>();
        for (var i = 0; i < 6; i++)
        {
            delay = OutboxDeliveryWorker.NextPollDelay(delay, worked: false, options);
            delays.Add(delay.TotalSeconds);
        }

        Assert.Equal([2, 4, 8, 10, 10, 10], delays);
        Assert.Equal(options.PollingInterval, OutboxDeliveryWorker.NextPollDelay(delay, worked: true, options));
    }

    [Fact]
    public async Task Failed_poll_does_not_stop_the_worker()
    {
        using var h = new OutboxHarness();
        var store = new FlakyStore(h.Outbox);
        h.AddRoute("a");
        await h.EnqueueAsync();
        var services = new ServiceCollection()
            .AddSingleton<IOutboxStore>(store)
            .AddSingleton(h.Publisher)
            .AddSingleton<ITriggerStore>(h.H.Store)
            .AddSingleton<ISubscriptionStore>(h.H.Store)
            .BuildServiceProvider();
        await using var _ = services;
        using var worker = new OutboxDeliveryWorker(services.GetRequiredService<IServiceScopeFactory>(), h.Options, h.Time);

        await worker.StartAsync(CancellationToken.None);
        await Eventually.TrueAsync(() => store.Failures == 1);
        for (var i = 0; i < 1000 && h.Outbox.Messages[0].Status != OutboxMessageStatus.Completed; i++)
        {
            h.Time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(10);
        }

        await worker.StopAsync(CancellationToken.None);
        Assert.Equal(OutboxMessageStatus.Completed, h.Outbox.Messages[0].Status);
        Assert.Equal(["/v1/a/42"], h.SentPaths);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while ((current = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }

    /// <summary>Fails the first read of pending messages, as a database outage would.</summary>
    private sealed class FlakyStore(IOutboxStore inner) : IOutboxStore
    {
        private int _failures;

        public int Failures => Volatile.Read(ref _failures);

        public Task<IReadOnlyList<OutboxMessage>> ClaimPendingMessagesAsync(int maxCount, DateTimeOffset nowUtc, TimeSpan leaseDuration, CancellationToken cancellationToken = default) =>
            Interlocked.Increment(ref _failures) == 1
                ? throw new InvalidOperationException("database unavailable")
                : inner.ClaimPendingMessagesAsync(maxCount, nowUtc, leaseDuration, cancellationToken);

        public Task EnqueueAsync(OutboxMessage message, CancellationToken cancellationToken = default) => inner.EnqueueAsync(message, cancellationToken);

        public Task<bool> ExpandAsync(Guid messageId, IReadOnlyList<OutboxDelivery> deliveries, DateTimeOffset nowUtc, CancellationToken cancellationToken = default) =>
            inner.ExpandAsync(messageId, deliveries, nowUtc, cancellationToken);

        public Task<IReadOnlyList<ClaimedOutboxDelivery>> ClaimAsync(OutboxClaimRequest request, CancellationToken cancellationToken = default) => inner.ClaimAsync(request, cancellationToken);

        public Task<bool> CompleteAsync(OutboxAttemptOutcome outcome, bool skipped = false, CancellationToken cancellationToken = default) => inner.CompleteAsync(outcome, skipped, cancellationToken);

        public Task<bool> ScheduleAsync(OutboxAttemptOutcome outcome, DateTimeOffset nextAttemptAtUtc, CancellationToken cancellationToken = default) =>
            inner.ScheduleAsync(outcome, nextAttemptAtUtc, cancellationToken);

        public Task<bool> DeadLetterAsync(OutboxAttemptOutcome outcome, CancellationToken cancellationToken = default) => inner.DeadLetterAsync(outcome, cancellationToken);

        public Task<int> RequeueAsync(OutboxRequeueFilter filter, CancellationToken cancellationToken = default) => inner.RequeueAsync(filter, cancellationToken);

        public Task<int> PurgeAsync(DateTimeOffset completedBeforeUtc, int maxCount, CancellationToken cancellationToken = default) =>
            inner.PurgeAsync(completedBeforeUtc, maxCount, cancellationToken);

        public Task<int> DiscardAsync(OutboxRequeueFilter filter, DateTimeOffset nowUtc, CancellationToken cancellationToken = default) =>
            inner.DiscardAsync(filter, nowUtc, cancellationToken);

        public Task<OutboxStatistics> GetStatisticsAsync(OutboxDeadLetterPolicy deadLetterPolicy, CancellationToken cancellationToken = default) =>
            inner.GetStatisticsAsync(deadLetterPolicy, cancellationToken);
    }
}
