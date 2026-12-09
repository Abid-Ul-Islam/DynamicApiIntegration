using DynamicApiIntegration.Core.Abstractions;
using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.Auth;
using DynamicApiIntegration.Core.Caching;
using DynamicApiIntegration.Core.Hooks;
using DynamicApiIntegration.Core.Logging;
using DynamicApiIntegration.Core.Outbox;
using DynamicApiIntegration.Core.Tenancy;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace DynamicApiIntegration.Core.DependencyInjection;

/// <summary>Configures the library's pluggable parts. Returned by <c>AddDynamicApiIntegration()</c>.</summary>
public sealed class DynamicApiBuilder
{
    internal DynamicApiBuilder(IServiceCollection services) => Services = services;

    /// <summary>The service collection.</summary>
    public IServiceCollection Services { get; }

    /// <summary>
    /// Uses a store type for every store interface it implements (<see cref="IEndpointStore"/>,
    /// <see cref="IEndpointAuthStore"/>, <see cref="ISubscriptionStore"/>, <see cref="ITriggerStore"/>,
    /// <see cref="IExecutionLogStore"/>), replacing earlier registrations. Configuration reads go through the
    /// configuration cache when it is enabled.
    /// </summary>
    /// <typeparam name="TStore">The store type.</typeparam>
    /// <param name="lifetime">The store's lifetime; default scoped (for DbContext-based stores).</param>
    public DynamicApiBuilder UseStore<TStore>(ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where TStore : class
    {
        var type = typeof(TStore);
        var implements = new[] { typeof(IEndpointStore), typeof(IEndpointAuthStore), typeof(ISubscriptionStore), typeof(ITriggerStore), typeof(IExecutionLogStore) }
            .Where(i => i.IsAssignableFrom(type))
            .ToList();
        if (implements.Count == 0)
        {
            throw new ArgumentException($"{type.Name} implements none of the store interfaces.", nameof(TStore));
        }

        Services.TryAdd(new ServiceDescriptor(type, type, lifetime));
        void Map<TService>(Func<TService, DynamicApiConfigurationCache, TService> decorate)
            where TService : class
        {
            if (!implements.Contains(typeof(TService)))
            {
                return;
            }

            Services.Replace(new ServiceDescriptor(typeof(TService), sp =>
            {
                var inner = (TService)sp.GetRequiredService(type);
                return sp.GetRequiredService<DynamicApiIntegrationOptions>().EnableConfigurationCache
                    ? decorate(inner, sp.GetRequiredService<DynamicApiConfigurationCache>())
                    : inner;
            }, lifetime));
        }

        Map<IEndpointStore>((inner, cache) => new CachingEndpointStore(inner, cache));
        Map<IEndpointAuthStore>((inner, cache) => new CachingEndpointAuthStore(inner, cache));
        Map<ISubscriptionStore>((inner, cache) => new CachingSubscriptionStore(inner, cache));
        Map<ITriggerStore>((inner, cache) => new CachingTriggerStore(inner, cache));
        Map<IExecutionLogStore>((inner, _) => inner);
        return this;
    }

    /// <summary>Uses a secret resolver (for example Key Vault or AWS Secrets Manager) instead of the default <c>env:</c>/<c>config:</c> one.</summary>
    /// <typeparam name="TResolver">The resolver type.</typeparam>
    /// <param name="lifetime">Its lifetime; default singleton.</param>
    public DynamicApiBuilder UseSecretResolver<TResolver>(ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TResolver : class, ISecretResolver
    {
        Services.Replace(new ServiceDescriptor(typeof(ISecretResolver), typeof(TResolver), lifetime));
        return this;
    }

    /// <summary>
    /// Uses <see cref="DataProtectionSecretResolver"/>: credential columns hold Data Protection ciphertext bound to the
    /// owning tenant. Register Data Protection itself (<c>services.AddDataProtection()</c>) as well.
    /// </summary>
    public DynamicApiBuilder UseDataProtectionSecretResolver() => UseSecretResolver<DataProtectionSecretResolver>();

    /// <summary>Adds a dynamic token resolver; resolvers run in registration order (later ones win).</summary>
    /// <typeparam name="TResolver">The resolver type.</typeparam>
    /// <param name="lifetime">Its lifetime; default scoped.</param>
    public DynamicApiBuilder AddTokenResolver<TResolver>(ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where TResolver : class, ITokenResolver
    {
        Services.TryAddEnumerable(new ServiceDescriptor(typeof(ITokenResolver), typeof(TResolver), lifetime));
        return this;
    }

    /// <summary>Adds an outcome handler under a key.</summary>
    /// <typeparam name="THandler">The handler type.</typeparam>
    /// <param name="key">An outcome handler key, a subscription name, <c>Endpoint:Subscription</c>, or <c>*</c>.</param>
    /// <param name="order">The order among handlers under the same key.</param>
    /// <param name="lifetime">Its lifetime; default scoped (resolved from a fresh scope per dispatch).</param>
    public DynamicApiBuilder AddOutcomeHandler<THandler>(string key, int order = 0, ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where THandler : class, IApiOutcomeHandler
    {
        Services.AddApiOutcomeHandler<THandler>(key, order, lifetime);
        return this;
    }

    /// <summary>Adds a custom authentication handler (it replaces the built-in one for the same auth type).</summary>
    /// <typeparam name="THandler">The handler type.</typeparam>
    public DynamicApiBuilder AddAuthenticationHandler<THandler>()
        where THandler : class, IAuthenticationHandler
    {
        Services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuthenticationHandler, THandler>());
        return this;
    }

    /// <summary>Uses an ambient tenant accessor, for example one reading the current HTTP request.</summary>
    /// <typeparam name="TAccessor">The accessor type.</typeparam>
    /// <param name="lifetime">Its lifetime; default scoped.</param>
    public DynamicApiBuilder UseTenantAccessor<TAccessor>(ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where TAccessor : class, ITenantContextAccessor
    {
        Services.Replace(new ServiceDescriptor(typeof(ITenantContextAccessor), typeof(TAccessor), lifetime));
        return this;
    }

    /// <summary>
    /// Enables the transactional outbox: registers <see cref="IApiEventOutbox"/>, <see cref="IOutboxOperations"/>, the
    /// delivery worker and the cleanup worker. An <see cref="IOutboxStore"/> must be registered too, for example by the
    /// EF Core stores, which then check at start-up that the outbox tables are mapped. Calling it again has no effect.
    /// </summary>
    /// <param name="configure">Changes the outbox settings.</param>
    public DynamicApiBuilder AddDynamicApiOutbox(Action<OutboxOptions>? configure = null)
    {
        if (Services.Any(d => d.ServiceType == typeof(OutboxOptions)))
        {
            return this;
        }

        var options = new OutboxOptions();
        configure?.Invoke(options);
        Services.AddSingleton(options);
        Services.TryAddScoped<IApiEventOutbox>(sp => new ApiEventOutbox(
            sp.GetRequiredService<IOutboxStore>(),
            sp.GetService<DynamicApiIntegrationOptions>()?.Events,
            sp.GetService<ITenantContextAccessor>(),
            sp.GetService<TimeProvider>(),
            sp.GetService<IDataProtectionProvider>()));
        Services.TryAddScoped<IOutboxDeliveryPublisher>(sp => new EngineOutboxDeliveryPublisher(
            sp.GetRequiredService<IApiExecutionEngine>(), sp.GetService<IDataProtectionProvider>()));
        Services.TryAddScoped<IOutboxOperations>(sp => new OutboxOperations(
            sp.GetRequiredService<IOutboxStore>(), options, sp.GetService<TimeProvider>(), sp.GetService<ILogger<OutboxOperations>>()));
        Services.AddHostedService(sp => new OutboxDeliveryWorker(
            sp.GetRequiredService<IServiceScopeFactory>(), options, sp.GetService<TimeProvider>(), sp.GetService<ILogger<OutboxDeliveryWorker>>()));
        Services.AddHostedService(sp => new OutboxCleanupWorker(
            sp.GetRequiredService<IServiceScopeFactory>(), options, sp.GetService<TimeProvider>(), sp.GetService<ILogger<OutboxCleanupWorker>>()));
        return this;
    }

    /// <summary>Replaces the log sanitizer.</summary>
    /// <typeparam name="TSanitizer">The sanitizer type.</typeparam>
    public DynamicApiBuilder UseLogSanitizer<TSanitizer>()
        where TSanitizer : class, ILogSanitizer
    {
        Services.Replace(ServiceDescriptor.Singleton<ILogSanitizer, TSanitizer>());
        return this;
    }
}
