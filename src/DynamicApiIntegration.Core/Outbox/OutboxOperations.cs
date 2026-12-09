using System.Diagnostics;
using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.Telemetry;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DynamicApiIntegration.Core.Outbox;

/// <summary>Operator actions on the outbox: requeue dead letters, delete expired messages, read the backlog.</summary>
public interface IOutboxOperations
{
    /// <summary>
    /// Returns dead-lettered deliveries matching the filter to pending, with the attempt count reset. Each keeps its
    /// message, so it is delivered with the same tenant and the same idempotency key.
    /// </summary>
    /// <param name="filter">Which dead letters to requeue; ids, event name, subscription and last-attempt time range.</param>
    /// <param name="cancellationToken">Cancels the requeue.</param>
    /// <returns>The number of deliveries requeued.</returns>
    Task<int> RequeueAsync(OutboxRequeueFilter filter, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gives up on dead-lettered deliveries matching the filter: they are marked discarded and never sent. A discarded
    /// delivery no longer holds its partition, and its message completes (and is later deleted by cleanup) once every
    /// other delivery has finished.
    /// </summary>
    /// <param name="filter">Which dead letters to discard; ids, event name, subscription and last-attempt time range.</param>
    /// <param name="cancellationToken">Cancels the discard.</param>
    /// <returns>The number of deliveries discarded.</returns>
    Task<int> DiscardAsync(OutboxRequeueFilter filter, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes completed messages, with their deliveries, that completed more than <see cref="OutboxOptions.Retention"/>
    /// ago. Messages with a dead-lettered or unfinished delivery are kept.
    /// </summary>
    /// <param name="cancellationToken">Cancels the cleanup between batches.</param>
    /// <returns>The number of messages deleted.</returns>
    Task<int> PurgeExpiredAsync(CancellationToken cancellationToken = default);

    /// <summary>Counts pending messages, dead-lettered deliveries and blocked partitions.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<OutboxStatistics> GetStatisticsAsync(CancellationToken cancellationToken = default);
}

/// <summary>The default <see cref="IOutboxOperations"/>.</summary>
public sealed partial class OutboxOperations : IOutboxOperations
{
    private readonly IOutboxStore _store;
    private readonly OutboxOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    /// <summary>Creates the operations.</summary>
    /// <param name="store">The outbox store.</param>
    /// <param name="options">The outbox settings (retention, cleanup batch size, dead-letter policy).</param>
    /// <param name="timeProvider">The clock; defaults to the system clock.</param>
    /// <param name="logger">The logger.</param>
    public OutboxOperations(IOutboxStore store, OutboxOptions options, TimeProvider? timeProvider = null, ILogger<OutboxOperations>? logger = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _time = timeProvider ?? TimeProvider.System;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentException">The time range is reversed, or the id list is empty.</exception>
    public async Task<int> RequeueAsync(OutboxRequeueFilter filter, CancellationToken cancellationToken = default)
    {
        Validate(filter);
        var count = await _store.RequeueAsync(filter, cancellationToken).ConfigureAwait(false);
        if (count > 0)
        {
            DynamicApiTelemetry.OutboxRequeued.Add(count);
        }

        Log.Requeued(_logger, count, filter.EventName, filter.SubscriptionId);
        return count;
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentException">The time range is reversed, or the id list is empty.</exception>
    public async Task<int> DiscardAsync(OutboxRequeueFilter filter, CancellationToken cancellationToken = default)
    {
        Validate(filter);
        var count = await _store.DiscardAsync(filter, _time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        if (count > 0)
        {
            DynamicApiTelemetry.OutboxDiscarded.Add(count);
        }

        Log.Discarded(_logger, count, filter.EventName, filter.SubscriptionId);
        return count;
    }

    /// <summary>An empty id list or a reversed range is a mistake, never "everything".</summary>
    private static void Validate(OutboxRequeueFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.FromUtc > filter.ToUtc)
        {
            throw new ArgumentException("The time range starts after it ends.", nameof(filter));
        }

        if (filter.DeliveryIds is { Count: 0 })
        {
            throw new ArgumentException("The id list is empty; pass null to match any delivery.", nameof(filter));
        }
    }

    /// <inheritdoc />
    public async Task<int> PurgeExpiredAsync(CancellationToken cancellationToken = default)
    {
        var cutoff = _time.GetUtcNow() - _options.Retention;
        var batch = Math.Max(1, _options.CleanupBatchSize);
        var total = 0;
        int deleted;
        do
        {
            deleted = await _store.PurgeAsync(cutoff, batch, cancellationToken).ConfigureAwait(false);
            total += deleted;
        }
        while (deleted == batch);

        if (total > 0)
        {
            DynamicApiTelemetry.OutboxPurged.Add(total);
            Log.Purged(_logger, total, cutoff);
        }

        return total;
    }

    /// <inheritdoc />
    public Task<OutboxStatistics> GetStatisticsAsync(CancellationToken cancellationToken = default) =>
        _store.GetStatisticsAsync(_options.DeadLetterPolicy, cancellationToken);

    private static partial class Log
    {
        [LoggerMessage(EventId = 6020, Level = LogLevel.Information, Message = "Requeued {Count} dead-lettered outbox deliveries (event {EventName}, subscription {SubscriptionId}).")]
        public static partial void Requeued(ILogger logger, int count, string? eventName, Guid? subscriptionId);

        [LoggerMessage(EventId = 6021, Level = LogLevel.Information, Message = "Deleted {Count} outbox messages completed before {Cutoff}.")]
        public static partial void Purged(ILogger logger, int count, DateTimeOffset cutoff);

        [LoggerMessage(EventId = 6023, Level = LogLevel.Warning, Message = "Discarded {Count} dead-lettered outbox deliveries (event {EventName}, subscription {SubscriptionId}); they will not be sent.")]
        public static partial void Discarded(ILogger logger, int count, string? eventName, Guid? subscriptionId);
    }
}
