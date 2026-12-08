namespace DynamicApiIntegration.Core.Caching;

/// <summary>Explicit invalidation of cached configuration, for use after configuration is changed.</summary>
public interface IDynamicApiConfigurationCache
{
    /// <summary>Drops every cached lookup.</summary>
    void InvalidateAll();

    /// <summary>
    /// Drops cached lookups that can see records of <paramref name="tenantId"/>. Passing null (a shared record
    /// changed) drops lookups of untenanted requests and of every tenant that includes shared configuration.
    /// </summary>
    /// <param name="tenantId">The tenant whose configuration changed, or null for shared configuration.</param>
    void InvalidateTenant(string? tenantId);
}
