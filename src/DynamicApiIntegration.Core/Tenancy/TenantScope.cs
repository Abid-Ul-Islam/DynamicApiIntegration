namespace DynamicApiIntegration.Core.Tenancy;

/// <summary>
/// Which configuration a lookup may see. Every store method takes one explicitly, so every store
/// implementation has to decide how it filters by tenant.
/// </summary>
/// <param name="TenantId">The requesting tenant, or null for an untenanted request.</param>
/// <param name="IncludeShared">
/// Whether shared records (tenant id null) are visible to a tenanted request. An untenanted request always
/// sees only shared records, whatever this flag says.
/// </param>
public readonly record struct TenantScope(string? TenantId, bool IncludeShared)
{
    /// <summary>The scope of an untenanted (single-tenant) request: only shared records are visible.</summary>
    public static TenantScope Shared => new(null, false);

    /// <summary>Creates the scope for a tenant.</summary>
    /// <param name="tenantId">The tenant, or null.</param>
    /// <param name="includeShared">Whether shared configuration is enabled.</param>
    public static TenantScope For(string? tenantId, bool includeShared = false) => new(tenantId, includeShared);

    /// <summary>Whether a record owned by <paramref name="recordTenantId"/> is visible in this scope.</summary>
    /// <param name="recordTenantId">The record's tenant id, or null for a shared record.</param>
    public bool CanSee(string? recordTenantId) =>
        recordTenantId is null
            ? TenantId is null || IncludeShared
            : TenantId is not null && string.Equals(recordTenantId, TenantId, StringComparison.Ordinal);

    /// <summary>
    /// Ranks a visible record so that tenant-owned records win over shared ones on a name collision:
    /// 0 for the tenant's own record, 1 for a shared record.
    /// </summary>
    /// <param name="recordTenantId">The record's tenant id.</param>
    public int Precedence(string? recordTenantId) => recordTenantId is null ? 1 : 0;
}
