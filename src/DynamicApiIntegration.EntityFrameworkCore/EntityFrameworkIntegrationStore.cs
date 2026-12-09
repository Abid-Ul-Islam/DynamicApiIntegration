using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace DynamicApiIntegration.EntityFrameworkCore;

/// <summary>
/// The EF Core stores. Each call uses its own short-lived context from <see cref="IDbContextFactory{TContext}"/>, so
/// triggers can run in parallel and writing a log never saves your own pending changes. Reads do not track entities.
/// </summary>
/// <typeparam name="TContext">A context with the DynamicApiIntegration mappings applied.</typeparam>
/// <param name="contextFactory">Creates the contexts.</param>
public sealed class EntityFrameworkIntegrationStore<TContext>(IDbContextFactory<TContext> contextFactory) :
    IEndpointStore, IEndpointAuthStore, ISubscriptionStore, ITriggerStore, IExecutionLogStore
    where TContext : DbContext
{
    /// <inheritdoc />
    public Task<ApiEndpoint?> GetByIdAsync(TenantScope scope, Guid id, CancellationToken cancellationToken = default) =>
        QueryAsync(c => c.Set<ApiEndpoint>().VisibleTo(scope).FirstOrDefaultAsync(e => e.Id == id, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<ApiEndpoint?> GetByNameAsync(TenantScope scope, string name, CancellationToken cancellationToken = default) =>
        QueryAsync(
            c => c.Set<ApiEndpoint>().VisibleTo(scope)
                .Where(e => e.Name == name)
                .OrderBy(e => e.TenantId == null ? 1 : 0)
                .FirstOrDefaultAsync(cancellationToken),
            cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<ApiEndpoint>> ListAsync(TenantScope scope, EndpointListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return ListAsync(
            c => c.Set<ApiEndpoint>().VisibleTo(scope)
                .Where(e => !query.ActiveOnly || e.IsActive)
                .OrderBy(e => e.Name).ThenBy(e => e.TenantId)
                .Skip(query.Skip).Take(query.Take),
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<EndpointAuth?> GetByEndpointIdAsync(TenantScope scope, Guid endpointId, CancellationToken cancellationToken = default) =>
        QueryAsync(
            c => c.Set<EndpointAuth>()
                .Where(a => a.EndpointId == endpointId && c.Set<ApiEndpoint>().VisibleTo(scope).Any(e => e.Id == endpointId))
                .FirstOrDefaultAsync(cancellationToken),
            cancellationToken);

    /// <inheritdoc />
    Task<ApiSubscription?> ISubscriptionStore.GetByIdAsync(TenantScope scope, Guid id, CancellationToken cancellationToken) =>
        QueryAsync(c => c.Set<ApiSubscription>().VisibleTo(scope).FirstOrDefaultAsync(s => s.Id == id, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<ApiSubscription?> GetByEndpointIdAndNameAsync(TenantScope scope, Guid endpointId, string name, CancellationToken cancellationToken = default) =>
        QueryAsync(
            c => c.Set<ApiSubscription>().VisibleTo(scope).FirstOrDefaultAsync(s => s.EndpointId == endpointId && s.Name == name, cancellationToken),
            cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<ApiSubscription>> GetActiveByEndpointIdAsync(TenantScope scope, Guid endpointId, CancellationToken cancellationToken = default) =>
        ListAsync(
            c => c.Set<ApiSubscription>().VisibleTo(scope).Where(s => s.EndpointId == endpointId && s.IsActive).OrderBy(s => s.Name),
            cancellationToken);

    /// <inheritdoc />
    Task<ApiTrigger?> ITriggerStore.GetByIdAsync(TenantScope scope, Guid id, CancellationToken cancellationToken) =>
        QueryAsync(c => c.Set<ApiTrigger>().VisibleTo(scope).FirstOrDefaultAsync(t => t.Id == id, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<ApiTrigger>> GetActiveByEventNameAsync(TenantScope scope, string eventName, CancellationToken cancellationToken = default) =>
        ListAsync(
            c => c.Set<ApiTrigger>().VisibleTo(scope)
                .Where(t => t.EventName == eventName && t.IsActive)
                .OrderBy(t => t.ExecutionOrder).ThenBy(t => t.Name),
            cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<ApiTrigger>> GetBySubscriptionIdAsync(TenantScope scope, Guid subscriptionId, CancellationToken cancellationToken = default) =>
        ListAsync(
            c => c.Set<ApiTrigger>().VisibleTo(scope)
                .Where(t => t.SubscriptionId == subscriptionId)
                .OrderBy(t => t.ExecutionOrder).ThenBy(t => t.Name),
            cancellationToken);

    /// <inheritdoc />
    public async Task WriteAsync(ApiExecutionLog log, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(log);
        var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            context.Add(log);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<T?> QueryAsync<T>(Func<TContext, Task<T?>> query, CancellationToken cancellationToken)
        where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        var context = await CreateReadContextAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            return await query(context).ConfigureAwait(false);
        }
    }

    private async Task<IReadOnlyList<T>> ListAsync<T>(Func<TContext, IQueryable<T>> query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var context = await CreateReadContextAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            return await query(context).ToListAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<TContext> CreateReadContextAsync(CancellationToken cancellationToken)
    {
        var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        return context;
    }
}

/// <summary>Tenant filtering with the same rules as <see cref="TenantScope.CanSee"/>, translated to SQL.</summary>
internal static class TenantQueryExtensions
{
    public static IQueryable<T> VisibleTo<T>(this IQueryable<T> query, TenantScope scope)
        where T : class
    {
        var tenant = scope.TenantId;
        if (tenant is null)
        {
            return query.Where(e => EF.Property<string?>(e, "TenantId") == null);
        }

        return scope.IncludeShared
            ? query.Where(e => EF.Property<string?>(e, "TenantId") == tenant || EF.Property<string?>(e, "TenantId") == null)
            : query.Where(e => EF.Property<string?>(e, "TenantId") == tenant);
    }
}
