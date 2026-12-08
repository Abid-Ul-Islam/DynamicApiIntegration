using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DynamicApiIntegration.Core.Hooks;

/// <summary>A handler registered under a key.</summary>
/// <param name="Key">The key (matched case-insensitively): an outcome handler key, a subscription name, <c>Endpoint:Subscription</c>, or <c>*</c>.</param>
/// <param name="HandlerType">The handler type, resolved from a fresh scope per dispatch.</param>
/// <param name="Order">Handlers under one key run by ascending order, then registration order.</param>
public sealed record OutcomeHandlerRegistration(string Key, Type HandlerType, int Order = 0);

/// <summary>Outcome hook settings.</summary>
public sealed class OutcomeHookOptions
{
    /// <summary>The time limit for each handler call. Default 30 s.</summary>
    public TimeSpan HandlerTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Whether handlers registered under <c>*</c> run when no other key matches. Default false.</summary>
    public bool EnableFallbackHandlers { get; set; }
}

/// <summary>Registers outcome handlers.</summary>
public static class OutcomeHandlerServiceCollectionExtensions
{
    /// <summary>Registers a handler under a key.</summary>
    /// <typeparam name="THandler">The handler type.</typeparam>
    /// <param name="services">The services.</param>
    /// <param name="key">The key.</param>
    /// <param name="order">The order among handlers under the same key.</param>
    /// <param name="lifetime">The handler's lifetime. Default scoped.</param>
    public static IServiceCollection AddApiOutcomeHandler<THandler>(this IServiceCollection services, string key, int order = 0, ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where THandler : class, IApiOutcomeHandler
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        services.TryAdd(new ServiceDescriptor(typeof(THandler), typeof(THandler), lifetime));
        services.AddSingleton(new OutcomeHandlerRegistration(key, typeof(THandler), order));
        return services;
    }
}
