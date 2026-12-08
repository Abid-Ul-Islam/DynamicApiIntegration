using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Tenancy;

namespace DynamicApiIntegration.Core.Abstractions.Stores;

/// <summary>Reads triggers. Every lookup returns only records visible in the given <see cref="TenantScope"/>.</summary>
public interface ITriggerStore
{
    /// <summary>Gets a trigger by id, or null when it does not exist or is not visible in the scope.</summary>
    /// <param name="scope">The tenant scope.</param>
    /// <param name="id">The trigger id.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    Task<ApiTrigger?> GetByIdAsync(TenantScope scope, Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the active triggers for an event (case-insensitive), ordered by <see cref="ApiTrigger.ExecutionOrder"/>
    /// and then by name.
    /// </summary>
    /// <param name="scope">The tenant scope.</param>
    /// <param name="eventName">The event name.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    Task<IReadOnlyList<ApiTrigger>> GetActiveByEventNameAsync(TenantScope scope, string eventName, CancellationToken cancellationToken = default);

    /// <summary>Gets all triggers (active or not) that target a subscription.</summary>
    /// <param name="scope">The tenant scope.</param>
    /// <param name="subscriptionId">The subscription id.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    Task<IReadOnlyList<ApiTrigger>> GetBySubscriptionIdAsync(TenantScope scope, Guid subscriptionId, CancellationToken cancellationToken = default);
}
