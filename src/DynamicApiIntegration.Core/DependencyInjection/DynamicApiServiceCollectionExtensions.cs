using DynamicApiIntegration.Core.Abstractions;
using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.Auth;
using DynamicApiIntegration.Core.Caching;
using DynamicApiIntegration.Core.Execution;
using DynamicApiIntegration.Core.Hooks;
using DynamicApiIntegration.Core.Logging;
using DynamicApiIntegration.Core.Resilience;
using DynamicApiIntegration.Core.Templating;
using DynamicApiIntegration.Core.Tenancy;
using DynamicApiIntegration.Core.Triggers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace DynamicApiIntegration.Core.DependencyInjection;

/// <summary>Registers the library.</summary>
public static class DynamicApiServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IApiExecutionEngine"/>, <see cref="IApiEventDispatcher"/> and their parts with secure
    /// defaults, and a hosted service that validates the settings at start-up. Stores must be added with
    /// <see cref="DynamicApiBuilder.UseStore{TStore}"/> (or the EF Core package).
    /// </summary>
    /// <param name="services">The services.</param>
    /// <param name="configure">Changes the settings.</param>
    public static DynamicApiBuilder AddDynamicApiIntegration(this IServiceCollection services, Action<DynamicApiIntegrationOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var existing = services.FirstOrDefault(d => d.ServiceType == typeof(DynamicApiIntegrationOptions))?.ImplementationInstance as DynamicApiIntegrationOptions;
        var options = existing ?? new DynamicApiIntegrationOptions();
        configure?.Invoke(options);
        if (existing is not null)
        {
            return new DynamicApiBuilder(services);
        }

        services.AddSingleton(options);
        services.TryAddSingleton(options.Execution);
        services.TryAddSingleton(options.OutboundSafety);
        services.TryAddSingleton(options.Authentication);
        services.TryAddSingleton(options.Resilience);
        services.TryAddSingleton(TimeProvider.System);

        services.TryAddSingleton(sp => new DynamicApiConfigurationCache(options.Cache, sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IDynamicApiConfigurationCache>(sp => sp.GetRequiredService<DynamicApiConfigurationCache>());

        services.TryAddSingleton(sp => new OutboundRequestPolicy(options.OutboundSafety));
        services.AddHttpClient(HttpClientFactoryOutboundClientProvider.ClientName)
            .ConfigureHttpClient(c => c.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(sp => OutboundHttpHandlerFactory.Create(sp.GetRequiredService<OutboundRequestPolicy>()))

            // The default factory loggers write request paths, which can hold sensitive tokens the log sanitizer redacts.
            .RemoveAllLoggers();
        services.TryAddSingleton<IOutboundHttpClientProvider, HttpClientFactoryOutboundClientProvider>();
        services.TryAddSingleton(sp => new HttpAttemptSender(sp.GetRequiredService<OutboundRequestPolicy>(), sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton(sp => new EndpointResilienceRegistry(options.Resilience, sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton(sp => new ResilientRequestExecutor(
            sp.GetRequiredService<HttpAttemptSender>(), sp.GetRequiredService<EndpointResilienceRegistry>(), options.Resilience, sp.GetRequiredService<TimeProvider>()));

        services.TryAddSingleton<ITemplateEngine, TokenTemplateEngine>();
        services.TryAddSingleton<ILogSanitizer>(_ => new DefaultLogSanitizer(options.LogSanitizer));
        services.TryAddSingleton<ISecretResolver>(sp => new DefaultSecretResolver(sp.GetService<IConfiguration>()));
        services.TryAddSingleton<IAuthHandlerFactory>(sp => new AuthHandlerFactory(sp.GetServices<IAuthenticationHandler>()));
        services.TryAddScoped(sp => new CredentialResolver(sp.GetService<ISecretResolver>(), options.Authentication));
        services.TryAddScoped<IHeaderCollectionBuilder>(sp => new HeaderCollectionBuilder(
            sp.GetRequiredService<ITemplateEngine>(), sp.GetRequiredService<CredentialResolver>(), options.Authentication, sp.GetService<ILogger<HeaderCollectionBuilder>>()));
        services.TryAddScoped(sp => new CompositeTokenResolver(sp.GetServices<ITokenResolver>()));

        services.TryAddSingleton<IApiOutcomeDispatcher>(sp => new ApiOutcomeDispatcher(
            sp.GetRequiredService<IServiceScopeFactory>(), sp.GetServices<OutcomeHandlerRegistration>(), options.Hooks, sp.GetRequiredService<TimeProvider>(), sp.GetService<ILogger<ApiOutcomeDispatcher>>()));
        services.TryAddSingleton<ITriggerConditionEvaluator>(_ => new JsonPathTriggerConditionEvaluator(options.ConditionLimits));

        services.TryAddScoped<IApiExecutionEngine>(sp => new ApiExecutionEngine(new ApiExecutionEngineDependencies
        {
            Endpoints = sp.GetRequiredService<IEndpointStore>(),
            Auth = sp.GetRequiredService<IEndpointAuthStore>(),
            Subscriptions = sp.GetRequiredService<ISubscriptionStore>(),
            Logs = sp.GetRequiredService<IExecutionLogStore>(),
            Templates = sp.GetRequiredService<ITemplateEngine>(),
            TokenResolver = sp.GetRequiredService<CompositeTokenResolver>(),
            Credentials = sp.GetRequiredService<CredentialResolver>(),
            AuthHandlers = sp.GetRequiredService<IAuthHandlerFactory>(),
            Headers = sp.GetRequiredService<IHeaderCollectionBuilder>(),
            OutboundPolicy = sp.GetRequiredService<OutboundRequestPolicy>(),
            Executor = sp.GetRequiredService<ResilientRequestExecutor>(),
            Clients = sp.GetRequiredService<IOutboundHttpClientProvider>(),
            Sanitizer = sp.GetRequiredService<ILogSanitizer>(),
            Options = options.Execution,
            OutcomeDispatcher = sp.GetRequiredService<IApiOutcomeDispatcher>(),
            TenantAccessor = sp.GetService<ITenantContextAccessor>(),
            TimeProvider = sp.GetRequiredService<TimeProvider>(),
            Logger = sp.GetService<ILogger<ApiExecutionEngine>>(),
        }));
        services.TryAddScoped<IApiEventDispatcher>(sp => new ApiEventDispatcher(
            sp.GetRequiredService<ITriggerStore>(),
            sp.GetRequiredService<ISubscriptionStore>(),
            sp.GetRequiredService<IApiExecutionEngine>(),
            sp.GetRequiredService<ITriggerConditionEvaluator>(),
            options.Events,
            options.Execution.Validation,
            sp.GetService<ITenantContextAccessor>(),
            sp.GetService<ILogger<ApiEventDispatcher>>()));

        services.AddHostedService<DynamicApiStartupValidator>();
        return new DynamicApiBuilder(services);
    }
}
