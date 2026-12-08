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

    /// <summary>
    /// Resolves the tenant for a call: the explicit id wins; otherwise the accessor's ambient tenant; otherwise null.
    /// The result is not validated; use <see cref="TryValidate"/>.
    /// </summary>
    /// <param name="explicitTenantId">The tenant id given on the request, if any.</param>
    /// <param name="accessor">The registered tenant context accessor, if any.</param>
    public static string? Resolve(string? explicitTenantId, ITenantContextAccessor? accessor) =>
        explicitTenantId ?? accessor?.TenantId;
}
