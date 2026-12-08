using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Tenancy;

namespace DynamicApiIntegration.Core.Abstractions.Stores;

/// <summary>Reads endpoints. Every lookup returns only records visible in the given <see cref="TenantScope"/>.</summary>
public interface IEndpointStore
{
    /// <summary>Gets an endpoint by id, or null when it does not exist or is not visible in the scope.</summary>
    /// <param name="scope">The tenant scope.</param>
    /// <param name="id">The endpoint id.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    Task<ApiEndpoint?> GetByIdAsync(TenantScope scope, Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets an endpoint by name (case-insensitive). When both the tenant's own and a shared endpoint match,
    /// the tenant's own is returned.
    /// </summary>
    /// <param name="scope">The tenant scope.</param>
    /// <param name="name">The endpoint name.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    Task<ApiEndpoint?> GetByNameAsync(TenantScope scope, string name, CancellationToken cancellationToken = default);

    /// <summary>Lists endpoints visible in the scope, ordered by name.</summary>
    /// <param name="scope">The tenant scope.</param>
    /// <param name="query">Paging and filter options.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    Task<IReadOnlyList<ApiEndpoint>> ListAsync(TenantScope scope, EndpointListQuery query, CancellationToken cancellationToken = default);
}

/// <summary>Paging and filtering for <see cref="IEndpointStore.ListAsync"/>.</summary>
/// <param name="ActiveOnly">Return only active endpoints.</param>
/// <param name="Skip">Number of records to skip.</param>
/// <param name="Take">Maximum number of records to return.</param>
public sealed record EndpointListQuery(bool ActiveOnly = false, int Skip = 0, int Take = 100);
