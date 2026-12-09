using DynamicApiIntegration.Core.Hooks;
using Microsoft.Extensions.DependencyInjection;

namespace DynamicApiIntegration.Core.Tests.Hooks;

public class ApiOutcomeDispatcherTests
{
    [Fact]
    public async Task Success_only_handler_ignores_failures()
    {
        var (dispatcher, recorder, provider) = HookHost.Create(s => s.AddApiOutcomeHandler<SuccessOnlyHandler>("Charge"));
        using var _ = provider;
        var endpoint = HookHost.Endpoint("Stripe");
        var subscription = HookHost.Subscription(endpoint, "Charge");

        var errors = await dispatcher.DispatchAsync(HookHost.Failure(endpoint, subscription), default);

        Assert.Empty(errors);
        Assert.Empty(recorder.Calls);
    }

    [Fact]
    public async Task Explicit_key_shared_by_two_subscriptions()
    {
        var (dispatcher, recorder, provider) = HookHost.Create(s => s.AddApiOutcomeHandler<BothHandler>("PaymentSettled"));
        using var _ = provider;
        var endpoint = HookHost.Endpoint("Stripe");

        await dispatcher.DispatchAsync(HookHost.Success(endpoint, HookHost.Subscription(endpoint, "Charge", "paymentsettled")), default);
        await dispatcher.DispatchAsync(HookHost.Success(endpoint, HookHost.Subscription(endpoint, "Refund", "PaymentSettled")), default);

        Assert.Equal(["both:success", "both:success"], recorder.Calls);
    }

    [Fact]
    public async Task Composite_key_disambiguates()
    {
        var (dispatcher, recorder, provider) = HookHost.Create(s => s.AddApiOutcomeHandler<BothHandler>("B:Sync"));
        using var _ = provider;
        var a = HookHost.Endpoint("A");
        var b = HookHost.Endpoint("B");

        await dispatcher.DispatchAsync(HookHost.Success(a, HookHost.Subscription(a, "Sync")), default);
        Assert.Empty(recorder.Calls);

        await dispatcher.DispatchAsync(HookHost.Success(b, HookHost.Subscription(b, "Sync")), default);
        Assert.Equal(["both:success"], recorder.Calls);
    }

    [Fact]
    public void Key_rules_in_order_first_match_wins()
    {
        var (dispatcher, _, provider) = HookHost.Create(s => s
            .AddApiOutcomeHandler<BothHandler>("Sync")
            .AddApiOutcomeHandler<SecondHandler>("A:Sync")
            .AddApiOutcomeHandler<SuccessOnlyHandler>("*"));
        using var _ = provider;
        var a = HookHost.Endpoint("A");

        Assert.Equal([typeof(BothHandler)], dispatcher.Resolve(a, HookHost.Subscription(a, "Sync")).Select(r => r.HandlerType));
        Assert.Equal([typeof(BothHandler)], dispatcher.Resolve(a, HookHost.Subscription(a, "Sync", key: "Unregistered")).Select(r => r.HandlerType));
        Assert.Empty(dispatcher.Resolve(a, HookHost.Subscription(a, "Other")));
    }

    [Fact]
    public void Fallback_only_when_enabled()
    {
        var (dispatcher, _, provider) = HookHost.Create(s => s.AddApiOutcomeHandler<BothHandler>("*"), new OutcomeHookOptions { EnableFallbackHandlers = true });
        using var _ = provider;
        var a = HookHost.Endpoint("A");
        Assert.Single(dispatcher.Resolve(a, HookHost.Subscription(a, "Anything")));
    }

    [Fact]
    public async Task No_handler_completes_normally()
    {
        var (dispatcher, recorder, provider) = HookHost.Create(_ => { });
        using var _ = provider;
        var a = HookHost.Endpoint("A");
        Assert.Empty(await dispatcher.DispatchAsync(HookHost.Success(a, HookHost.Subscription(a, "S")), default));
        Assert.Empty(recorder.Calls);
    }

    [Fact]
    public async Task Handlers_run_by_order_then_registration()
    {
        var (dispatcher, recorder, provider) = HookHost.Create(s => s
            .AddApiOutcomeHandler<SecondHandler>("K", order: 2)
            .AddApiOutcomeHandler<BothHandler>("K", order: 1)
            .AddApiOutcomeHandler<SuccessOnlyHandler>("K", order: 2));
        using var _ = provider;
        var a = HookHost.Endpoint("A");

        await dispatcher.DispatchAsync(HookHost.Success(a, HookHost.Subscription(a, "S", "K")), default);

        Assert.Equal(["both:success", "second:success", "success-only:success"], recorder.Calls);
    }

    [Fact]
    public async Task Throwing_handler_is_isolated()
    {
        var (dispatcher, recorder, provider) = HookHost.Create(s => s
            .AddApiOutcomeHandler<ThrowingHandler>("K", order: 1)
            .AddApiOutcomeHandler<SecondHandler>("K", order: 2));
        using var _ = provider;
        var a = HookHost.Endpoint("A");

        var errors = await dispatcher.DispatchAsync(HookHost.Success(a, HookHost.Subscription(a, "S", "K")), default);

        Assert.Equal(["second:success"], recorder.Calls);
        var error = Assert.Single(errors);
        Assert.Equal(nameof(ThrowingHandler), error.Handler);
        Assert.Equal("success", error.Callback);
        Assert.Equal(nameof(InvalidOperationException), error.ExceptionType);
        Assert.Equal("handler broke", error.Message);
    }

    [Fact]
    public async Task Fresh_scope_per_dispatch_disposed_afterwards()
    {
        var (dispatcher, recorder, provider) = HookHost.Create(s => s
            .AddApiOutcomeHandler<ScopedHandler>("K", order: 1)
            .AddApiOutcomeHandler<ScopedHandler2>("K", order: 2));
        using var _ = provider;
        var a = HookHost.Endpoint("A");
        var context = HookHost.Success(a, HookHost.Subscription(a, "S", "K"));

        await dispatcher.DispatchAsync(context, default);
        await dispatcher.DispatchAsync(context, default);

        var probes = recorder.Calls;
        Assert.Equal(4, probes.Count);
        Assert.Equal(probes[0], probes[1]);
        Assert.Equal(probes[2], probes[3]);
        Assert.NotEqual(probes[0], probes[2]);
    }

    [Fact]
    public async Task Scoped_dependency_is_disposed_after_the_dispatch()
    {
        ScopedProbe? seen = null;
        var services = new ServiceCollection();
        services.AddScoped<ScopedProbe>();
        services.AddScoped(sp => new CapturingHandler(sp.GetRequiredService<ScopedProbe>(), p => seen = p));
        services.AddSingleton(new OutcomeHandlerRegistration("K", typeof(CapturingHandler)));
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var dispatcher = new ApiOutcomeDispatcher(provider.GetRequiredService<IServiceScopeFactory>(), provider.GetServices<OutcomeHandlerRegistration>());
        var a = HookHost.Endpoint("A");

        await dispatcher.DispatchAsync(HookHost.Success(a, HookHost.Subscription(a, "S", "K")), default);

        Assert.NotNull(seen);
        Assert.True(seen!.Disposed);
    }

    [Fact]
    public async Task Slow_handler_is_cancelled_and_recorded()
    {
        var (dispatcher, recorder, provider) = HookHost.Create(
            s => s.AddApiOutcomeHandler<SlowHandler>("K", order: 1).AddApiOutcomeHandler<SecondHandler>("K", order: 2),
            new OutcomeHookOptions { HandlerTimeout = TimeSpan.FromMilliseconds(100) });
        using var _ = provider;
        var a = HookHost.Endpoint("A");
        SlowHandler.SawCancellation = false;

        var errors = await dispatcher.DispatchAsync(HookHost.Success(a, HookHost.Subscription(a, "S", "K")), default);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!SlowHandler.SawCancellation && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(SlowHandler.SawCancellation);
        Assert.Equal(nameof(TimeoutException), Assert.Single(errors).ExceptionType);
        Assert.Equal(["second:success"], recorder.Calls);
    }

    [Fact]
    public async Task Handler_ignoring_its_token_is_still_bounded()
    {
        var (dispatcher, _, provider) = HookHost.Create(s => s.AddApiOutcomeHandler<StubbornHandler>("K"), new OutcomeHookOptions { HandlerTimeout = TimeSpan.FromMilliseconds(100) });
        using var _ = provider;
        var a = HookHost.Endpoint("A");

        var started = DateTime.UtcNow;
        var errors = await dispatcher.DispatchAsync(HookHost.Success(a, HookHost.Subscription(a, "S", "K")), default);

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10));
        Assert.Equal(nameof(TimeoutException), Assert.Single(errors).ExceptionType);
    }

    private sealed class CapturingHandler(ScopedProbe probe, Action<ScopedProbe> capture) : IApiOutcomeHandler
    {
        public ValueTask OnSuccessAsync(ApiSuccessContext context, CancellationToken cancellationToken)
        {
            capture(probe);
            Assert.False(probe.Disposed);
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task Caller_cancellation_records_the_handlers_that_did_not_run()
    {
        using var caller = new CancellationTokenSource();
        var (dispatcher, recorder, provider) = HookHost.Create(s => s
            .AddSingleton(caller)
            .AddApiOutcomeHandler<CancellingHandler>("K", order: 1)
            .AddApiOutcomeHandler<SecondHandler>("K", order: 2));
        using var _ = provider;
        var a = HookHost.Endpoint("A");

        var errors = await dispatcher.DispatchAsync(HookHost.Success(a, HookHost.Subscription(a, "S", "K")), caller.Token);

        // The second handler never ran; it is recorded rather than skipped silently.
        Assert.Equal(["cancelling:success"], recorder.Calls);
        var error = Assert.Single(errors, e => e.Handler == nameof(SecondHandler));
        Assert.Equal(nameof(OperationCanceledException), error.ExceptionType);
        Assert.Contains("cancelled before this handler ran", error.Message, StringComparison.Ordinal);
    }

    private sealed class CancellingHandler(HookRecorder recorder, CancellationTokenSource caller) : IApiOutcomeHandler
    {
        public async ValueTask OnSuccessAsync(ApiSuccessContext context, CancellationToken cancellationToken)
        {
            recorder.Record("cancelling:success", context);
            await caller.CancelAsync().ConfigureAwait(false);
        }
    }
}
