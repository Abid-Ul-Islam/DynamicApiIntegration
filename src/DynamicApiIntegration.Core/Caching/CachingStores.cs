using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Tenancy;

namespace DynamicApiIntegration.Core.Caching;

/// <summary>Caches <see cref="IEndpointStore"/> lookups by id and by name. Listing is not cached.</summary>
/// <param name="inner">The store to read from.</param>
/// <param name="cache">The cache.</param>
public sealed class CachingEndpointStore(IEndpointStore inner, DynamicApiConfigurationCache cache) : IEndpointStore
{
    /// <inheritdoc />
    public Task<ApiEndpoint?> GetByIdAsync(TenantScope scope, Guid id, CancellationToken cancellationToken = default) =>
        cache.GetOrLoadAsync(scope, "endpoint-id", id.ToString("N"), ct => inner.GetByIdAsync(scope, id, ct), cancellationToken);

    /// <inheritdoc />
    public Task<ApiEndpoint?> GetByNameAsync(TenantScope scope, string name, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        return cache.GetOrLoadAsync(scope, "endpoint-name", name.ToUpperInvariant(), ct => inner.GetByNameAsync(scope, name, ct), cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ApiEndpoint>> ListAsync(TenantScope scope, EndpointListQuery query, CancellationToken cancellationToken = default) =>
        inner.ListAsync(scope, query, cancellationToken);
}

/// <summary>Caches <see cref="IEndpointAuthStore"/> lookups.</summary>
/// <param name="inner">The store to read from.</param>
/// <param name="cache">The cache.</param>
public sealed class CachingEndpointAuthStore(IEndpointAuthStore inner, DynamicApiConfigurationCache cache) : IEndpointAuthStore
{
    /// <inheritdoc />
    public Task<EndpointAuth?> GetByEndpointIdAsync(TenantScope scope, Guid endpointId, CancellationToken cancellationToken = default) =>
        cache.GetOrLoadAsync(scope, "auth-endpoint", endpointId.ToString("N"), ct => inner.GetByEndpointIdAsync(scope, endpointId, ct), cancellationToken);
}

/// <summary>Caches <see cref="ISubscriptionStore"/> lookups.</summary>
/// <param name="inner">The store to read from.</param>
/// <param name="cache">The cache.</param>
public sealed class CachingSubscriptionStore(ISubscriptionStore inner, DynamicApiConfigurationCache cache) : ISubscriptionStore
{
    /// <inheritdoc />
    public Task<ApiSubscription?> GetByIdAsync(TenantScope scope, Guid id, CancellationToken cancellationToken = default) =>
        cache.GetOrLoadAsync(scope, "subscription-id", id.ToString("N"), ct => inner.GetByIdAsync(scope, id, ct), cancellationToken);

    /// <inheritdoc />
    public Task<ApiSubscription?> GetByEndpointIdAndNameAsync(TenantScope scope, Guid endpointId, string name, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        return cache.GetOrLoadAsync(
            scope,
            "subscription-name",
            endpointId.ToString("N") + "/" + name.ToUpperInvariant(),
            ct => inner.GetByEndpointIdAndNameAsync(scope, endpointId, name, ct),
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ApiSubscription>> GetActiveByEndpointIdAsync(TenantScope scope, Guid endpointId, CancellationToken cancellationToken = default) =>
        await cache.GetOrLoadAsync(
            scope,
            "subscriptions-active",
            endpointId.ToString("N"),
            async ct => (IReadOnlyList<ApiSubscription>?)await inner.GetActiveByEndpointIdAsync(scope, endpointId, ct).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false) ?? [];
}

/// <summary>Caches <see cref="ITriggerStore"/> lookups.</summary>
/// <param name="inner">The store to read from.</param>
/// <param name="cache">The cache.</param>
public sealed class CachingTriggerStore(ITriggerStore inner, DynamicApiConfigurationCache cache) : ITriggerStore
{
    /// <inheritdoc />
    public Task<ApiTrigger?> GetByIdAsync(TenantScope scope, Guid id, CancellationToken cancellationToken = default) =>
        cache.GetOrLoadAsync(scope, "trigger-id", id.ToString("N"), ct => inner.GetByIdAsync(scope, id, ct), cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ApiTrigger>> GetActiveByEventNameAsync(TenantScope scope, string eventName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventName);
        return await cache.GetOrLoadAsync(
            scope,
            "triggers-event",
            eventName.ToUpperInvariant(),
            async ct => (IReadOnlyList<ApiTrigger>?)await inner.GetActiveByEventNameAsync(scope, eventName, ct).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false) ?? [];
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ApiTrigger>> GetBySubscriptionIdAsync(TenantScope scope, Guid subscriptionId, CancellationToken cancellationToken = default) =>
        await cache.GetOrLoadAsync(
            scope,
            "triggers-subscription",
            subscriptionId.ToString("N"),
            async ct => (IReadOnlyList<ApiTrigger>?)await inner.GetBySubscriptionIdAsync(scope, subscriptionId, ct).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false) ?? [];
}
