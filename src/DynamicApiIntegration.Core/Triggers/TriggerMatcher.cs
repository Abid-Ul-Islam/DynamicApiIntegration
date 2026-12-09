using System.Text.Json;
using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.Conditions;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Tenancy;
using DynamicApiIntegration.Core.Validation;

namespace DynamicApiIntegration.Core.Triggers;

/// <summary>
/// Decides whether one trigger fires for a payload: loads its subscription, evaluates the condition and token mappings,
/// and validates the configuration. Shared by direct dispatch and outbox expansion.
/// </summary>
internal sealed class TriggerMatcher(ISubscriptionStore subscriptions, ITriggerConditionEvaluator conditions, IntegrationConfigurationValidator validator)
{
    public async Task<TriggerMatch> MatchAsync(TenantScope scope, ApiTrigger trigger, JsonElement payload, CancellationToken cancellationToken)
    {
        var subscription = await subscriptions.GetByIdAsync(scope, trigger.SubscriptionId, cancellationToken).ConfigureAwait(false);
        if (subscription is null)
        {
            return TriggerMatch.Skip(TriggerSkipReason.SubscriptionNotFound);
        }

        bool matches;
        Dictionary<string, object?> mapped;
        try
        {
            matches = conditions.Evaluate(trigger.ConditionExpressionJson, payload);
            mapped = MapTokens(trigger.TokenMappingsJson, payload);
        }
        catch (InvalidConditionException ex)
        {
            return TriggerMatch.Fail(ErrorCategory.TriggerEvaluation, ex.Message);
        }

        var validation = validator.Validate(trigger, subscription);
        if (!validation.IsValid)
        {
            return TriggerMatch.Fail(ErrorCategory.Configuration, string.Join(" ", validation.Errors.Select(e => e.ToString())));
        }

        if (!matches)
        {
            return TriggerMatch.Skip(TriggerSkipReason.ConditionNotMet);
        }

        return subscription.IsActive
            ? new TriggerMatch { Subscription = subscription, MappedTokens = mapped }
            : TriggerMatch.Skip(TriggerSkipReason.SubscriptionInactive);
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
}

/// <summary>The outcome of matching one trigger: a subscription to run, a skip reason, or an error.</summary>
internal sealed class TriggerMatch
{
    public ApiSubscription? Subscription { get; init; }

    public Dictionary<string, object?>? MappedTokens { get; init; }

    public TriggerSkipReason? SkipReason { get; init; }

    public ErrorCategory? ErrorCategory { get; init; }

    public string? ErrorMessage { get; init; }

    public static TriggerMatch Skip(TriggerSkipReason reason) => new() { SkipReason = reason };

    public static TriggerMatch Fail(ErrorCategory category, string message) => new() { ErrorCategory = category, ErrorMessage = message };
}
