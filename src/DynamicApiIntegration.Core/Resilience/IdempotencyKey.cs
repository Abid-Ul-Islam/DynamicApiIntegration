using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Validation;

namespace DynamicApiIntegration.Core.Resilience;

/// <summary>Creates the idempotency header of one logical execution.</summary>
public static class IdempotencyKey
{
    /// <summary>
    /// Returns the idempotency header when the subscription enables it: the caller's key, or else a new one. Resolve it
    /// once per execution and reuse it for every attempt.
    /// </summary>
    /// <param name="subscription">The subscription.</param>
    /// <param name="callerKey">The caller-supplied key, or null.</param>
    /// <exception cref="EndpointConfigurationException">The header name or the caller's key is invalid.</exception>
    public static HeaderEntry? CreateHeader(ApiSubscription subscription, string? callerKey)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        if (!subscription.EnableIdempotencyKey)
        {
            return null;
        }

        var name = string.IsNullOrWhiteSpace(subscription.IdempotencyHeaderName) ? ApiSubscription.DefaultIdempotencyHeaderName : subscription.IdempotencyHeaderName;
        if (!HeaderEntryParser.IsValidName(name))
        {
            throw new EndpointConfigurationException($"'{name}' is not a valid idempotency header name.");
        }

        var value = string.IsNullOrEmpty(callerKey) ? Guid.NewGuid().ToString("N") : callerKey;
        if (HeaderEntryParser.ContainsControlCharacter(value))
        {
            throw new EndpointConfigurationException("The idempotency key contains a control character.");
        }

        return new HeaderEntry { Name = name, Value = value, Behavior = HeaderMergeBehavior.Replace };
    }
}
