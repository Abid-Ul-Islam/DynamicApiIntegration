using System.Runtime.CompilerServices;

namespace DynamicApiIntegration.Core.Tenancy;

/// <summary>Tenant id format rules and resolution.</summary>
public static class TenantIds
{
    /// <summary>The maximum tenant id length.</summary>
    public const int MaxLength = 64;

    /// <summary>
    /// Checks the tenant id format: null (no tenant) is valid; otherwise the id must be non-empty, at most
    /// <see cref="MaxLength"/> characters, and contain no control characters.
    /// </summary>
    /// <param name="tenantId">The tenant id.</param>
    /// <param name="error">Why the id is invalid, or null.</param>
    public static bool TryValidate(string? tenantId, out string? error)
    {
        error = tenantId switch
        {
            null => null,
            { Length: 0 } => "Tenant id must not be empty.",
            { Length: > MaxLength } => $"Tenant id must be at most {MaxLength} characters.",
            _ when tenantId.Any(char.IsControl) => "Tenant id must not contain control characters.",
            _ => null,
        };
        return error is null;
    }

    private static readonly AsyncLocal<StrongBox<string?>?> s_ambientOverride = new();

    /// <summary>
    /// Resolves the tenant for a call: the explicit id wins; otherwise the ambient tenant, which is the accessor's,
    /// except while an outbox delivery runs, when it is the delivered message's tenant (possibly null); otherwise null.
    /// The result is not validated; use <see cref="TryValidate"/>.
    /// </summary>
    /// <param name="explicitTenantId">The tenant id given on the request, if any.</param>
    /// <param name="accessor">The registered tenant context accessor, if any.</param>
    public static string? Resolve(string? explicitTenantId, ITenantContextAccessor? accessor) =>
        explicitTenantId ?? (s_ambientOverride.Value is { } ambient ? ambient.Value : accessor?.TenantId);

    /// <summary>
    /// Makes <paramref name="tenantId"/> the ambient tenant of the current async flow, in place of the accessor's,
    /// until the returned scope is disposed.
    /// </summary>
    internal static AmbientTenantScope OverrideAmbient(string? tenantId)
    {
        var previous = s_ambientOverride.Value;
        s_ambientOverride.Value = new StrongBox<string?>(tenantId);
        return new AmbientTenantScope(previous);
    }

    /// <summary>Restores the previous ambient tenant.</summary>
    internal readonly struct AmbientTenantScope(StrongBox<string?>? previous) : IDisposable
    {
        public void Dispose() => s_ambientOverride.Value = previous;
    }
}
