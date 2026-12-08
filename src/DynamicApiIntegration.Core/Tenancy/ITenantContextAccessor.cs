namespace DynamicApiIntegration.Core.Tenancy;

/// <summary>
/// Optional consumer-registered source of the ambient tenant, for example from the current HTTP request.
/// Used only when a request or publish carries no explicit tenant id.
/// </summary>
public interface ITenantContextAccessor
{
    /// <summary>The ambient tenant id, or null when there is none.</summary>
    string? TenantId { get; }
}
