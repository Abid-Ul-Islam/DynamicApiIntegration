using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Outbox;

/// <summary>
/// Performs one delivery attempt. The default runs the subscription in-process through
/// <see cref="Abstractions.IApiExecutionEngine"/>; a broker transport can replace it.
/// </summary>
public interface IOutboxDeliveryPublisher
{
    /// <summary>Attempts the delivery. The worker classifies the result as success, skip, retry or dead-letter.</summary>
    /// <param name="delivery">The claimed delivery.</param>
    /// <param name="cancellationToken">Cancels the attempt; the delivery's lease then expires and it is retried.</param>
    Task<ExecutionResult> DeliverAsync(OutboxDeliveryContext delivery, CancellationToken cancellationToken);
}

/// <summary>What a publisher needs to attempt a delivery.</summary>
/// <param name="Delivery">The delivery.</param>
/// <param name="Message">Its message.</param>
/// <param name="IdempotencyKey">The idempotency key, the same on every attempt of this delivery.</param>
public sealed record OutboxDeliveryContext(OutboxDelivery Delivery, OutboxMessage Message, string IdempotencyKey);
