using System.Text.Json;
using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Tenancy;

namespace DynamicApiIntegration.Testing;

/// <summary>
/// In-memory implementation of every store contract, for tests. Records are copied on write and on read, the
/// way a database would, and the uniqueness rules of the EF schema are enforced on write.
/// </summary>
public sealed class InMemoryIntegrationStore :
    IEndpointStore, IEndpointAuthStore, ISubscriptionStore, ITriggerStore, IExecutionLogStore
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, ApiEndpoint> _endpoints = [];
    private readonly Dictionary<Guid, EndpointAuth> _auths = [];
    private readonly Dictionary<Guid, ApiSubscription> _subscriptions = [];
    private readonly Dictionary<Guid, ApiTrigger> _triggers = [];
    private readonly List<ApiExecutionLog> _logs = [];

    /// <summary>Log records written so far.</summary>
    public IReadOnlyList<ApiExecutionLog> Logs
    {
        get
        {
            lock (_gate)
            {
                return _logs.Select(Copy).ToList();
            }
        }
    }

    /// <summary>Adds or replaces an endpoint. Rejects a duplicate name within the tenant.</summary>
    public void Save(ApiEndpoint endpoint)
    {
        lock (_gate)
        {
            if (_endpoints.Values.Any(e => e.Id != endpoint.Id
                && string.Equals(e.TenantId, endpoint.TenantId, StringComparison.Ordinal)
                && string.Equals(e.Name, endpoint.Name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new EndpointConfigurationException($"An endpoint named '{endpoint.Name}' already exists in this tenant.");
            }

            _endpoints[endpoint.Id] = Copy(endpoint);
        }
    }

    /// <summary>Adds or replaces an auth record. Rejects a second record for the same endpoint.</summary>
    public void Save(EndpointAuth auth)
    {
        lock (_gate)
        {
            if (_auths.Values.Any(a => a.Id != auth.Id && a.EndpointId == auth.EndpointId))
            {
                throw new EndpointConfigurationException("The endpoint already has an authentication record.");
            }

            _auths[auth.Id] = Copy(auth);
        }
    }

    /// <summary>Adds or replaces a subscription. Rejects a duplicate name within the endpoint.</summary>
    public void Save(ApiSubscription subscription)
    {
        lock (_gate)
        {
            if (_subscriptions.Values.Any(s => s.Id != subscription.Id
                && s.EndpointId == subscription.EndpointId
                && string.Equals(s.Name, subscription.Name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new EndpointConfigurationException($"A subscription named '{subscription.Name}' already exists on this endpoint.");
            }

            _subscriptions[subscription.Id] = Copy(subscription);
        }
    }

    /// <summary>Adds or replaces a trigger.</summary>
    public void Save(ApiTrigger trigger)
    {
        lock (_gate)
        {
            _triggers[trigger.Id] = Copy(trigger);
        }
    }

    Task<ApiEndpoint?> IEndpointStore.GetByIdAsync(TenantScope scope, Guid id, CancellationToken cancellationToken) =>
        Read(cancellationToken, () => _endpoints.TryGetValue(id, out var e) && scope.CanSee(e.TenantId) ? e : null);

    Task<ApiEndpoint?> IEndpointStore.GetByNameAsync(TenantScope scope, string name, CancellationToken cancellationToken) =>
        Read(cancellationToken, () => _endpoints.Values
            .Where(e => scope.CanSee(e.TenantId) && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => scope.Precedence(e.TenantId))
            .FirstOrDefault());

    Task<IReadOnlyList<ApiEndpoint>> IEndpointStore.ListAsync(TenantScope scope, EndpointListQuery query, CancellationToken cancellationToken) =>
        ReadList(cancellationToken, () => _endpoints.Values
            .Where(e => scope.CanSee(e.TenantId) && (!query.ActiveOnly || e.IsActive))
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.TenantId, StringComparer.Ordinal)
            .Skip(query.Skip)
            .Take(query.Take));

    Task<EndpointAuth?> IEndpointAuthStore.GetByEndpointIdAsync(TenantScope scope, Guid endpointId, CancellationToken cancellationToken) =>
        Read(cancellationToken, () => _endpoints.TryGetValue(endpointId, out var e) && scope.CanSee(e.TenantId)
            ? _auths.Values.FirstOrDefault(a => a.EndpointId == endpointId)
            : null);

    Task<ApiSubscription?> ISubscriptionStore.GetByIdAsync(TenantScope scope, Guid id, CancellationToken cancellationToken) =>
        Read(cancellationToken, () => _subscriptions.TryGetValue(id, out var s) && scope.CanSee(s.TenantId) ? s : null);

    Task<ApiSubscription?> ISubscriptionStore.GetByEndpointIdAndNameAsync(TenantScope scope, Guid endpointId, string name, CancellationToken cancellationToken) =>
        Read(cancellationToken, () => _subscriptions.Values.FirstOrDefault(s =>
            s.EndpointId == endpointId && scope.CanSee(s.TenantId) && string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)));

    Task<IReadOnlyList<ApiSubscription>> ISubscriptionStore.GetActiveByEndpointIdAsync(TenantScope scope, Guid endpointId, CancellationToken cancellationToken) =>
        ReadList(cancellationToken, () => _subscriptions.Values
            .Where(s => s.EndpointId == endpointId && s.IsActive && scope.CanSee(s.TenantId))
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase));

    Task<ApiTrigger?> ITriggerStore.GetByIdAsync(TenantScope scope, Guid id, CancellationToken cancellationToken) =>
        Read(cancellationToken, () => _triggers.TryGetValue(id, out var t) && scope.CanSee(t.TenantId) ? t : null);

    Task<IReadOnlyList<ApiTrigger>> ITriggerStore.GetActiveByEventNameAsync(TenantScope scope, string eventName, CancellationToken cancellationToken) =>
        ReadList(cancellationToken, () => _triggers.Values
            .Where(t => t.IsActive && scope.CanSee(t.TenantId) && string.Equals(t.EventName, eventName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => t.ExecutionOrder)
            .ThenBy(t => t.Name, StringComparer.Ordinal));

    Task<IReadOnlyList<ApiTrigger>> ITriggerStore.GetBySubscriptionIdAsync(TenantScope scope, Guid subscriptionId, CancellationToken cancellationToken) =>
        ReadList(cancellationToken, () => _triggers.Values
            .Where(t => t.SubscriptionId == subscriptionId && scope.CanSee(t.TenantId))
            .OrderBy(t => t.ExecutionOrder)
            .ThenBy(t => t.Name, StringComparer.Ordinal));

    Task IExecutionLogStore.WriteAsync(ApiExecutionLog log, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _logs.Add(Copy(log));
        }

        return Task.CompletedTask;
    }

    private Task<T?> Read<T>(CancellationToken cancellationToken, Func<T?> query)
        where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var result = query();
            return Task.FromResult(result is null ? null : Copy(result));
        }
    }

    private Task<IReadOnlyList<T>> ReadList<T>(CancellationToken cancellationToken, Func<IEnumerable<T>> query)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<T>>(query().Select(Copy).ToList());
        }
    }

    private static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;
}
