using DynamicApiIntegration.Core.Hooks;
using DynamicApiIntegration.Core.Models;
using Microsoft.Extensions.DependencyInjection;

namespace DynamicApiIntegration.Core.Tests.Hooks;

internal sealed class HookRecorder
{
    private readonly List<string> _calls = [];

    public List<ApiOutcomeContext> Contexts { get; } = [];

    public List<string> Calls
    {
        get
        {
            lock (_calls)
            {
                return [.. _calls];
            }
        }
    }

    public void Record(string call, ApiOutcomeContext context)
    {
        lock (_calls)
        {
            _calls.Add(call);
            Contexts.Add(context);
        }
    }
}

internal sealed class ScopedProbe : IDisposable
{
    public Guid Id { get; } = Guid.NewGuid();

    public bool Disposed { get; private set; }

    public void Dispose() => Disposed = true;
}

internal sealed class SuccessOnlyHandler(HookRecorder recorder) : IApiOutcomeHandler
{
    public ValueTask OnSuccessAsync(ApiSuccessContext context, CancellationToken cancellationToken)
    {
        recorder.Record("success-only:success", context);
        return ValueTask.CompletedTask;
    }
}

internal sealed class BothHandler(HookRecorder recorder) : IApiOutcomeHandler
{
    public ValueTask OnSuccessAsync(ApiSuccessContext context, CancellationToken cancellationToken)
    {
        recorder.Record("both:success", context);
        return ValueTask.CompletedTask;
    }

    public ValueTask OnFailureAsync(ApiFailureContext context, CancellationToken cancellationToken)
    {
        recorder.Record("both:failure", context);
        return ValueTask.CompletedTask;
    }
}

internal sealed class SecondHandler(HookRecorder recorder) : IApiOutcomeHandler
{
    public ValueTask OnSuccessAsync(ApiSuccessContext context, CancellationToken cancellationToken)
    {
        recorder.Record("second:success", context);
        return ValueTask.CompletedTask;
    }
}

internal sealed class ThrowingHandler : IApiOutcomeHandler
{
    public ValueTask OnSuccessAsync(ApiSuccessContext context, CancellationToken cancellationToken) => throw new InvalidOperationException("handler broke");
}

internal sealed class ScopedHandler(HookRecorder recorder, ScopedProbe probe) : IApiOutcomeHandler
{
    public ValueTask OnSuccessAsync(ApiSuccessContext context, CancellationToken cancellationToken)
    {
        recorder.Record("scoped:" + probe.Id, context);
        return ValueTask.CompletedTask;
    }
}

internal sealed class ScopedHandler2(HookRecorder recorder, ScopedProbe probe) : IApiOutcomeHandler
{
    public ValueTask OnSuccessAsync(ApiSuccessContext context, CancellationToken cancellationToken)
    {
        recorder.Record("scoped:" + probe.Id, context);
        return ValueTask.CompletedTask;
    }
}

internal sealed class SlowHandler : IApiOutcomeHandler
{
    private static volatile bool s_sawCancellation;

    public static bool SawCancellation
    {
        get => s_sawCancellation;
        set => s_sawCancellation = value;
    }

    public async ValueTask OnSuccessAsync(ApiSuccessContext context, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            SawCancellation = true;
            throw;
        }
    }
}

internal sealed class StubbornHandler : IApiOutcomeHandler
{
    public ValueTask OnSuccessAsync(ApiSuccessContext context, CancellationToken cancellationToken) => new(Task.Delay(TimeSpan.FromSeconds(30), CancellationToken.None));
}

internal static class HookHost
{
    public static (ApiOutcomeDispatcher Dispatcher, HookRecorder Recorder, ServiceProvider Provider) Create(Action<IServiceCollection> register, OutcomeHookOptions? options = null)
    {
        var services = new ServiceCollection();
        var recorder = new HookRecorder();
        services.AddSingleton(recorder);
        services.AddScoped<ScopedProbe>();
        register(services);
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var dispatcher = new ApiOutcomeDispatcher(
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetServices<OutcomeHandlerRegistration>(),
            options);
        return (dispatcher, recorder, provider);
    }

    public static ApiEndpoint Endpoint(string name) => new() { Id = Guid.NewGuid(), Name = name, BaseUrl = "https://x.test" };

    public static ApiSubscription Subscription(ApiEndpoint endpoint, string name, string? key = null) =>
        new() { Id = Guid.NewGuid(), EndpointId = endpoint.Id, Name = name, OutcomeHandlerKey = key };

    public static ApiSuccessContext Success(ApiEndpoint endpoint, ApiSubscription subscription) =>
        new() { Endpoint = endpoint, Subscription = subscription, CorrelationId = "c1" };

    public static ApiFailureContext Failure(ApiEndpoint endpoint, ApiSubscription subscription) =>
        new() { Endpoint = endpoint, Subscription = subscription, CorrelationId = "c1", ErrorCategory = ErrorCategory.HttpError };
}
