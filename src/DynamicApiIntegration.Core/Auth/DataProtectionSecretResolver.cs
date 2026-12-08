using DynamicApiIntegration.Core.Abstractions;
using Microsoft.AspNetCore.DataProtection;

namespace DynamicApiIntegration.Core.Auth;

/// <summary>
/// Credential fields hold ciphertext produced by <see cref="Protect"/> with ASP.NET Core Data Protection. Ciphertext
/// is bound to the tenant that owns the record: a value protected for one tenant cannot be decrypted from another tenant's record.
/// </summary>
public sealed class DataProtectionSecretResolver : ISecretResolver
{
    /// <summary>The base Data Protection purpose.</summary>
    public const string Purpose = "DynamicApiIntegration.Secrets.v1";

    private readonly IDataProtectionProvider _provider;

    /// <summary>Creates the resolver.</summary>
    /// <param name="provider">The Data Protection provider (with persisted, shared keys in production).</param>
    public DataProtectionSecretResolver(IDataProtectionProvider provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
    }

    /// <summary>Encrypts a secret for storage in a credential field or secret header.</summary>
    /// <param name="plaintext">The secret.</param>
    /// <param name="tenantId">The tenant that owns the record, or null for a shared record.</param>
    public string Protect(string plaintext, string? tenantId) => ProtectorFor(tenantId).Protect(plaintext);

    /// <inheritdoc />
    public ValueTask<string?> ResolveAsync(SecretReference reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<string?>(ProtectorFor(reference.OwnerTenantId).Unprotect(reference.Reference));
    }

    private IDataProtector ProtectorFor(string? tenantId) =>
        tenantId is null ? _provider.CreateProtector(Purpose, "shared") : _provider.CreateProtector(Purpose, "tenant", tenantId);
}
