using System.Text.Json;
using DynamicApiIntegration.Core.Abstractions;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Tenancy;
using DynamicApiIntegration.Core.Triggers;

namespace DynamicApiIntegration.Core.Outbox;

/// <summary>
/// The default <see cref="IOutboxDeliveryPublisher"/>: executes the delivery's subscription in-process. The execution
/// runs for the message's tenant, with the message's tokens, mode override and correlation id, the tokens mapped at
/// expansion, and the delivery's idempotency key. The execution mode is resolved now, not at enqueue.
/// </summary>
/// <param name="engine">The execution engine.</param>
public sealed class EngineOutboxDeliveryPublisher(IApiExecutionEngine engine) : IOutboxDeliveryPublisher
{
    private readonly IApiExecutionEngine _engine = engine ?? throw new ArgumentNullException(nameof(engine));

    /// <inheritdoc />
    public async Task<ExecutionResult> DeliverAsync(OutboxDeliveryContext delivery, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        var message = delivery.Message;
        var request = new ExecutionRequest
        {
            SubscriptionId = delivery.Delivery.SubscriptionId,
            TenantId = message.TenantId,
            Tokens = ReadTokens(message.TokensJson, StringComparer.Ordinal),
            SensitiveTokens = message.SensitiveTokensJson is null ? [] : JsonSerializer.Deserialize<string[]>(message.SensitiveTokensJson) ?? [],
            MappedTokens = ReadTokens(delivery.Delivery.MappedTokensJson, StringComparer.OrdinalIgnoreCase),
            ModeOverride = message.ModeOverride,
            CorrelationId = message.CorrelationId,
            IdempotencyKey = delivery.IdempotencyKey,
            TriggerId = delivery.Delivery.TriggerId,
            TriggerEventName = message.EventName,
        };

        // Events published by outcome handlers inherit the message's tenant and the next cascade depth, never the
        // worker's ambient context.
        var previousDepth = EventCascade.CurrentDepth;
        using var tenant = TenantIds.OverrideAmbient(message.TenantId);
        EventCascade.CurrentDepth = message.CascadeDepth;
        try
        {
            return await _engine.ExecuteAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            EventCascade.CurrentDepth = previousDepth;
        }
    }

    private static Dictionary<string, object?> ReadTokens(string? json, StringComparer comparer)
    {
        var tokens = new Dictionary<string, object?>(comparer);
        if (json is null)
        {
            return tokens;
        }

        using var document = JsonDocument.Parse(json);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            tokens[property.Name] = property.Value.Clone();
        }

        return tokens;
    }
}
