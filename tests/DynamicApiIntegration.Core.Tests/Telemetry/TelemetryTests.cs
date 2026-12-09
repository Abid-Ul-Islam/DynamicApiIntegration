using System.Diagnostics;
using DynamicApiIntegration.Core.Execution;
using DynamicApiIntegration.Core.Hooks;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Resilience;
using DynamicApiIntegration.Core.Tests.Engine;
using DynamicApiIntegration.Core.Tests.Hooks;
using DynamicApiIntegration.Core.Triggers;
using DynamicApiIntegration.Testing;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using T = DynamicApiIntegration.Core.Telemetry.DynamicApiTelemetry;

namespace DynamicApiIntegration.Core.Tests.Telemetry;

public sealed class TelemetryTests
{
    private static readonly HashSet<string> AllowedMetricTags =
    [
        T.Tags.Endpoint, T.Tags.Subscription, T.Tags.Event, T.Tags.Mode, T.Tags.StatusClass, T.Tags.ErrorType,
        T.Tags.SkipReason, T.Tags.CircuitState, T.Tags.Callback,
    ];

    private static string Unique(string prefix) => prefix + Guid.NewGuid().ToString("N")[..12];

    [Fact]
    public async Task Span_hierarchy_for_an_event_with_one_retry()
    {
        using var telemetry = new TelemetryCollector();
        var (hooks, _, provider) = HookHost.Create(s => s.AddApiOutcomeHandler<BothHandler>("Sync"));
        using var _ = provider;
        using var h = new EngineHarness(x => x.Dispatcher = hooks);
        h.Server.ResetMappings();
        h.Server.Given(Request.Create().UsingGet()).InScenario("retry").WillSetStateTo("second").RespondWith(Response.Create().WithStatusCode(503));
        h.Server.Given(Request.Create().UsingGet()).InScenario("retry").WhenStateIs("second").RespondWith(Response.Create().WithStatusCode(200));
        var endpointName = Unique("Span");
        var subscription = h.AddSubscription(h.AddEndpoint(endpointName), "Sync", s =>
        {
            s.HttpMethod = HttpMethodType.Get;
            s.PayloadTemplate = null;
            s.QueryTemplate = "secret={{OrderId}}";
            s.MaxRetryCount = 1;
            s.RetryDelayMilliseconds = 1;
        });
        var trigger = StoreContractTests.Trigger(subscription, "Order.Synced", "t");
        trigger.TokenMappingsJson = """{"OrderId":"order.id"}""";
        h.Store.Save(trigger);
        var dispatcher = new ApiEventDispatcher(h.Store, h.Store, h.Engine);

        ActivityTraceId trace;
        TriggerDispatchResult result;
        using (var root = TelemetryCollector.TestSource.StartActivity("test-root"))
        {
            trace = root!.TraceId;
            result = await dispatcher.PublishAsync(new EventPublishRequest { EventName = "Order.Synced", Payload = """{"order":{"id":987654}}""" });
        }

        Assert.True(result.IsSuccess);
        var spans = telemetry.InTrace(trace);
        var rootSpan = Assert.Single(spans, s => s.OperationName == "test-root");
        var dispatch = Assert.Single(spans, s => s.OperationName == "dynamic_api.dispatch");
        var execute = Assert.Single(spans, s => s.OperationName == "dynamic_api.execute");
        var attempts = spans.Where(s => s.OperationName == "dynamic_api.attempt").OrderBy(s => s.StartTimeUtc).ToList();
        var hookSpan = Assert.Single(spans, s => s.OperationName == "dynamic_api.hooks");

        Assert.Equal(rootSpan.SpanId, dispatch.ParentSpanId);
        Assert.Equal(dispatch.SpanId, execute.ParentSpanId);
        Assert.Equal(2, attempts.Count);
        Assert.All(attempts, a => Assert.Equal(execute.SpanId, a.ParentSpanId));
        Assert.Equal(execute.SpanId, hookSpan.ParentSpanId);

        Assert.Equal("Order.Synced", dispatch.GetTagItem(T.Tags.Event));
        Assert.Equal(endpointName, execute.GetTagItem(T.Tags.Endpoint));
        Assert.Equal("Sync", execute.GetTagItem(T.Tags.Subscription));
        Assert.Equal("Live", execute.GetTagItem(T.Tags.Mode));
        Assert.Equal(200, execute.GetTagItem(T.Tags.StatusCode));
        Assert.Equal(503, attempts[0].GetTagItem(T.Tags.StatusCode));
        Assert.Equal("HttpError", attempts[0].GetTagItem(T.Tags.ErrorType));
        Assert.Equal(ActivityStatusCode.Error, attempts[0].Status);
        Assert.Equal(200, attempts[1].GetTagItem(T.Tags.StatusCode));

        var log = Assert.Single(h.Store.Logs);
        Assert.Equal(trace.ToString(), log.TraceId);
        Assert.Equal(execute.SpanId.ToString(), log.SpanId);

        var ours = spans.Where(s => s.Source.Name == T.ActivitySourceName).ToList();
        foreach (var value in ours.SelectMany(s => s.TagObjects).Select(t => t.Value?.ToString() ?? string.Empty))
        {
            Assert.DoesNotContain("?", value, StringComparison.Ordinal);
            Assert.DoesNotContain("987654", value, StringComparison.Ordinal);
            Assert.DoesNotContain("tok-123", value, StringComparison.Ordinal);
            Assert.DoesNotContain("://", value, StringComparison.Ordinal);
            Assert.NotEqual(result.CorrelationId, value);
        }
    }

    [Fact]
    public async Task Metrics_use_only_bounded_tags_and_count_off_as_skipped()
    {
        using var telemetry = new TelemetryCollector();
        using var h = new EngineHarness();
        var endpointName = Unique("Metrics");
        var endpoint = h.AddEndpoint(endpointName);
        h.AddSubscription(endpoint, "Live", s => s.QueryTemplate = "k={{OrderId}}");
        h.AddSubscription(endpoint, "Dark", s => s.ExecutionMode = ExecutionMode.Off);
        h.AddSubscription(endpoint, "Broken", s => s.RetryOnStatusCodes = "nope");

        var live = await h.Execute(endpointName, "Live", tenant: null);
        await h.Execute(endpointName, "Dark");
        await h.Execute(endpointName, "Broken");

        var ours = telemetry.Tagged(T.Tags.Endpoint, endpointName);
        Assert.Contains(ours, m => m.Instrument == "dynamic_api.executions.skipped" && Equals(m.Tags[T.Tags.Mode], "Off") && Equals(m.Tags[T.Tags.Subscription], "Dark"));
        Assert.Contains(ours, m => m.Instrument == "dynamic_api.executions" && Equals(m.Tags[T.Tags.Subscription], "Live") && Equals(m.Tags[T.Tags.StatusClass], "2xx"));
        Assert.Contains(ours, m => m.Instrument == "dynamic_api.execution.duration" && Equals(m.Tags[T.Tags.Subscription], "Live"));
        Assert.Contains(ours, m => m.Instrument == "dynamic_api.attempts" && Equals(m.Tags[T.Tags.Subscription], "Live"));
        Assert.Contains(ours, m => m.Instrument == "dynamic_api.failures" && Equals(m.Tags[T.Tags.ErrorType], "Configuration"));
        Assert.DoesNotContain(ours, m => m.Instrument == "dynamic_api.executions.skipped" && Equals(m.Tags[T.Tags.Subscription], "Live"));

        Assert.All(ours, m => Assert.Subset(AllowedMetricTags, m.Tags.Keys.ToHashSet()));
        Assert.All(ours, m => Assert.DoesNotContain(live.CorrelationId, m.Tags.Values));
    }

    [Fact]
    public async Task Tenant_metric_tag_only_when_opted_in()
    {
        using var telemetry = new TelemetryCollector();
        var withoutName = Unique("NoTenant");
        var withName = Unique("WithTenant");

        using (var h = new EngineHarness())
        {
            h.AddSubscription(h.AddEndpoint(withoutName, tenant: "acme"));
            await h.Execute(withoutName, tenant: "acme");
        }

        using (var h = new EngineHarness(x => x.Options.IncludeTenantInMetrics = true))
        {
            h.AddSubscription(h.AddEndpoint(withName, tenant: "acme"));
            await h.Execute(withName, tenant: "acme");
        }

        Assert.All(telemetry.Tagged(T.Tags.Endpoint, withoutName), m => Assert.False(m.Tags.ContainsKey(T.Tags.Tenant)));
        Assert.Contains(telemetry.Tagged(T.Tags.Endpoint, withName), m => m.Instrument == "dynamic_api.executions" && Equals(m.Tags[T.Tags.Tenant], "acme"));
        var span = Assert.Single(telemetry.Activities, a => a.OperationName == "dynamic_api.execute" && Equals(a.GetTagItem(T.Tags.Endpoint), withoutName));
        Assert.Equal("acme", span.GetTagItem(T.Tags.Tenant));
    }

    [Fact]
    public async Task Trigger_match_and_skip_counts()
    {
        using var telemetry = new TelemetryCollector();
        using var h = new EngineHarness();
        var eventName = Unique("Evt.");
        var endpoint = h.AddEndpoint(Unique("Trig"));
        foreach (var (name, condition) in new[] { ("a", (string?)null), ("b", """{"path":"x","op":"exists"}"""), ("c", """{"path":"y","op":"exists"}""") })
        {
            var t = StoreContractTests.Trigger(h.AddSubscription(endpoint, name), eventName, name);
            t.ConditionExpressionJson = condition;
            t.TokenMappingsJson = """{"OrderId":"id"}""";
            h.Store.Save(t);
        }

        await new ApiEventDispatcher(h.Store, h.Store, h.Engine).PublishAsync(new EventPublishRequest { EventName = eventName, Payload = """{"id":1}""" });

        var ours = telemetry.Tagged(T.Tags.Event, eventName);
        Assert.Equal(3, ours.Where(m => m.Instrument == "dynamic_api.trigger.matches").Sum(m => m.Value));
        var skip = Assert.Single(ours, m => m.Instrument == "dynamic_api.trigger.skips");
        Assert.Equal(2, skip.Value);
        Assert.Equal("ConditionNotMet", skip.Tags[T.Tags.SkipReason]);
    }

    [Fact]
    public async Task Hook_and_log_write_failures_are_counted()
    {
        using var telemetry = new TelemetryCollector();
        var (hooks, _, provider) = HookHost.Create(s => s.AddApiOutcomeHandler<ThrowingHandler>("CreateOrder"));
        using var _ = provider;
        using var h = new EngineHarness(x =>
        {
            x.Dispatcher = hooks;
            x.LogStore = new FailingLogStore();
        });
        var endpointName = Unique("Fail");
        h.AddSubscription(h.AddEndpoint(endpointName));

        await h.Execute(endpointName);

        var ours = telemetry.Tagged(T.Tags.Endpoint, endpointName);
        Assert.Contains(ours, m => m.Instrument == "dynamic_api.hook.errors" && Equals(m.Tags[T.Tags.Callback], "success"));
        Assert.Contains(ours, m => m.Instrument == "dynamic_api.hook.duration");
        Assert.Contains(ours, m => m.Instrument == "dynamic_api.log.write_failures");
    }

    [Fact]
    public async Task Circuit_state_changes_are_counted()
    {
        using var telemetry = new TelemetryCollector();
        var registry = new EndpointResilienceRegistry(new ResilienceOptions
        {
            CircuitBreaker = { Enabled = true, MinimumThroughput = 2, FailureRatio = 0.5 },
        });
        var endpointName = Unique("Circuit");
        var pipeline = registry.Get(Guid.NewGuid(), null, endpointName);

        for (var i = 0; i < 2; i++)
        {
            await pipeline.ExecuteAsync(static _ => ValueTask.FromResult(new AttemptOutcome { StatusCode = 500 }));
        }

        var change = Assert.Single(telemetry.Tagged(T.Tags.Endpoint, endpointName), m => m.Instrument == "dynamic_api.circuit.state_changes");
        Assert.Equal("Open", change.Tags[T.Tags.CircuitState]);
    }

    private sealed class FailingLogStore : Abstractions.Stores.IExecutionLogStore
    {
        public Task WriteAsync(ApiExecutionLog log, CancellationToken cancellationToken = default) => throw new InvalidOperationException("down");
    }

    [Fact]
    public async Task Unknown_endpoint_name_is_not_a_metric_tag()
    {
        using var telemetry = new TelemetryCollector();
        using var h = new EngineHarness();
        h.AddSubscription(h.AddEndpoint(Unique("Known")));
        var unknown = Unique("Unknown");

        var result = await h.Execute(unknown, "CreateOrder");

        Assert.Equal(ErrorCategory.Configuration, result.ErrorCategory);
        Assert.Empty(telemetry.Tagged(T.Tags.Endpoint, unknown));
        Assert.DoesNotContain(telemetry.Measurements, m => m.Tags.Values.Any(v => Equals(v, unknown)));
    }
}
