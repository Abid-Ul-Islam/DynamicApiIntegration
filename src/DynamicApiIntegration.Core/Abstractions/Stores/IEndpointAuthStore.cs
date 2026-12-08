using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Tenancy;

namespace DynamicApiIntegration.Core.Abstractions.Stores;

/// <summary>Reads endpoint authentication records. A record is visible when its endpoint is visible.</summary>
public interface IEndpointAuthStore
{
    /// <summary>Gets the authentication record of an endpoint, or null.</summary>
    /// <param name="scope">The tenant scope.</param>
    /// <param name="endpointId">The endpoint id.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    Task<EndpointAuth?> GetByEndpointIdAsync(TenantScope scope, Guid endpointId, CancellationToken cancellationToken = default);
}
