namespace DynamicApiIntegration.Core.Abstractions;

/// <summary>A secret to resolve, with where it is used.</summary>
/// <param name="Reference">The stored reference (for example <c>kv://payments/stripe-token</c>) or ciphertext.</param>
/// <param name="TenantId">The tenant the execution runs for, or null.</param>
/// <param name="EndpointName">The endpoint the secret is used for.</param>
/// <param name="Field">The field holding the reference, for example <c>BearerToken</c> or <c>Header:X-Partner-Secret</c>.</param>
/// <param name="OwnerTenantId">
/// The tenant that owns the configuration record holding the reference (null for a shared record). Differs from
/// <paramref name="TenantId"/> when a tenant uses shared configuration.
/// </param>
public sealed record SecretReference(string Reference, string? TenantId, string? EndpointName, string Field, string? OwnerTenantId);

/// <summary>
/// Turns secret references into secret values: Azure Key Vault, AWS Secrets Manager, Data Protection, a custom
/// KMS and so on. Called on every execution; cache inside the implementation if needed (and expire the cache so
/// rotated secrets are picked up).
/// </summary>
public interface ISecretResolver
{
    /// <summary>Resolves a secret. Return null when it does not exist; throw when the secret source fails.</summary>
    /// <param name="reference">The reference to resolve.</param>
    /// <param name="cancellationToken">Cancels resolution.</param>
    ValueTask<string?> ResolveAsync(SecretReference reference, CancellationToken cancellationToken);
}
