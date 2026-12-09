using System.Text.Json;
using DynamicApiIntegration.Core.Abstractions;
using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Tenancy;
using DynamicApiIntegration.Core.Triggers;
using Microsoft.AspNetCore.DataProtection;

namespace DynamicApiIntegration.Core.Outbox;

/// <summary>
/// The default <see cref="IOutboxDeliveryPublisher"/>: executes the delivery's subscription in-process. The execution
/// runs for the message's tenant, with the message's tokens, mode override and correlation id, the tokens mapped at
/// expansion, and the delivery's idempotency key. The execution mode is resolved now, not at enqueue. Sensitive
/// tokens are decrypted here; one that cannot be decrypted fails the delivery with <see cref="ErrorCategory.TokenResolution"/>.
/// </summary>
/// <param name="engine">The execution engine.</param>
/// <param name="dataProtection">Decrypts sensitive tokens; the key ring must be the one used to enqueue.</param>
public sealed class EngineOutboxDeliveryPublisher(IApiExecutionEngine engine, IDataProtectionProvider? dataProtection = null) : IOutboxDeliveryPublisher
{
    private readonly IApiExecutionEngine _engine = engine ?? throw new ArgumentNullException(nameof(engine));

    /// <inheritdoc />
    public async Task<ExecutionResult> DeliverAsync(OutboxDeliveryContext delivery, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        var message = delivery.Message;
        var sensitive = message.SensitiveTokensJson is null ? [] : JsonSerializer.Deserialize<string[]>(message.SensitiveTokensJson) ?? [];
        Dictionary<string, object?> tokens;
        try
        {
            tokens = OutboxTokenProtection.Read(message.TokensJson, sensitive, message.TenantId, dataProtection);
        }
        catch (TokenResolutionException ex)
        {
            return new ExecutionResult { IsSuccess = false, ErrorCategory = ErrorCategory.TokenResolution, ErrorMessage = ex.Message, CorrelationId = message.CorrelationId ?? string.Empty };
        }

        var request = new ExecutionRequest
        {
            SubscriptionId = delivery.Delivery.SubscriptionId,
            TenantId = message.TenantId,
            Tokens = tokens,
            SensitiveTokens = sensitive,
            MappedTokens = ReadTokens(delivery.Delivery.MappedTokensJson),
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

    private static Dictionary<string, object?> ReadTokens(string? json)
    {
        var tokens = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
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
