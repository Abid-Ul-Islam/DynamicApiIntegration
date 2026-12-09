using System.Diagnostics;
using System.Text.Json;
using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Telemetry;
using DynamicApiIntegration.Core.Tenancy;
using DynamicApiIntegration.Core.Triggers;
using DynamicApiIntegration.Core.Validation;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DynamicApiIntegration.Core.Outbox;

/// <summary>The services one outbox processing cycle uses.</summary>
internal sealed class OutboxProcessorServices
{
    public required IOutboxStore Store { get; init; }

    public required IOutboxDeliveryPublisher Publisher { get; init; }

    public required ITriggerStore Triggers { get; init; }

    public required ISubscriptionStore Subscriptions { get; init; }

    public ITriggerConditionEvaluator? Conditions { get; init; }

    public EventDispatchOptions? Events { get; init; }

    public ConfigurationValidationOptions? Validation { get; init; }
}

/// <summary>
/// Runs outbox work: expands pending messages into deliveries (evaluating triggers once), claims due deliveries,
/// attempts them, and records each outcome. One instance per cycle; the lease owner identifies the worker.
/// </summary>
internal sealed partial class OutboxDeliveryProcessor
{
    private readonly OutboxProcessorServices _services;
    private readonly OutboxOptions _options;
    private readonly EventDispatchOptions _events;
    private readonly ConfigurationValidationOptions _validation;
    private readonly TriggerMatcher _matcher;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    public OutboxDeliveryProcessor(OutboxProcessorServices services, OutboxOptions options, string owner, TimeProvider? time = null, ILogger? logger = null)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        ArgumentException.ThrowIfNullOrEmpty(owner);
        Owner = owner;
        _events = services.Events ?? new EventDispatchOptions();
        _validation = services.Validation ?? new ConfigurationValidationOptions();
        _matcher = new TriggerMatcher(services.Subscriptions, services.Conditions ?? new JsonPathTriggerConditionEvaluator(), new IntegrationConfigurationValidator(_validation));
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger.Instance;
    }

    /// <summary>The lease owner id.</summary>
    public string Owner { get; }

    /// <summary>
    /// Expands up to a batch of pending messages, then claims and attempts due deliveries, at most
    /// <see cref="OutboxOptions.MaxDegreeOfParallelism"/> at a time, until none are due or a batch has been attempted.
    /// </summary>
    /// <param name="stopping">Stops claiming new work.</param>
    /// <param name="abort">Abandons attempts in progress; their leases expire and they are retried.</param>
    /// <returns>Whether there was any work.</returns>
    public async Task<bool> RunOnceAsync(CancellationToken stopping, CancellationToken abort)
    {
        var worked = await ExpandPendingAsync(stopping).ConfigureAwait(false);
        var attempted = 0;
        var slots = Math.Max(1, _options.MaxDegreeOfParallelism);
        while (!stopping.IsCancellationRequested && attempted < Math.Max(1, _options.BatchSize))
        {
            var claimed = await _services.Store.ClaimAsync(
                new OutboxClaimRequest
                {
                    Owner = Owner,
                    NowUtc = _time.GetUtcNow(),
                    LeaseDuration = _options.LeaseDuration,
                    MaxCount = Math.Min(slots, Math.Max(1, _options.BatchSize) - attempted),
                    DeadLetterPolicy = _options.DeadLetterPolicy,
                },
                stopping).ConfigureAwait(false);
            if (claimed.Count == 0)
            {
                break;
            }

            worked = true;
            attempted += claimed.Count;
            await Task.WhenAll(claimed.Select(c => AttemptAsync(c, abort))).ConfigureAwait(false);
        }

        return worked;
    }

    // ----- Expansion --------------------------------------------------------------------------------------------

    private async Task<bool> ExpandPendingAsync(CancellationToken cancellationToken)
    {
        var pending = await _services.Store.ClaimPendingMessagesAsync(Math.Max(1, _options.BatchSize), _time.GetUtcNow(), _options.LeaseDuration, cancellationToken).ConfigureAwait(false);
        foreach (var message in pending)
        {
            try
            {
                await ExpandAsync(message, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // One message's failure must not stop the others; it stays pending and is retried.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                Log.ExpansionFailed(_logger, ex, message.Id, message.EventName);
            }
        }

        return pending.Count > 0;
    }

    /// <summary>
    /// Writes one delivery per matching trigger. A trigger whose condition is not met, or whose subscription is missing or
    /// inactive, gets none. A trigger that cannot be evaluated gets a delivery that is dead-lettered at once.
    /// </summary>
    internal async Task<bool> ExpandAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        var scope = TenantScope.For(message.TenantId, _validation.EnableSharedConfiguration);
        var triggers = (await _services.Triggers.GetActiveByEventNameAsync(scope, _events.NormalizeEventName(message.EventName), cancellationToken).ConfigureAwait(false))
            .Where(t => t.IsActive)
            .OrderBy(t => t.ExecutionOrder)
            .ToList();
        var now = _time.GetUtcNow();
        var deliveries = new List<OutboxDelivery>(triggers.Count);

        JsonDocument? payload = null;
        string? payloadError = null;
        try
        {
            payload = JsonDocument.Parse(string.IsNullOrWhiteSpace(message.Payload) ? "{}" : message.Payload);
        }
        catch (JsonException ex)
        {
            payloadError = "TriggerEvaluation: The payload is not valid JSON: " + ex.Message;
        }

        using (payload)
        {
            foreach (var trigger in triggers)
            {
                var delivery = new OutboxDelivery
                {
                    Id = Uuid7.Create(now),
                    MessageId = message.Id,
                    TriggerId = trigger.Id,
                    SubscriptionId = trigger.SubscriptionId,
                    CreatedAtUtc = now,
                };

                var match = payload is null ? null : await _matcher.MatchAsync(scope, trigger, payload.RootElement, cancellationToken).ConfigureAwait(false);
                if (match?.SkipReason is not null)
                {
                    continue;
                }

                if (match?.Subscription is { } subscription)
                {
                    delivery.SubscriptionId = subscription.Id;
                    delivery.MappedTokensJson = SerializeTokens(match.MappedTokens);
                }
                else
                {
                    delivery.Status = OutboxDeliveryStatus.DeadLettered;
                    delivery.RequiresEvaluation = true;
                    delivery.LastError = OutboxRetryPolicy.Truncate(payloadError ?? $"{match!.ErrorCategory}: {match.ErrorMessage}");
                    delivery.LastAttemptAtUtc = now;
                    Log.DeadLetteredAtExpansion(_logger, trigger.Name, message.Id, delivery.LastError);
                }

                deliveries.Add(delivery);
            }
        }

        var expanded = await _services.Store.ExpandAsync(message.Id, deliveries, now, cancellationToken).ConfigureAwait(false);
        var deadLettered = deliveries.Count(d => d.Status == OutboxDeliveryStatus.DeadLettered);
        if (expanded && deadLettered > 0)
        {
            DynamicApiTelemetry.OutboxDeadLetters.Add(deadLettered, MetricTags(message));
        }

        return expanded;
    }

    /// <summary>Reads the backlog statistics and publishes them to the outbox gauges.</summary>
    public async Task<OutboxStatistics> RefreshStatisticsAsync(CancellationToken cancellationToken)
    {
        var statistics = await _services.Store.GetStatisticsAsync(_options.DeadLetterPolicy, cancellationToken).ConfigureAwait(false);
        DynamicApiTelemetry.OutboxBacklog.Latest = statistics;
        return statistics;
    }

    private static string? SerializeTokens(Dictionary<string, object?>? tokens) =>
        tokens is { Count: > 0 } ? JsonSerializer.Serialize(tokens) : null;

    // ----- Delivery ---------------------------------------------------------------------------------------------

    private async Task AttemptAsync(ClaimedOutboxDelivery claimed, CancellationToken abort)
    {
        var (delivery, message) = claimed;
        using var activity = StartActivity(delivery, message);
        ExecutionResult result;
        try
        {
            if (delivery.RequiresEvaluation)
            {
                var evaluated = await ReevaluateAsync(delivery, message, abort).ConfigureAwait(false);
                if (evaluated is not null)
                {
                    await RecordAsync(delivery, message, evaluated, activity).ConfigureAwait(false);
                    return;
                }
            }

            var key = OutboxIdempotencyKey.For(message, delivery.TriggerId);
            result = await _services.Publisher.DeliverAsync(new OutboxDeliveryContext(delivery, message, key), abort).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (abort.IsCancellationRequested)
        {
            // Abandoned: no outcome is recorded, so the lease expires and another attempt follows.
            Log.Abandoned(_logger, delivery.Id);
            activity?.SetStatus(ActivityStatusCode.Error, "abandoned");
            return;
        }
#pragma warning disable CA1031 // A failing publisher is a retryable outcome, not a worker crash.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            result = new ExecutionResult
            {
                IsSuccess = false,
                ErrorCategory = ErrorCategory.UnhandledException,
                ErrorMessage = ex.GetType().Name + ": " + ex.Message,
            };
        }

        await RecordAsync(delivery, message, result, activity).ConfigureAwait(false);
    }

    /// <summary>
    /// Starts the delivery span. It is linked to (not parented by) the span that enqueued the message, because the
    /// delivery happens later, possibly in another process, and may be retried many times.
    /// </summary>
    private static Activity? StartActivity(OutboxDelivery delivery, OutboxMessage message)
    {
        ActivityLink[]? links = null;
        if (message.TraceParent is not null && ActivityContext.TryParse(message.TraceParent, message.TraceState, out var enqueued))
        {
            links = [new ActivityLink(enqueued)];
        }

        var activity = DynamicApiTelemetry.Source.StartActivity("dynamic_api.outbox.deliver", ActivityKind.Consumer, parentContext: default, links: links);
        activity?.SetTag(DynamicApiTelemetry.Tags.Event, message.EventName);
        activity?.SetTag(DynamicApiTelemetry.Tags.Tenant, message.TenantId);
        activity?.SetTag(DynamicApiTelemetry.Tags.Attempt, delivery.AttemptCount);
        return activity;
    }

    private TagList MetricTags(OutboxMessage message)
    {
        var tags = default(TagList);
        tags.Add(DynamicApiTelemetry.Tags.Event, message.EventName);
        if (_events.IncludeTenantInMetrics)
        {
            DynamicApiTelemetry.AddIfSet(ref tags, DynamicApiTelemetry.Tags.Tenant, message.TenantId);
        }

        return tags;
    }

    /// <summary>
    /// For a delivery whose trigger could not be evaluated at expansion: evaluates the trigger as it is now. Returns null
    /// and fills in the subscription and mapped tokens when the trigger fires; otherwise returns the result to record.
    /// </summary>
    private async Task<ExecutionResult?> ReevaluateAsync(OutboxDelivery delivery, OutboxMessage message, CancellationToken cancellationToken)
    {
        var scope = TenantScope.For(message.TenantId, _validation.EnableSharedConfiguration);
        var trigger = await _services.Triggers.GetByIdAsync(scope, delivery.TriggerId, cancellationToken).ConfigureAwait(false);
        if (trigger is null || !trigger.IsActive)
        {
            return new ExecutionResult { IsSuccess = true, Mode = ExecutionMode.Off };
        }

        TriggerMatch match;
        try
        {
            using var payload = JsonDocument.Parse(string.IsNullOrWhiteSpace(message.Payload) ? "{}" : message.Payload);
            match = await _matcher.MatchAsync(scope, trigger, payload.RootElement, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            match = TriggerMatch.Fail(ErrorCategory.TriggerEvaluation, "The payload is not valid JSON: " + ex.Message);
        }

        if (match.ErrorCategory is { } category)
        {
            return new ExecutionResult { IsSuccess = false, ErrorCategory = category, ErrorMessage = match.ErrorMessage };
        }

        if (match.Subscription is null)
        {
            return new ExecutionResult { IsSuccess = true, Mode = ExecutionMode.Off };
        }

        delivery.SubscriptionId = match.Subscription.Id;
        delivery.MappedTokensJson = SerializeTokens(match.MappedTokens);
        return null;
    }

    private async Task RecordAsync(OutboxDelivery delivery, OutboxMessage message, ExecutionResult result, Activity? activity)
    {
        var now = _time.GetUtcNow();
        var decision = OutboxRetryPolicy.Decide(result, delivery.AttemptCount, _options.MaxAttempts);
        var outcome = new OutboxAttemptOutcome(delivery.Id, Owner, now)
        {
            ExecutionLogId = result.ExecutionLogId,
            Error = result.IsSuccess ? null : OutboxRetryPolicy.DescribeFailure(result),
        };

        try
        {
            // The outcome is recorded even while the worker stops, so a finished attempt is not repeated.
            var recorded = decision switch
            {
                OutboxDecision.Complete => await _services.Store.CompleteAsync(outcome, skipped: false, CancellationToken.None).ConfigureAwait(false),
                OutboxDecision.Skip => await _services.Store.CompleteAsync(outcome, skipped: true, CancellationToken.None).ConfigureAwait(false),
                OutboxDecision.Schedule => await _services.Store.ScheduleAsync(
                    outcome,
                    now + OutboxRetryPolicy.NextDelay(delivery.AttemptCount, _options, Random.Shared.NextDouble()),
                    CancellationToken.None).ConfigureAwait(false),
                _ => await _services.Store.DeadLetterAsync(outcome, CancellationToken.None).ConfigureAwait(false),
            };

            var outcomeName = decision switch
            {
                OutboxDecision.Complete => "completed",
                OutboxDecision.Skip => "skipped",
                OutboxDecision.Schedule => "scheduled",
                _ => "dead_lettered",
            };
            activity?.SetTag(DynamicApiTelemetry.Tags.OutboxOutcome, outcomeName);
            DynamicApiTelemetry.SetError(activity, result.IsSuccess ? null : result.ErrorCategory ?? ErrorCategory.UnhandledException);
            if (!recorded)
            {
                Log.LeaseLost(_logger, delivery.Id);
                return;
            }

            var tags = MetricTags(message);
            var attemptTags = tags;
            attemptTags.Add(DynamicApiTelemetry.Tags.OutboxOutcome, outcomeName);
            DynamicApiTelemetry.OutboxAttempts.Add(1, attemptTags);
            if (decision is OutboxDecision.Complete or OutboxDecision.Skip)
            {
                DynamicApiTelemetry.OutboxDeliveryLag.Record(Math.Max(0, (now - message.EnqueuedAtUtc).TotalSeconds), tags);
            }
            else if (decision == OutboxDecision.DeadLetter)
            {
                DynamicApiTelemetry.OutboxDeadLetters.Add(1, tags);
                Log.DeadLettered(_logger, delivery.Id, message.EventName, delivery.AttemptCount, outcome.Error);
            }
        }
#pragma warning disable CA1031 // The lease expires and the delivery is attempted again.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Log.RecordFailed(_logger, ex, delivery.Id);
        }
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = 6001, Level = LogLevel.Error, Message = "Outbox message {MessageId} ({EventName}) could not be expanded; it stays pending and is retried.")]
        public static partial void ExpansionFailed(ILogger logger, Exception exception, Guid messageId, string eventName);

        [LoggerMessage(EventId = 6002, Level = LogLevel.Warning, Message = "Trigger {Trigger} could not be evaluated for outbox message {MessageId}; its delivery is dead-lettered: {Error}")]
        public static partial void DeadLetteredAtExpansion(ILogger logger, string trigger, Guid messageId, string error);

        [LoggerMessage(EventId = 6003, Level = LogLevel.Warning, Message = "Outbox delivery {DeliveryId} ({EventName}) was dead-lettered after {Attempts} attempt(s): {Error}")]
        public static partial void DeadLettered(ILogger logger, Guid deliveryId, string eventName, int attempts, string? error);

        [LoggerMessage(EventId = 6004, Level = LogLevel.Warning, Message = "Outbox delivery {DeliveryId} finished after its lease was taken over; its outcome was ignored.")]
        public static partial void LeaseLost(ILogger logger, Guid deliveryId);

        [LoggerMessage(EventId = 6005, Level = LogLevel.Error, Message = "The outcome of outbox delivery {DeliveryId} could not be recorded; it is attempted again after its lease expires.")]
        public static partial void RecordFailed(ILogger logger, Exception exception, Guid deliveryId);

        [LoggerMessage(EventId = 6006, Level = LogLevel.Information, Message = "Outbox delivery {DeliveryId} was abandoned while the worker stopped; it is attempted again after its lease expires.")]
        public static partial void Abandoned(ILogger logger, Guid deliveryId);
    }
}
