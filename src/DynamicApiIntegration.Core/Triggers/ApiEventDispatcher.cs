using System.Text;
using System.Text.Json;
using DynamicApiIntegration.Core.Abstractions;
using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.Conditions;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Telemetry;
using DynamicApiIntegration.Core.Tenancy;
using DynamicApiIntegration.Core.Validation;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DynamicApiIntegration.Core.Triggers;

/// <summary>Publishes events to their triggers.</summary>
public interface IApiEventDispatcher
{
    /// <summary>
    /// Finds the active triggers for the event, evaluates their conditions and executes their subscriptions. Failures
    /// are reported in the result; only caller cancellation throws.
    /// </summary>
    /// <param name="request">The event.</param>
    /// <param name="cancellationToken">Cancels the dispatch.</param>
    Task<TriggerDispatchResult> PublishAsync(EventPublishRequest request, CancellationToken cancellationToken = default);
}

/// <summary>The cascade depth of the dispatch running in the current async flow.</summary>
public static class EventCascade
{
    private static readonly AsyncLocal<int?> s_depth = new();

    /// <summary>The depth of the running dispatch, or null outside a dispatch.</summary>
    public static int? CurrentDepth
    {
        get => s_depth.Value;
        internal set => s_depth.Value = value;
    }
}

/// <summary>The default event dispatcher.</summary>
public sealed partial class ApiEventDispatcher : IApiEventDispatcher
{
    private readonly ITriggerStore _triggers;
    private readonly ISubscriptionStore _subscriptions;
    private readonly IApiExecutionEngine _engine;
    private readonly ITriggerConditionEvaluator _conditions;
    private readonly EventDispatchOptions _options;
    private readonly ConfigurationValidationOptions _validation;
    private readonly IntegrationConfigurationValidator _validator;
    private readonly ITenantContextAccessor? _tenantAccessor;
    private readonly ILogger _logger;

    /// <summary>Creates the dispatcher.</summary>
    /// <param name="triggers">The trigger store.</param>
    /// <param name="subscriptions">The subscription store.</param>
    /// <param name="engine">Executes the target subscriptions.</param>
    /// <param name="conditions">Evaluates trigger conditions.</param>
    /// <param name="options">Dispatch limits.</param>
    /// <param name="validation">Validation settings (shared configuration).</param>
    /// <param name="tenantAccessor">The ambient tenant, if any.</param>
    /// <param name="logger">The logger.</param>
    public ApiEventDispatcher(
        ITriggerStore triggers,
        ISubscriptionStore subscriptions,
        IApiExecutionEngine engine,
        ITriggerConditionEvaluator? conditions = null,
        EventDispatchOptions? options = null,
        ConfigurationValidationOptions? validation = null,
        ITenantContextAccessor? tenantAccessor = null,
        ILogger<ApiEventDispatcher>? logger = null)
    {
        _triggers = triggers ?? throw new ArgumentNullException(nameof(triggers));
        _subscriptions = subscriptions ?? throw new ArgumentNullException(nameof(subscriptions));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _conditions = conditions ?? new JsonPathTriggerConditionEvaluator();
        _options = options ?? new EventDispatchOptions();
        _validation = validation ?? new ConfigurationValidationOptions();
        _validator = new IntegrationConfigurationValidator(_validation);
        _tenantAccessor = tenantAccessor;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    /// <inheritdoc />
    public async Task<TriggerDispatchResult> PublishAsync(EventPublishRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var eventName = string.IsNullOrWhiteSpace(request.EventName) ? string.Empty : _options.NormalizeEventName(request.EventName);
        var correlationId = string.IsNullOrWhiteSpace(request.CorrelationId) ? Guid.NewGuid().ToString("N") : request.CorrelationId;
        var depth = EventCascade.CurrentDepth is { } running ? Math.Max(running + 1, request.CascadeDepth) : request.CascadeDepth;
        using var activity = DynamicApiTelemetry.Source.StartActivity("dynamic_api.dispatch");
        activity?.SetTag(DynamicApiTelemetry.Tags.Event, eventName);
        activity?.SetTag("dynamic_api.cascade_depth", depth);

        TriggerDispatchResult Fail(string message)
        {
            DispatchLog.Rejected(_logger, eventName, correlationId, message);
            DynamicApiTelemetry.SetError(activity, ErrorCategory.TriggerEvaluation);
            return new TriggerDispatchResult
            {
                EventName = eventName,
                CorrelationId = correlationId,
                CascadeDepth = depth,
                Errors = [new TriggerError(null, null, ErrorCategory.TriggerEvaluation, message)],
            };
        }

        if (eventName.Length == 0)
        {
            return Fail("The event name is required.");
        }

        if (depth > _options.MaxCascadeDepth)
        {
            return Fail($"Cascade depth {depth} exceeds the limit of {_options.MaxCascadeDepth}; the event was not dispatched.");
        }

        var payloadBytes = request.Payload is null ? 0 : Encoding.UTF8.GetByteCount(request.Payload);
        if (payloadBytes > _options.MaxPayloadBytes)
        {
            return Fail($"The payload is {payloadBytes} bytes, over the limit of {_options.MaxPayloadBytes}; no trigger was run.");
        }

        var tenant = TenantIds.Resolve(request.TenantId, _tenantAccessor);
        if (!TenantIds.TryValidate(tenant, out var tenantError))
        {
            return new TriggerDispatchResult
            {
                EventName = eventName,
                CorrelationId = correlationId,
                CascadeDepth = depth,
                Errors = [new TriggerError(null, null, ErrorCategory.Configuration, tenantError!)],
            };
        }

        JsonDocument payload;
        try
        {
            payload = JsonDocument.Parse(string.IsNullOrWhiteSpace(request.Payload) ? "{}" : request.Payload);
        }
        catch (JsonException ex)
        {
            return Fail("The payload is not valid JSON: " + ex.Message);
        }

        using (payload)
        {
            var scope = TenantScope.For(tenant, _validation.EnableSharedConfiguration);
            var triggers = (await _triggers.GetActiveByEventNameAsync(scope, eventName, cancellationToken).ConfigureAwait(false))
                .Where(t => t.IsActive)
                .OrderBy(t => t.ExecutionOrder)
                .ToList();

            var dispatch = new Dispatch(request, eventName, tenant, scope, correlationId, depth, payload.RootElement, triggers.Count);
            var index = 0;
            foreach (var group in triggers.GroupBy(t => t.ExecutionOrder))
            {
                var members = group.Select(t => (Trigger: t, Index: index++)).ToList();
                if (members.Count > 1 && members.TrueForAll(m => m.Trigger.RunInParallel))
                {
                    await Parallel.ForEachAsync(
                        members,
                        new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, _options.MaxDegreeOfParallelism), CancellationToken = cancellationToken },
                        async (m, ct) => await RunTriggerAsync(dispatch, m.Trigger, m.Index, ct).ConfigureAwait(false)).ConfigureAwait(false);
                }
                else
                {
                    foreach (var (trigger, i) in members)
                    {
                        await RunTriggerAsync(dispatch, trigger, i, cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            var result = new TriggerDispatchResult
            {
                EventName = eventName,
                CorrelationId = correlationId,
                CascadeDepth = depth,
                Matched = triggers.Select(t => new MatchedTrigger(t.Id, t.Name, t.SubscriptionId)).ToList(),
                Skipped = dispatch.Outcomes.OfType<SkippedTrigger>().ToList(),
                Executions = dispatch.Outcomes.OfType<TriggerExecution>().ToList(),
                Errors = dispatch.Outcomes.OfType<TriggerError>().ToList(),
            };
            Record(activity, result, tenant);
            return result;
        }
    }

    private void Record(System.Diagnostics.Activity? activity, TriggerDispatchResult result, string? tenant)
    {
        activity?.SetTag(DynamicApiTelemetry.Tags.Tenant, tenant);
        activity?.SetTag("dynamic_api.triggers.matched", result.Matched.Count);
        activity?.SetTag("dynamic_api.triggers.executed", result.Executions.Count);
        if (result.Errors.Count > 0)
        {
            activity?.SetStatus(System.Diagnostics.ActivityStatusCode.Error, $"{result.Errors.Count} trigger error(s)");
        }

        var tags = default(System.Diagnostics.TagList);
        tags.Add(DynamicApiTelemetry.Tags.Event, result.EventName);
        if (_options.IncludeTenantInMetrics)
        {
            DynamicApiTelemetry.AddIfSet(ref tags, DynamicApiTelemetry.Tags.Tenant, tenant);
        }

        if (result.Matched.Count > 0)
        {
            DynamicApiTelemetry.TriggerMatches.Add(result.Matched.Count, tags);
        }

        foreach (var reason in result.Skipped.GroupBy(s => s.Reason))
        {
            var skipTags = tags;
            skipTags.Add(DynamicApiTelemetry.Tags.SkipReason, reason.Key.ToString());
            DynamicApiTelemetry.TriggerSkips.Add(reason.Count(), skipTags);
        }
    }

    private async Task RunTriggerAsync(Dispatch dispatch, ApiTrigger trigger, int index, CancellationToken cancellationToken)
    {
        try
        {
            dispatch.Outcomes[index] = await EvaluateAndExecuteAsync(dispatch, trigger, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // One trigger's failure must not stop the others.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            DispatchLog.TriggerFailed(_logger, ex, trigger.Name, dispatch.EventName, dispatch.CorrelationId);
            dispatch.Outcomes[index] = new TriggerError(trigger.Id, trigger.Name, ErrorCategory.UnhandledException, ex.GetType().Name + ": " + ex.Message);
        }
    }

    private async Task<object> EvaluateAndExecuteAsync(Dispatch dispatch, ApiTrigger trigger, CancellationToken cancellationToken)
    {
        var subscription = await _subscriptions.GetByIdAsync(dispatch.Scope, trigger.SubscriptionId, cancellationToken).ConfigureAwait(false);
        if (subscription is null)
        {
            return new SkippedTrigger(trigger.Id, trigger.Name, TriggerSkipReason.SubscriptionNotFound);
        }

        bool matches;
        Dictionary<string, object?> mapped;
        try
        {
            matches = _conditions.Evaluate(trigger.ConditionExpressionJson, dispatch.Payload);
            mapped = MapTokens(trigger.TokenMappingsJson, dispatch.Payload);
        }
        catch (InvalidConditionException ex)
        {
            return new TriggerError(trigger.Id, trigger.Name, ErrorCategory.TriggerEvaluation, ex.Message);
        }

        var validation = _validator.Validate(trigger, subscription);
        if (!validation.IsValid)
        {
            return new TriggerError(trigger.Id, trigger.Name, ErrorCategory.Configuration, string.Join(" ", validation.Errors.Select(e => e.ToString())));
        }

        if (!matches)
        {
            return new SkippedTrigger(trigger.Id, trigger.Name, TriggerSkipReason.ConditionNotMet);
        }

        if (!subscription.IsActive)
        {
            return new SkippedTrigger(trigger.Id, trigger.Name, TriggerSkipReason.SubscriptionInactive);
        }

        var previous = EventCascade.CurrentDepth;
        EventCascade.CurrentDepth = dispatch.Depth;
        try
        {
            var result = await _engine.ExecuteAsync(
                new ExecutionRequest
                {
                    SubscriptionId = subscription.Id,
                    TenantId = dispatch.TenantId,
                    Tokens = dispatch.Request.Tokens,
                    SensitiveTokens = dispatch.Request.SensitiveTokens,
                    MappedTokens = mapped,
                    CorrelationId = dispatch.CorrelationId,
                    TriggerId = trigger.Id,
                    TriggerEventName = dispatch.EventName,
                },
                cancellationToken).ConfigureAwait(false);
            return new TriggerExecution(trigger.Id, trigger.Name, result);
        }
        finally
        {
            EventCascade.CurrentDepth = previous;
        }
    }

    private static Dictionary<string, object?> MapTokens(string? mappingsJson, JsonElement payload)
    {
        var tokens = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(mappingsJson))
        {
            return tokens;
        }

        using var document = ParseMappings(mappingsJson);
        foreach (var mapping in document.RootElement.EnumerateObject())
        {
            if (mapping.Value.ValueKind != JsonValueKind.String)
            {
                throw new InvalidConditionException($"The token mapping for '{mapping.Name}' must be a payload path string.");
            }

            // A missing path leaves the token unmapped; a template that needs it then fails token resolution.
            if (JsonPayloadPath.TryResolve(payload, mapping.Value.GetString()!, out var value))
            {
                tokens[mapping.Name] = value.Clone();
            }
        }

        return tokens;
    }

    private static JsonDocument ParseMappings(string json)
    {
        try
        {
            var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                document.Dispose();
                throw new InvalidConditionException("The token mappings must be a JSON object mapping token names to payload paths.");
            }

            return document;
        }
        catch (JsonException ex)
        {
            throw new InvalidConditionException("The token mappings are not valid JSON: " + ex.Message, ex);
        }
    }

    private sealed class Dispatch(EventPublishRequest request, string eventName, string? tenantId, TenantScope scope, string correlationId, int depth, JsonElement payload, int count)
    {
        public EventPublishRequest Request { get; } = request;

        public string EventName { get; } = eventName;

        public string? TenantId { get; } = tenantId;

        public TenantScope Scope { get; } = scope;

        public string CorrelationId { get; } = correlationId;

        public int Depth { get; } = depth;

        public JsonElement Payload { get; } = payload;

        public object?[] Outcomes { get; } = new object?[count];
    }

    private static partial class DispatchLog
    {
        [LoggerMessage(EventId = 4001, Level = LogLevel.Warning, Message = "Event {EventName} (correlation {CorrelationId}) was not dispatched: {Reason}")]
        public static partial void Rejected(ILogger logger, string eventName, string correlationId, string reason);

        [LoggerMessage(EventId = 4002, Level = LogLevel.Error, Message = "Trigger {Trigger} for event {EventName} (correlation {CorrelationId}) failed; other triggers continue.")]
        public static partial void TriggerFailed(ILogger logger, Exception exception, string trigger, string eventName, string correlationId);
    }
}
