using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Tenancy;

namespace DynamicApiIntegration.Core.Abstractions.Stores;

/// <summary>Reads subscriptions. Every lookup returns only records visible in the given <see cref="TenantScope"/>.</summary>
public interface ISubscriptionStore
{
    /// <summary>Gets a subscription by id, or null when it does not exist or is not visible in the scope.</summary>
    /// <param name="scope">The tenant scope.</param>
    /// <param name="id">The subscription id.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    Task<ApiSubscription?> GetByIdAsync(TenantScope scope, Guid id, CancellationToken cancellationToken = default);

    /// <summary>Gets a subscription by endpoint and name (case-insensitive), or null.</summary>
    /// <param name="scope">The tenant scope.</param>
    /// <param name="endpointId">The endpoint id.</param>
    /// <param name="name">The subscription name.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    Task<ApiSubscription?> GetByEndpointIdAndNameAsync(TenantScope scope, Guid endpointId, string name, CancellationToken cancellationToken = default);

    /// <summary>Gets the active subscriptions of an endpoint, ordered by name.</summary>
    /// <param name="scope">The tenant scope.</param>
    /// <param name="endpointId">The endpoint id.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    Task<IReadOnlyList<ApiSubscription>> GetActiveByEndpointIdAsync(TenantScope scope, Guid endpointId, CancellationToken cancellationToken = default);
}
