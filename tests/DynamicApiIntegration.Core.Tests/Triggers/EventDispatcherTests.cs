using DynamicApiIntegration.Core.Abstractions;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Tests.Engine;
using DynamicApiIntegration.Core.Triggers;
using DynamicApiIntegration.Core.Validation;
using DynamicApiIntegration.Testing;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;

namespace DynamicApiIntegration.Core.Tests.Triggers;

public sealed class EventDispatcherTests
{
    private const string Payload = """{"order":{"id":42,"total":150,"status":"paid"}}""";

    private static ApiEventDispatcher Dispatcher(EngineHarness h, EventDispatchOptions? options = null) =>
        new(h.Store, h.Store, h.Engine, options: options, validation: h.Options.Validation);

    private static ApiTrigger AddTrigger(EngineHarness h, ApiSubscription subscription, string name, int order = 0, string? condition = null, string? mappings = """{"OrderId":"order.id"}""", string eventName = "Order.Created", string? tenant = null, bool parallel = false)
    {
        var trigger = StoreContractTests.Trigger(subscription, eventName, name, order, tenant: tenant);
        trigger.ConditionExpressionJson = condition;
        trigger.TokenMappingsJson = mappings;
        trigger.RunInParallel = parallel;
        h.Store.Save(trigger);
        return trigger;
    }

    private static Task<TriggerDispatchResult> Publish(ApiEventDispatcher d, string name = "Order.Created", string? payload = Payload, string? tenant = null) =>
        d.PublishAsync(new EventPublishRequest { EventName = name, Payload = payload, TenantId = tenant });

    [Fact]
    public async Task Two_triggers_match_and_log_their_trigger()
    {
        using var h = new EngineHarness();
        var endpoint = h.AddEndpoint();
        var t1 = AddTrigger(h, h.AddSubscription(endpoint, "A"), "t1");
        var t2 = AddTrigger(h, h.AddSubscription(endpoint, "B"), "t2", order: 1);

        var result = await Publish(Dispatcher(h));

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Matched.Count);
        Assert.Equal([t1.Id, t2.Id], result.Executions.Select(e => e.TriggerId));
        Assert.Equal(2, h.Sent.Count);
        Assert.All(h.Sent, e => Assert.Equal("/v1/orders/42", e.RequestMessage!.Path));
        var logs = h.Store.Logs.OrderBy(l => l.SubscriptionName).ToList();
        Assert.Equal([t1.Id, t2.Id], logs.Select(l => l.TriggerId));
        Assert.All(logs, l => Assert.Equal("Order.Created", l.TriggerEventName));
        Assert.All(logs, l => Assert.Equal(result.CorrelationId, l.CorrelationId));
    }

    [Fact]
    public async Task No_triggers_is_an_empty_success()
    {
        using var h = new EngineHarness();
        var result = await Publish(Dispatcher(h), "Nothing.Happened");

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Matched);
        Assert.Empty(result.Executions);
        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task Event_name_is_case_insensitive()
    {
        using var h = new EngineHarness();
        AddTrigger(h, h.AddSubscription(h.AddEndpoint()), "t1");

        var result = await Publish(Dispatcher(h), "  order.created ");

        Assert.Single(result.Executions);
        Assert.Equal("order.created", Assert.Single(h.Store.Logs).TriggerEventName);
    }

    [Fact]
    public async Task Condition_not_met_and_missing_field()
    {
        using var h = new EngineHarness();
        var endpoint = h.AddEndpoint();
        AddTrigger(h, h.AddSubscription(endpoint, "Big"), "big", condition: """{"path":"order.total","op":"gt","value":200}""");
        AddTrigger(h, h.AddSubscription(endpoint, "Coupon"), "coupon", condition: """{"path":"order.coupon","op":"eq","value":"X"}""");
        AddTrigger(h, h.AddSubscription(endpoint, "NoCoupon"), "no-coupon", condition: """{"and":[{"path":"order.coupon","op":"exists","value":false},{"path":"order.status","op":"in","value":["paid","shipped"]}]}""");

        var result = await Publish(Dispatcher(h));

        Assert.True(result.IsSuccess);
        Assert.Equal(
            [("big", TriggerSkipReason.ConditionNotMet), ("coupon", TriggerSkipReason.ConditionNotMet)],
            result.Skipped.Select(s => (s.Name, s.Reason)));
        Assert.Equal("no-coupon", Assert.Single(result.Executions).Name);
    }

    [Fact]
    public async Task Malformed_or_oversized_condition_is_isolated()
    {
        using var h = new EngineHarness();
        var endpoint = h.AddEndpoint();
        AddTrigger(h, h.AddSubscription(endpoint, "A"), "a");
        var bad = AddTrigger(h, h.AddSubscription(endpoint, "B"), "b", condition: """{"path":"order.total","op":"bogus","value":1}""");
        var deep = string.Concat(Enumerable.Repeat("""{"and":[""", 40)) + """{"path":"x","op":"exists"}""" + new string(']', 40).Replace("]", "]}", StringComparison.Ordinal);
        var tooDeep = AddTrigger(h, h.AddSubscription(endpoint, "C"), "c", condition: deep);
        var notJson = AddTrigger(h, h.AddSubscription(endpoint, "D"), "d", condition: "{not json");
        AddTrigger(h, h.AddSubscription(endpoint, "E"), "e");

        var result = await Publish(Dispatcher(h));

        Assert.False(result.IsSuccess);
        Assert.Equal([bad.Id, tooDeep.Id, notJson.Id], result.Errors.Select(e => e.TriggerId!.Value));
        Assert.All(result.Errors, e => Assert.Equal(ErrorCategory.TriggerEvaluation, e.Category));
        Assert.Equal(["a", "e"], result.Executions.Select(e => e.Name));
        Assert.Equal(2, h.Sent.Count);
    }

    [Fact]
    public async Task Invalid_mapping_is_a_trigger_error()
    {
        using var h = new EngineHarness();
        AddTrigger(h, h.AddSubscription(h.AddEndpoint()), "t", mappings: """["order.id"]""");

        var result = await Publish(Dispatcher(h));

        Assert.Equal(ErrorCategory.TriggerEvaluation, Assert.Single(result.Errors).Category);
        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task Mapped_tokens_rank_below_caller_tokens_and_cannot_override_tenant()
    {
        using var h = new EngineHarness();
        AddTrigger(h, h.AddSubscription(h.AddEndpoint(tenant: "acme"), configure: s => s.QueryTemplate = "t={{TenantId}}&s={{Status}}"), "t",
            mappings: """{"OrderId":"order.id","Status":"order.status","TenantId":"order.status"}""");

        var result = await Dispatcher(h).PublishAsync(new EventPublishRequest
        {
            EventName = "Order.Created",
            Payload = Payload,
            TenantId = "acme",
            Tokens = new Dictionary<string, object?> { ["Status"] = "from-caller" },
        });

        Assert.True(result.IsSuccess);
        var sent = Assert.Single(h.Sent).RequestMessage!;
        Assert.Equal("/v1/orders/42", sent.Path);
        Assert.Equal("acme", sent.Query!["t"].Single());
        Assert.Equal("from-caller", sent.Query!["s"].Single());
    }

    [Fact]
    public async Task Missing_mapped_field_fails_token_resolution_for_that_trigger_only()
    {
        using var h = new EngineHarness();
        var endpoint = h.AddEndpoint();
        AddTrigger(h, h.AddSubscription(endpoint, "A"), "a", mappings: """{"OrderId":"order.missing"}""");
        AddTrigger(h, h.AddSubscription(endpoint, "B"), "b");

        var result = await Publish(Dispatcher(h));

        Assert.Equal(ErrorCategory.TokenResolution, result.Executions[0].Result.ErrorCategory);
        Assert.True(result.Executions[1].Result.IsSuccess);
    }

    [Fact]
    public async Task Order_respected()
    {
        using var h = new EngineHarness();
        var endpoint = h.AddEndpoint();
        AddTrigger(h, h.AddSubscription(endpoint, "Two"), "two", order: 2);
        AddTrigger(h, h.AddSubscription(endpoint, "Zero"), "zero", order: 0);
        AddTrigger(h, h.AddSubscription(endpoint, "One"), "one", order: 1);

        var result = await Publish(Dispatcher(h));

        Assert.Equal(["zero", "one", "two"], result.Matched.Select(m => m.Name));
        Assert.Equal(["zero", "one", "two"], result.Executions.Select(e => e.Name));
        Assert.Equal(["Zero", "One", "Two"], h.Store.Logs.Select(l => l.SubscriptionName));
    }

    [Fact]
    public async Task First_execution_fails_second_still_runs()
    {
        using var h = new EngineHarness();
        h.Server.ResetMappings();
        h.Server.Given(Request.Create().WithPath("/v1/fail/42")).RespondWith(Response.Create().WithStatusCode(500));
        h.Server.Given(Request.Create().WithPath("/v1/orders/42")).RespondWith(Response.Create().WithStatusCode(200));
        var endpoint = h.AddEndpoint();
        AddTrigger(h, h.AddSubscription(endpoint, "Fail", s => { s.RelativePath = "fail/{{OrderId}}"; s.MaxRetryCount = 0; }), "fail", order: 0);
        AddTrigger(h, h.AddSubscription(endpoint, "Ok"), "ok", order: 1);

        var result = await Publish(Dispatcher(h));

        Assert.False(result.IsSuccess);
        Assert.Equal(500, result.Executions[0].Result.StatusCode);
        Assert.True(result.Executions[1].Result.IsSuccess);
        Assert.Equal(2, h.Sent.Count);
    }

    [Fact]
    public async Task Inactive_target_is_skipped()
    {
        using var h = new EngineHarness();
        AddTrigger(h, h.AddSubscription(h.AddEndpoint(), configure: s => s.IsActive = false), "t");

        var result = await Publish(Dispatcher(h));

        Assert.Equal(TriggerSkipReason.SubscriptionInactive, Assert.Single(result.Skipped).Reason);
        Assert.Empty(result.Executions);
        Assert.Empty(h.Sent);
        Assert.Empty(h.Store.Logs);
    }

    [Fact]
    public async Task Target_mode_is_respected()
    {
        using var h = new EngineHarness();
        AddTrigger(h, h.AddSubscription(h.AddEndpoint(), configure: s => s.ExecutionMode = ExecutionMode.Shadow), "t");

        var result = await Publish(Dispatcher(h));

        Assert.Equal(ExecutionMode.Shadow, Assert.Single(result.Executions).Result.Mode);
        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task Oversized_payload_runs_nothing()
    {
        using var h = new EngineHarness();
        AddTrigger(h, h.AddSubscription(h.AddEndpoint()), "t");
        var payload = "{\"blob\":\"" + new string('x', 5 * 1024 * 1024) + "\"}";

        var result = await Publish(Dispatcher(h), payload: payload);

        var error = Assert.Single(result.Errors);
        Assert.Null(error.TriggerId);
        Assert.Equal(ErrorCategory.TriggerEvaluation, error.Category);
        Assert.Contains("limit", error.Message, StringComparison.Ordinal);
        Assert.Empty(result.Matched);
        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task Invalid_payload_json_runs_nothing()
    {
        using var h = new EngineHarness();
        AddTrigger(h, h.AddSubscription(h.AddEndpoint()), "t");

        var result = await Publish(Dispatcher(h), payload: "{oops");

        Assert.Equal(ErrorCategory.TriggerEvaluation, Assert.Single(result.Errors).Category);
        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task Event_does_not_cross_tenants()
    {
        using var h = new EngineHarness();
        AddTrigger(h, h.AddSubscription(h.AddEndpoint("AcmeApi", tenant: "acme")), "acme");
        AddTrigger(h, h.AddSubscription(h.AddEndpoint("GlobexApi", tenant: "globex")), "globex");
        var d = Dispatcher(h);

        var acme = await Publish(d, tenant: "acme");
        var none = await Publish(d);

        Assert.Equal("acme", Assert.Single(acme.Executions).Name);
        Assert.Empty(none.Matched);
        Assert.Equal("acme", Assert.Single(h.Store.Logs).TenantId);
    }

    [Fact]
    public async Task Shared_trigger_runs_for_every_tenant_with_tenant_token()
    {
        using var h = new EngineHarness(x => x.Options.Validation.EnableSharedConfiguration = true);
        AddTrigger(h, h.AddSubscription(h.AddEndpoint("Analytics"), configure: s => s.QueryTemplate = "t={{TenantId}}"), "shared");
        var d = Dispatcher(h);

        await Publish(d, tenant: "acme");
        await Publish(d, tenant: "globex");

        Assert.Equal(["acme", "globex"], h.Sent.Select(e => e.RequestMessage!.Query!["t"].Single()));
    }

    [Fact]
    public async Task Trigger_pointing_at_another_tenants_subscription_never_runs()
    {
        using var h = new EngineHarness(x => x.Options.Validation.EnableSharedConfiguration = true);
        var globexSubscription = h.AddSubscription(h.AddEndpoint("GlobexApi", tenant: "globex"));
        var acmeSubscription = h.AddSubscription(h.AddEndpoint("AcmeApi", tenant: "acme"), "AcmeSub");
        AddTrigger(h, globexSubscription, "cross", tenant: "acme");
        h.Store.Save(new ApiTrigger
        {
            Id = Guid.NewGuid(),
            TenantId = null,
            SubscriptionId = acmeSubscription.Id,
            EventName = "Order.Created",
            Name = "shared-to-tenant",
            IsActive = true,
        });

        var result = await Publish(Dispatcher(h), tenant: "acme");

        Assert.Equal(TriggerSkipReason.SubscriptionNotFound, Assert.Single(result.Skipped, s => s.Name == "cross").Reason);
        Assert.All(result.Errors, e => Assert.Equal(ErrorCategory.Configuration, e.Category));
        Assert.Contains("TenantId", Assert.Single(result.Errors).Message, StringComparison.Ordinal);
        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task Parallel_group_is_bounded_and_sequential_groups_are_not_parallel()
    {
        var engine = new ConcurrencyProbeEngine();
        var store = new InMemoryIntegrationStore();
        var endpoint = StoreContractTests.Endpoint("E");
        store.Save(endpoint);
        for (var i = 0; i < 6; i++)
        {
            var s = StoreContractTests.Subscription(endpoint, "P" + i);
            store.Save(s);
            engine.Prefixes[s.Id] = "P";
            var t = StoreContractTests.Trigger(s, "Evt", "p" + i, order: 0);
            t.RunInParallel = true;
            store.Save(t);
        }

        for (var i = 0; i < 3; i++)
        {
            var s = StoreContractTests.Subscription(endpoint, "S" + i);
            store.Save(s);
            engine.Prefixes[s.Id] = "S";
            store.Save(StoreContractTests.Trigger(s, "Evt", "s" + i, order: 1));
        }

        var d = new ApiEventDispatcher(store, store, engine, options: new EventDispatchOptions { MaxDegreeOfParallelism = 2 });
        var result = await d.PublishAsync(new EventPublishRequest { EventName = "Evt" });

        Assert.Equal(9, result.Executions.Count);
        Assert.Equal(2, engine.MaxConcurrentFor("P"));
        Assert.Equal(1, engine.MaxConcurrentFor("S"));
        Assert.Equal(["p0", "p1", "p2", "p3", "p4", "p5", "s0", "s1", "s2"], result.Executions.Select(e => e.Name));
    }

    [Fact]
    public async Task Recursive_cascade_stops_at_the_depth_limit()
    {
        var store = new InMemoryIntegrationStore();
        var endpoint = StoreContractTests.Endpoint("E");
        store.Save(endpoint);
        var subscription = StoreContractTests.Subscription(endpoint, "A");
        store.Save(subscription);
        store.Save(StoreContractTests.Trigger(subscription, "Loop", "loop"));
        var engine = new RepublishingEngine();
        var d = new ApiEventDispatcher(store, store, engine);
        engine.Dispatcher = d;

        var result = await d.PublishAsync(new EventPublishRequest { EventName = "Loop" });

        Assert.True(Assert.Single(result.Executions).Result.IsSuccess);
        Assert.Equal([0, 1, 2, 3, 4, 5], engine.Depths);
        var refused = Assert.Single(engine.Nested, n => n.Errors.Count > 0);
        Assert.Equal(6, refused.CascadeDepth);
        Assert.Equal(ErrorCategory.TriggerEvaluation, Assert.Single(refused.Errors).Category);
        Assert.Contains("Cascade depth", refused.Errors[0].Message, StringComparison.Ordinal);
        Assert.Null(EventCascade.CurrentDepth);
    }

    [Fact]
    public async Task Explicit_cascade_depth_over_limit_is_refused()
    {
        using var h = new EngineHarness();
        AddTrigger(h, h.AddSubscription(h.AddEndpoint()), "t");

        var result = await Dispatcher(h).PublishAsync(new EventPublishRequest { EventName = "Order.Created", Payload = Payload, CascadeDepth = 6 });

        Assert.Equal(ErrorCategory.TriggerEvaluation, Assert.Single(result.Errors).Category);
        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task Engine_exception_is_isolated()
    {
        var store = new InMemoryIntegrationStore();
        var endpoint = StoreContractTests.Endpoint("E");
        store.Save(endpoint);
        foreach (var name in new[] { "Boom", "Fine" })
        {
            var s = StoreContractTests.Subscription(endpoint, name);
            store.Save(s);
            store.Save(StoreContractTests.Trigger(s, "Evt", name.ToLowerInvariant(), order: name == "Boom" ? 0 : 1));
        }

        var d = new ApiEventDispatcher(store, store, new ThrowingForEngine(store, "Boom"));
        var result = await d.PublishAsync(new EventPublishRequest { EventName = "Evt" });

        Assert.Equal(ErrorCategory.UnhandledException, Assert.Single(result.Errors).Category);
        Assert.Equal("fine", Assert.Single(result.Executions).Name);
    }

    [Fact]
    public async Task Caller_cancellation_propagates()
    {
        using var h = new EngineHarness();
        AddTrigger(h, h.AddSubscription(h.AddEndpoint()), "t");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Dispatcher(h).PublishAsync(new EventPublishRequest { EventName = "Order.Created", Payload = Payload }, cts.Token));
        Assert.Empty(h.Sent);
    }

    private sealed class ConcurrencyProbeEngine : IApiExecutionEngine
    {
        private readonly Dictionary<string, (int Current, int Max)> _counts = [];

        public int MaxConcurrentFor(string prefix)
        {
            lock (_counts)
            {
                return _counts.TryGetValue(prefix, out var c) ? c.Max : 0;
            }
        }

        public async Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken = default)
        {
            var prefix = Prefixes.GetValueOrDefault(request.SubscriptionId!.Value, "?");
            lock (_counts)
            {
                var c = _counts.GetValueOrDefault(prefix);
                c.Current++;
                c.Max = Math.Max(c.Max, c.Current);
                _counts[prefix] = c;
            }

            await Task.Delay(50, cancellationToken);
            lock (_counts)
            {
                var c = _counts[prefix];
                c.Current--;
                _counts[prefix] = c;
            }

            return new ExecutionResult { IsSuccess = true, CorrelationId = request.CorrelationId ?? string.Empty };
        }

        public Dictionary<Guid, string> Prefixes { get; } = [];
    }

    private sealed class RepublishingEngine : IApiExecutionEngine
    {
        public ApiEventDispatcher? Dispatcher { get; set; }

        public List<int> Depths { get; } = [];

        public List<TriggerDispatchResult> Nested { get; } = [];

        public async Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken = default)
        {
            Depths.Add(EventCascade.CurrentDepth!.Value);

            // What an outcome handler does: publish again from inside the execution.
            Nested.Add(await Dispatcher!.PublishAsync(new EventPublishRequest { EventName = "Loop" }, cancellationToken));
            return new ExecutionResult { IsSuccess = true, CorrelationId = request.CorrelationId ?? string.Empty };
        }
    }

    private sealed class ThrowingForEngine(InMemoryIntegrationStore store, string subscriptionName) : IApiExecutionEngine
    {
        public async Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken = default)
        {
            var subscription = await ((global::DynamicApiIntegration.Core.Abstractions.Stores.ISubscriptionStore)store).GetByIdAsync(global::DynamicApiIntegration.Core.Tenancy.TenantScope.Shared, request.SubscriptionId!.Value, cancellationToken);
            if (subscription!.Name == subscriptionName)
            {
                throw new InvalidOperationException("engine bug");
            }

            return new ExecutionResult { IsSuccess = true, CorrelationId = request.CorrelationId ?? string.Empty };
        }
    }

    [Fact]
    public async Task Ambient_tenant_is_used_when_the_publish_names_none()
    {
        using var h = new EngineHarness();
        AddTrigger(h, h.AddSubscription(h.AddEndpoint("AcmeApi", tenant: "acme")), "acme");
        AddTrigger(h, h.AddSubscription(h.AddEndpoint("GlobexApi", tenant: "globex")), "globex");
        var d = new ApiEventDispatcher(h.Store, h.Store, h.Engine, validation: h.Options.Validation, tenantAccessor: new AmbientTenant("acme"));

        var result = await Publish(d);

        Assert.Equal("acme", Assert.Single(result.Executions).Name);
        Assert.Equal("acme", Assert.Single(h.Store.Logs).TenantId);
    }

    private sealed class AmbientTenant(string tenant) : DynamicApiIntegration.Core.Tenancy.ITenantContextAccessor
    {
        public string? TenantId => tenant;
    }
}
