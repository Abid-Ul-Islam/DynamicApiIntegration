using System.Collections.Concurrent;
using DynamicApiIntegration.Core.Abstractions;
using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.Caching;
using DynamicApiIntegration.Core.DependencyInjection;
using DynamicApiIntegration.Core.Hooks;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Templating;
using DynamicApiIntegration.Core.Tests.Hooks;
using DynamicApiIntegration.Core.Triggers;
using DynamicApiIntegration.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace DynamicApiIntegration.Core.Tests.DependencyInjection;

public sealed class HostingTests
{
    private static HostApplicationBuilder Builder(CapturingLoggerProvider? logs = null, Dictionary<string, string?>? config = null)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = "Test" });
        builder.Configuration.AddInMemoryCollection(config ?? new Dictionary<string, string?> { ["Partner:Token"] = "tok-from-config" });
        builder.Logging.ClearProviders();
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
            builder.Logging.SetMinimumLevel(LogLevel.Trace);
        }

        return builder;
    }

    private static (ApiEndpoint Endpoint, ApiSubscription Subscription) Seed(InMemoryIntegrationStore store, string baseUrl, ExecutionMode? mode = null)
    {
        var endpoint = StoreContractTests.Endpoint("Partner");
        endpoint.BaseUrl = baseUrl;
        endpoint.ExecutionMode = mode ?? ExecutionMode.Live;
        store.Save(endpoint);
        store.Save(new EndpointAuth { Id = Guid.NewGuid(), EndpointId = endpoint.Id, AuthType = AuthType.Bearer, BearerToken = "config:Partner:Token", ResolveSecretsViaResolver = true });
        var subscription = StoreContractTests.Subscription(endpoint, "CreateOrder");
        subscription.RelativePath = "orders/{{OrderId}}";
        subscription.PayloadTemplate = """{"id":{{OrderId}}}""";
        store.Save(subscription);
        return (endpoint, subscription);
    }

    [Fact]
    public async Task Sample_host_starts_and_runs_a_shadow_call_end_to_end()
    {
        var store = new InMemoryIntegrationStore();
        Seed(store, "https://partner.example.com/v1", ExecutionMode.Shadow);
        var builder = Builder();
        builder.Services.AddSingleton(store);
        builder.Services.AddDynamicApiIntegration().UseStore<InMemoryIntegrationStore>(ServiceLifetime.Singleton);

        using var host = builder.Build();
        await host.StartAsync();
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var engine = scope.ServiceProvider.GetRequiredService<IApiExecutionEngine>();
            var result = await engine.ExecuteAsync(new ExecutionRequest { EndpointName = "Partner", SubscriptionName = "CreateOrder", Tokens = new Dictionary<string, object?> { ["OrderId"] = 7 } });

            Assert.True(result.IsSuccess, result.ErrorMessage);
            Assert.Equal(ExecutionMode.Shadow, result.Mode);
        }

        var log = Assert.Single(store.Logs);
        Assert.Equal("https://partner.example.com/v1/orders/7", log.ResolvedUrl);
        Assert.DoesNotContain("tok-from-config", log.RequestHeadersJson, StringComparison.Ordinal);
        await host.StopAsync();
    }

    [Fact]
    public async Task Live_call_uses_the_factory_client_with_the_safe_handler_and_no_url_logging()
    {
        using var server = WireMockServer.Start();
        server.Given(Request.Create().WithPath("/v1/orders/ssn-123-45-6789")).RespondWith(Response.Create().WithStatusCode(302).WithHeader("Location", server.Url + "/elsewhere"));
        server.Given(Request.Create().WithPath("/elsewhere")).RespondWith(Response.Create().WithStatusCode(200));
        var store = new InMemoryIntegrationStore();
        var (_, subscription) = Seed(store, server.Url + "/v1");
        subscription.QueryTemplate = "api_key=leaky-value";
        subscription.SuccessStatusCodes = "200,302";
        store.Save(subscription);
        var logs = new CapturingLoggerProvider();
        var builder = Builder(logs);
        builder.Services.AddSingleton(store);
        builder.Services.AddDynamicApiIntegration(o =>
        {
            o.OutboundSafety.InsecureHttpHosts.Add("localhost");
            o.OutboundSafety.AllowedInternalRanges.Add("127.0.0.0/8");
            o.OutboundSafety.AllowedInternalRanges.Add("::1/128");
        }).UseStore<InMemoryIntegrationStore>(ServiceLifetime.Singleton);

        using var host = builder.Build();
        await host.StartAsync();
        await using var scope = host.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<IApiExecutionEngine>().ExecuteAsync(new ExecutionRequest
        {
            EndpointName = "Partner",
            SubscriptionName = "CreateOrder",
            Tokens = new Dictionary<string, object?> { ["OrderId"] = "ssn-123-45-6789" },
            SensitiveTokens = ["OrderId"],
        });

        Assert.True(result.StatusCode == 302, result.ErrorMessage);
        Assert.Single(server.LogEntries);
        Assert.Equal("Bearer tok-from-config", server.LogEntries.Single().RequestMessage!.Headers!["Authorization"].Single());
        Assert.DoesNotContain(logs.Messages, m => m.Contains("leaky-value", StringComparison.Ordinal) || m.Contains("6789", StringComparison.Ordinal));
        Assert.IsType<HttpClientFactoryOutboundClientProvider>(scope.ServiceProvider.GetRequiredService<global::DynamicApiIntegration.Core.Execution.IOutboundHttpClientProvider>());
    }

    [Fact]
    public async Task Missing_store_fails_start_naming_the_fix()
    {
        var builder = Builder();
        builder.Services.AddDynamicApiIntegration();
        using var host = builder.Build();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());

        Assert.Contains("No IEndpointStore is registered", ex.Message, StringComparison.Ordinal);
        Assert.Contains("UseStore", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_settings_fail_start_naming_each_setting()
    {
        var builder = Builder();
        builder.Services.AddDynamicApiIntegration(o =>
        {
            o.Hooks.HandlerTimeout = TimeSpan.Zero;
            o.Events.MaxDegreeOfParallelism = 0;
            o.OutboundSafety.AllowedInternalRanges.Add("not-a-range");
        }).UseStore<InMemoryIntegrationStore>();
        using var host = builder.Build();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());

        Assert.Contains("Hooks.HandlerTimeout", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Events.MaxDegreeOfParallelism", ex.Message, StringComparison.Ordinal);
        Assert.Contains("OutboundSafety.AllowedInternalRanges", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Outbox_lease_shorter_than_an_execution_or_invalid_outbox_settings_fail_start()
    {
        var builder = Builder();
        builder.Services.AddDynamicApiIntegration(o => o.Resilience.MaxExecutionBudget = TimeSpan.FromMinutes(5))
            .UseStore<InMemoryIntegrationStore>()
            .AddDynamicApiOutbox(o =>
            {
                o.LeaseDuration = TimeSpan.FromMinutes(2);
                o.PollingInterval = TimeSpan.Zero;
            });
        using var host = builder.Build();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());

        Assert.Contains("Outbox.LeaseDuration", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Outbox.PollingInterval must be positive", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Relaxed_security_settings_log_startup_warnings()
    {
        var logs = new CapturingLoggerProvider();
        var builder = Builder(logs);
        builder.Services.AddDynamicApiIntegration(o =>
        {
            o.Authentication.AllowPlainTextCredentials = true;
            o.OutboundSafety.AllowInsecureHttp = true;
            o.Authentication.AllowAuthHeaderOverride = true;
            o.Execution.AllowRuntimeModeOverride = true;
        }).UseStore<InMemoryIntegrationStore>();
        using var host = builder.Build();

        await host.StartAsync();

        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("plain", StringComparison.OrdinalIgnoreCase) && e.Message.Contains("credential", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("AllowInsecureHttp", StringComparison.Ordinal));
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("AllowAuthHeaderOverride", StringComparison.Ordinal));
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("AllowRuntimeModeOverride", StringComparison.Ordinal));
        await host.StopAsync();
    }

    [Fact]
    public void Stores_are_cached_unless_disabled_and_registration_is_idempotent()
    {
        var services = new ServiceCollection();
        services.AddDynamicApiIntegration().UseStore<InMemoryIntegrationStore>();
        services.AddDynamicApiIntegration(o => o.Cache.TimeToLive = TimeSpan.FromSeconds(5));
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var scope = provider.CreateScope();

        Assert.IsType<CachingEndpointStore>(scope.ServiceProvider.GetRequiredService<IEndpointStore>());
        Assert.IsType<CachingTriggerStore>(scope.ServiceProvider.GetRequiredService<ITriggerStore>());
        Assert.IsType<InMemoryIntegrationStore>(scope.ServiceProvider.GetRequiredService<IExecutionLogStore>());
        Assert.Single(services, d => d.ServiceType == typeof(IHostedService));
        Assert.Equal(TimeSpan.FromSeconds(5), provider.GetRequiredService<DynamicApiIntegrationOptions>().Cache.TimeToLive);

        var uncached = new ServiceCollection();
        uncached.AddDynamicApiIntegration(o => o.EnableConfigurationCache = false).UseStore<InMemoryIntegrationStore>();
        using var p2 = uncached.BuildServiceProvider();
        using var s2 = p2.CreateScope();
        Assert.IsType<InMemoryIntegrationStore>(s2.ServiceProvider.GetRequiredService<IEndpointStore>());
    }

    [Fact]
    public async Task Events_handlers_and_token_resolvers_are_wired()
    {
        var store = new InMemoryIntegrationStore();
        var (_, subscription) = Seed(store, "https://partner.example.com/v1", ExecutionMode.Shadow);
        subscription.ExecuteOutcomeHooksInShadowMode = true;
        subscription.QueryTemplate = "region={{Region}}";
        store.Save(subscription);
        var trigger = StoreContractTests.Trigger(subscription, "Order.Created", "t");
        trigger.TokenMappingsJson = """{"OrderId":"order.id"}""";
        store.Save(trigger);
        var services = new ServiceCollection();
        services.AddSingleton(store);
        services.AddSingleton<HookRecorder>();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Partner:Token"] = "t" }).Build());
        services.AddDynamicApiIntegration()
            .UseStore<InMemoryIntegrationStore>(ServiceLifetime.Singleton)
            .AddTokenResolver<RegionResolver>()
            .AddOutcomeHandler<BothHandler>("CreateOrder");
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();

        var result = await scope.ServiceProvider.GetRequiredService<IApiEventDispatcher>().PublishAsync(new EventPublishRequest { EventName = "order.created", Payload = """{"order":{"id":5}}""" });

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors.Select(e => e.Message).Concat(result.Executions.Select(e => e.Result.ErrorMessage ?? "ok"))));
        Assert.Equal(["both:success"], provider.GetRequiredService<HookRecorder>().Calls);
        Assert.EndsWith("/v1/orders/5?region=eu", Assert.Single(store.Logs).ResolvedUrl, StringComparison.Ordinal);
    }

    private sealed class RegionResolver : ITokenResolver
    {
        public Task<IReadOnlyCollection<ResolvedToken>> ResolveAsync(TokenEvaluationContext context, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<ResolvedToken>>([new ResolvedToken("Region", "eu")]);
    }
}

internal sealed record CapturedLog(string Category, LogLevel Level, string Message);

internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    public ConcurrentQueue<CapturedLog> Entries { get; } = new();

    public IEnumerable<string> Messages => Entries.Select(e => e.Message);

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose()
    {
    }

    private sealed class Logger(CapturingLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            owner.Entries.Enqueue(new CapturedLog(category, logLevel, formatter(state, exception) + " " + exception));
    }
}
