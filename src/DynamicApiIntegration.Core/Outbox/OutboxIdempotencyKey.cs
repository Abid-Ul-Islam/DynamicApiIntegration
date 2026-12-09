namespace DynamicApiIntegration.Core.Outbox;

/// <summary>The idempotency key of an outbox delivery: the same on every attempt, including attempts after a restart.</summary>
public static class OutboxIdempotencyKey
{
    /// <summary>
    /// Returns <c>{caller key}:{trigger id}</c> when the message carries a caller key, otherwise
    /// <c>{message id}:{trigger id}</c> (ids in 32-digit hex).
    /// </summary>
    /// <param name="message">The message.</param>
    /// <param name="triggerId">The delivery's trigger.</param>
    public static string For(OutboxMessage message, Guid triggerId)
    {
        ArgumentNullException.ThrowIfNull(message);
        return string.IsNullOrEmpty(message.IdempotencyKey)
            ? $"{message.Id:N}:{triggerId:N}"
            : $"{message.IdempotencyKey}:{triggerId:N}";
    }
}
