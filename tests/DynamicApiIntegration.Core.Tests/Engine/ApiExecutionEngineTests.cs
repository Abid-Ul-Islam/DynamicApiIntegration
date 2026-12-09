using System.Text.Json;
using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Templating;
using DynamicApiIntegration.Core.Tenancy;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;

namespace DynamicApiIntegration.Core.Tests.Engine;

public sealed class ApiExecutionEngineTests
{
    [Fact]
    public async Task Live_call()
    {
        using var h = new EngineHarness();
        h.AddSubscription(h.AddEndpoint());

        var result = await h.Execute();

        Assert.True(result.IsSuccess);
        Assert.Equal(ExecutionMode.Live, result.Mode);
        Assert.Equal(200, result.StatusCode);
        Assert.Equal("""{"ok":true}""", result.ResponseBody);
        Assert.Equal(1, result.AttemptCount);
        var sent = Assert.Single(h.Sent).RequestMessage!;
        Assert.Equal("/v1/orders/42", sent.Path);
        Assert.Equal("Bearer tok-123", sent.Headers!["Authorization"].Single());
        Assert.Equal("""{"id":42,"card":{"cardNumber":"4111111111111111"}}""", sent.Body);

        var log = Assert.Single(h.Store.Logs);
        Assert.Equal(result.ExecutionLogId, log.Id);
        Assert.Equal(200, log.ResponseStatusCode);
        Assert.Equal(ExecutionMode.Live, log.ExecutionMode);
        Assert.Equal("POST", log.HttpMethod);
        Assert.True(log.IsSuccess);
        Assert.Contains("[REDACTED]", log.RequestHeadersJson, StringComparison.Ordinal);
        Assert.DoesNotContain("tok-123", log.RequestHeadersJson, StringComparison.Ordinal);
        Assert.Equal("""{"id":42,"card":{"cardNumber":"[REDACTED]"}}""", log.RequestBody);
        Assert.Equal("""{"ok":true}""", log.ResponseBody);
        Assert.Equal(result.CorrelationId, log.CorrelationId);
        Assert.Matches("^[0-9a-f]{32}$", result.CorrelationId);
        Assert.StartsWith("e19700101", log.ConfigurationVersion, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Shadow_renders_and_logs_but_sends_nothing()
    {
        using var h = new EngineHarness();
        h.AddSubscription(h.AddEndpoint(), configure: s => s.ExecutionMode = ExecutionMode.Shadow);

        var result = await h.Execute();

        Assert.True(result.IsSuccess);
        Assert.Equal(ExecutionMode.Shadow, result.Mode);
        Assert.Equal(0, result.AttemptCount);
        Assert.Null(result.StatusCode);
        Assert.Empty(h.Sent);
        var log = Assert.Single(h.Store.Logs);
        Assert.Equal(ExecutionMode.Shadow, log.ExecutionMode);
        Assert.Equal(0, log.AttemptCount);
        Assert.True(log.IsSuccess);
        Assert.Null(log.ResponseStatusCode);
        Assert.Null(log.ResponseBody);
        Assert.Null(log.ResponseHeadersJson);
        Assert.EndsWith("/v1/orders/42", log.ResolvedUrl, StringComparison.Ordinal);
        Assert.Contains("Authorization", log.RequestHeadersJson, StringComparison.Ordinal);
        Assert.DoesNotContain("tok-123", log.RequestHeadersJson, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", log.RequestBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Shadow_surfaces_render_errors()
    {
        using var h = new EngineHarness();
        h.AddSubscription(h.AddEndpoint(), configure: s => s.ExecutionMode = ExecutionMode.Shadow);

        var result = await h.Execute(tokens: t => t.Remove("OrderId"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCategory.TokenResolution, result.ErrorCategory);
        Assert.Equal(ExecutionMode.Shadow, Assert.Single(h.Store.Logs).ExecutionMode);
        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task Off_is_silent()
    {
        using var h = new EngineHarness();
        h.AddSubscription(h.AddEndpoint(), configure: s => s.ExecutionMode = ExecutionMode.Off);

        var result = await h.Execute(tokens: t => t.Remove("OrderId"));

        Assert.True(result.IsSuccess);
        Assert.Equal(ExecutionMode.Off, result.Mode);
        Assert.Equal(0, result.AttemptCount);
        Assert.Empty(h.Sent);
        Assert.Empty(h.Store.Logs);
        Assert.Empty(h.Secrets.Calls);
    }

    [Fact]
    public async Task Staging_capped_at_shadow_and_override_cannot_escape_cap()
    {
        using var h = new EngineHarness(x =>
        {
            x.Options.MaxAllowedExecutionMode = ExecutionMode.Shadow;
            x.Options.AllowRuntimeModeOverride = true;
        });
        h.AddSubscription(h.AddEndpoint(), configure: s => s.ExecutionMode = ExecutionMode.Live);

        var capped = await h.Execute();
        var overridden = await h.Engine.ExecuteAsync(new ExecutionRequest
        {
            EndpointName = "Partner",
            SubscriptionName = "CreateOrder",
            ModeOverride = ExecutionMode.Live,
            Tokens = new Dictionary<string, object?> { ["OrderId"] = 1 },
        });

        Assert.Equal(ExecutionMode.Shadow, capped.Mode);
        Assert.Equal(ExecutionMode.Shadow, overridden.Mode);
        Assert.Empty(h.Sent);
        Assert.All(h.Store.Logs, l => Assert.Equal(ExecutionMode.Shadow, l.ExecutionMode));
    }

    [Fact]
    public async Task Live_failure_logged_with_attempts()
    {
        using var h = new EngineHarness();
        h.Server.ResetMappings();
        h.Server.Given(Request.Create().UsingGet()).RespondWith(Response.Create().WithStatusCode(502).WithBody("bad gateway"));
        h.AddSubscription(h.AddEndpoint(), configure: s =>
        {
            s.HttpMethod = HttpMethodType.Get;
            s.PayloadTemplate = null;
            s.MaxRetryCount = 2;
            s.RetryDelayMilliseconds = 1;
            s.UseJitter = false;
        });

        var result = await h.Execute();

        Assert.False(result.IsSuccess);
        Assert.Equal(502, result.StatusCode);
        Assert.Equal(ErrorCategory.HttpError, result.ErrorCategory);
        Assert.Equal(3, result.AttemptCount);
        var log = Assert.Single(h.Store.Logs);
        Assert.Equal(3, log.AttemptCount);
        Assert.Equal(502, log.ResponseStatusCode);
        Assert.Equal(ErrorCategory.HttpError, log.ErrorCategory);
        Assert.Equal("[body not logged: 11 bytes, content type 'unknown']", log.ResponseBody);
        using var attempts = JsonDocument.Parse(log.AttemptsJson!);
        Assert.Equal(3, attempts.RootElement.GetArrayLength());
        Assert.Equal(502, attempts.RootElement[2].GetProperty("status").GetInt32());
        Assert.Equal(2, attempts.RootElement[2].GetProperty("delayBeforeMs").GetInt64());
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Inactive_configuration_is_logged_and_nothing_is_sent(bool endpointActive, bool subscriptionActive)
    {
        using var h = new EngineHarness();
        var endpoint = h.AddEndpoint();
        h.AddSubscription(endpoint, configure: s => s.IsActive = subscriptionActive);
        endpoint.IsActive = endpointActive;
        h.Store.Save(endpoint);

        var result = await h.Execute();

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCategory.Configuration, result.ErrorCategory);
        Assert.Contains("inactive", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(h.Sent);
        var log = Assert.Single(h.Store.Logs);
        Assert.Equal(ErrorCategory.Configuration, log.ErrorCategory);
        Assert.Null(log.ResponseStatusCode);
    }

    [Fact]
    public async Task Unknown_endpoint_or_subscription()
    {
        using var h = new EngineHarness();
        h.AddSubscription(h.AddEndpoint());

        var noSubscription = await h.Execute(subscription: "Nope");
        var noEndpoint = await h.Execute(endpoint: "Nope");

        Assert.Equal(ErrorCategory.Configuration, noSubscription.ErrorCategory);
        Assert.Equal(ErrorCategory.Configuration, noEndpoint.ErrorCategory);
        Assert.Contains("not found", noEndpoint.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(h.Sent);
        Assert.Collection(
            h.Store.Logs,
            log =>
            {
                Assert.Equal(("Partner", "Nope", ErrorCategory.Configuration), (log.EndpointName, log.SubscriptionName, log.ErrorCategory));
                Assert.Null(log.ResponseStatusCode);
            },
            log => Assert.Equal(("Nope", "CreateOrder", ErrorCategory.Configuration), (log.EndpointName, log.SubscriptionName, log.ErrorCategory)));
    }

    [Fact]
    public async Task Missing_auth_defaults_to_none()
    {
        using var h = new EngineHarness();
        h.AddSubscription(h.AddEndpoint(auth: AuthType.None));

        Assert.True((await h.Execute()).IsSuccess);
        Assert.False(Assert.Single(h.Sent).RequestMessage!.Headers!.ContainsKey("Authorization"));
    }

    [Fact]
    public async Task Missing_auth_configured_as_error()
    {
        using var h = new EngineHarness(x => x.AuthOptions.TreatMissingAuthAsError = true);
        h.AddSubscription(h.AddEndpoint(auth: AuthType.None));

        var result = await h.Execute();

        Assert.Equal(ErrorCategory.Configuration, result.ErrorCategory);
        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task Invalid_stored_data_is_a_configuration_error()
    {
        using var h = new EngineHarness();
        h.AddSubscription(h.AddEndpoint(), configure: s => s.RetryOnStatusCodes = "500,abc");

        var result = await h.Execute();

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCategory.Configuration, result.ErrorCategory);
        Assert.Contains("RetryOnStatusCodes", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task Cancellation_during_lookup_sends_nothing()
    {
        using var cts = new CancellationTokenSource();
        using var h = new EngineHarness(x => x.EndpointStore = new BlockingEndpointStore(x.Store, cts));
        h.AddSubscription(h.AddEndpoint());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Execute(cancellationToken: cts.Token));

        Assert.Empty(h.Sent);
        Assert.Empty(h.Store.Logs);
    }

    [Fact]
    public async Task Invalid_tenant_id_rejected_before_lookup()
    {
        var counting = default(BlockingEndpointStore);
        using var h = new EngineHarness(x => x.EndpointStore = counting = new BlockingEndpointStore(x.Store, null));
        h.AddSubscription(h.AddEndpoint(tenant: "acme"));

        var result = await h.Execute(tenant: "acme\nevil");

        Assert.Equal(ErrorCategory.Configuration, result.ErrorCategory);
        Assert.Equal(0, counting!.Calls);
        Assert.Empty(h.Store.Logs);
    }

    [Fact]
    public async Task Probing_another_tenants_subscription_id_looks_like_a_missing_id()
    {
        using var h = new EngineHarness();
        var acmeSubscription = h.AddSubscription(h.AddEndpoint(tenant: "acme"));
        var missing = Guid.NewGuid();

        var probe = await h.Engine.ExecuteAsync(new ExecutionRequest { SubscriptionId = acmeSubscription.Id, TenantId = "globex" });
        var absent = await h.Engine.ExecuteAsync(new ExecutionRequest { SubscriptionId = missing, TenantId = "globex" });

        Assert.Equal(ErrorCategory.Configuration, probe.ErrorCategory);
        Assert.Equal(absent.ErrorMessage!.Replace(missing.ToString(), "{id}", StringComparison.Ordinal), probe.ErrorMessage!.Replace(acmeSubscription.Id.ToString(), "{id}", StringComparison.Ordinal));
        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task Other_tenants_endpoint_is_not_visible_by_name()
    {
        using var h = new EngineHarness();
        h.AddSubscription(h.AddEndpoint(tenant: "acme"));

        var result = await h.Execute(tenant: "globex");

        Assert.Equal(ErrorCategory.Configuration, result.ErrorCategory);
        Assert.Contains("not found", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task Execution_by_id_and_ambient_tenant()
    {
        using var h = new EngineHarness(x => x.TenantAccessor = new FixedTenant("acme"));
        var subscription = h.AddSubscription(h.AddEndpoint(tenant: "acme"));

        var result = await h.Engine.ExecuteAsync(new ExecutionRequest { SubscriptionId = subscription.Id, Tokens = new Dictionary<string, object?> { ["OrderId"] = 7 } });

        Assert.True(result.IsSuccess);
        Assert.Equal("acme", Assert.Single(h.Store.Logs).TenantId);
    }

    [Fact]
    public async Task Tenant_token_and_tenant_specific_secret()
    {
        using var h = new EngineHarness();
        h.AddSubscription(h.AddEndpoint(tenant: "acme"), configure: s => s.QueryTemplate = "tenant={{TenantId}}");

        var result = await h.Execute(tenant: "acme");

        Assert.True(result.IsSuccess);
        Assert.Equal("acme", Assert.Single(h.Sent).RequestMessage!.Query!["tenant"].Single());
        var call = Assert.Single(h.Secrets.Calls);
        Assert.Equal("acme", call.TenantId);
        Assert.Equal("kv://token", call.Reference);
    }

    [Fact]
    public async Task Shared_endpoint_runs_for_tenants_and_tenant_override_wins()
    {
        using var h = new EngineHarness(x => x.Options.Validation.EnableSharedConfiguration = true);
        h.AddSubscription(h.AddEndpoint("Analytics"), "Track", s => s.QueryTemplate = "t={{TenantId}}");
        var acmeOwn = h.AddEndpoint("Analytics", tenant: "acme");
        acmeOwn.BaseUrl = h.Server.Url + "/acme";
        h.Store.Save(acmeOwn);
        h.AddSubscription(acmeOwn, "Track");

        Assert.True((await h.Execute("Analytics", "Track", tenant: "globex")).IsSuccess);
        Assert.True((await h.Execute("Analytics", "Track", tenant: "acme")).IsSuccess);

        var paths = h.Sent.Select(e => e.RequestMessage!.Path).ToList();
        Assert.Equal(["/v1/orders/42", "/acme/orders/42"], paths);
        Assert.Equal("globex", h.Sent[0].RequestMessage!.Query!["t"].Single());
        Assert.Null(h.Secrets.Calls[0].OwnerTenantId);
        Assert.Equal("globex", h.Secrets.Calls[0].TenantId);
    }

    [Fact]
    public async Task Query_api_key_redacted_in_stored_url()
    {
        using var h = new EngineHarness();
        h.AddSubscription(h.AddEndpoint(auth: AuthType.ApiKeyQuery), configure: s => s.QueryTemplate = "page=2");

        await h.Execute();

        Assert.Equal("key&456", Assert.Single(h.Sent).RequestMessage!.Query!["api_key"].Single());
        var log = Assert.Single(h.Store.Logs);
        Assert.EndsWith("/v1/orders/42?page=2&api_key=[REDACTED]", log.ResolvedUrl, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sensitive_token_in_path_is_redacted_in_stored_url()
    {
        using var h = new EngineHarness();
        h.AddSubscription(h.AddEndpoint(), configure: s =>
        {
            s.RelativePath = "customers/{{Ssn}}";
            s.PayloadTemplate = null;
        });

        await h.Engine.ExecuteAsync(new ExecutionRequest
        {
            EndpointName = "Partner",
            SubscriptionName = "CreateOrder",
            Tokens = new Dictionary<string, object?> { ["Ssn"] = "123-45-6789" },
            SensitiveTokens = ["Ssn"],
        });

        Assert.Equal("/v1/customers/123-45-6789", Assert.Single(h.Sent).RequestMessage!.Path);
        var log = Assert.Single(h.Store.Logs);
        Assert.EndsWith("/v1/customers/" + Redaction.Marker, log.ResolvedUrl, StringComparison.Ordinal);
        Assert.DoesNotContain("6789", log.RequestHeadersJson + log.ResolvedUrl, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Xml_body_not_logged_by_default_and_response_body_logging_can_be_disabled()
    {
        using var h = new EngineHarness();
        h.AddSubscription(h.AddEndpoint(), configure: s =>
        {
            s.ContentType = "application/xml";
            s.PayloadTemplate = "<order><id>{{OrderId}}</id></order>";
            s.LogResponseBody = false;
        });

        await h.Execute();

        var log = Assert.Single(h.Store.Logs);
        Assert.Equal("[body not logged: 26 bytes, content type 'application/xml']", log.RequestBody);
        Assert.Null(log.ResponseBody);
        Assert.Equal(200, log.ResponseStatusCode);
        Assert.NotNull(log.ResponseHeadersJson);
    }

    [Fact]
    public async Task Request_body_logging_disabled()
    {
        using var h = new EngineHarness();
        h.AddSubscription(h.AddEndpoint(), configure: s => s.LogRequestBody = false);

        await h.Execute();

        var log = Assert.Single(h.Store.Logs);
        Assert.Null(log.RequestBody);
        Assert.NotNull(log.ResponseBody);
    }

    [Fact]
    public async Task Throwing_log_store_still_returns_the_normal_result()
    {
        using var h = new EngineHarness(x => x.LogStore = new ThrowingLogStore());
        h.AddSubscription(h.AddEndpoint());

        var result = await h.Execute();

        Assert.True(result.IsSuccess);
        Assert.Equal(200, result.StatusCode);
        Assert.Null(result.ExecutionLogId);
        Assert.Contains(h.Logger.Entries, e => e.Level == Microsoft.Extensions.Logging.LogLevel.Error && e.Message.Contains(result.CorrelationId, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unhandled_resolver_exception_is_returned_not_thrown()
    {
        using var h = new EngineHarness(x => x.TokenResolvers.Add(new ExplodingResolver()));
        h.AddSubscription(h.AddEndpoint(), configure: s => s.QueryTemplate = "x={{Dynamic}}");

        var result = await h.Execute();

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCategory.TokenResolution, result.ErrorCategory);
        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task Caller_correlation_id_and_trigger_are_kept()
    {
        using var h = new EngineHarness();
        var subscription = h.AddSubscription(h.AddEndpoint());
        var triggerId = Guid.NewGuid();

        var result = await h.Engine.ExecuteAsync(new ExecutionRequest
        {
            SubscriptionId = subscription.Id,
            CorrelationId = "corr-1",
            TriggerId = triggerId,
            TriggerEventName = "Order.Created",
            Tokens = new Dictionary<string, object?> { ["OrderId"] = 1 },
        });

        Assert.Equal("corr-1", result.CorrelationId);
        var log = Assert.Single(h.Store.Logs);
        Assert.Equal("corr-1", log.CorrelationId);
        Assert.Equal(triggerId, log.TriggerId);
        Assert.Equal("Order.Created", log.TriggerEventName);
        Assert.Equal("Partner", log.EndpointName);
        Assert.Equal("CreateOrder", log.SubscriptionName);
    }

    private sealed class FixedTenant(string tenant) : ITenantContextAccessor
    {
        public string? TenantId => tenant;
    }

    private sealed class ThrowingLogStore : IExecutionLogStore
    {
        public Task WriteAsync(ApiExecutionLog log, CancellationToken cancellationToken = default) => throw new InvalidOperationException("database down");
    }

    private sealed class ExplodingResolver : Abstractions.ITokenResolver
    {
        public Task<IReadOnlyCollection<Abstractions.ResolvedToken>> ResolveAsync(TokenEvaluationContext context, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("boom");
    }

    private sealed class BlockingEndpointStore(IEndpointStore inner, CancellationTokenSource? cancelOnCall) : IEndpointStore
    {
        public int Calls { get; private set; }

        public async Task<ApiEndpoint?> GetByIdAsync(TenantScope scope, Guid id, CancellationToken cancellationToken = default)
        {
            await Enter(cancellationToken);
            return await inner.GetByIdAsync(scope, id, cancellationToken);
        }

        public async Task<ApiEndpoint?> GetByNameAsync(TenantScope scope, string name, CancellationToken cancellationToken = default)
        {
            await Enter(cancellationToken);
            return await inner.GetByNameAsync(scope, name, cancellationToken);
        }

        public Task<IReadOnlyList<ApiEndpoint>> ListAsync(TenantScope scope, EndpointListQuery query, CancellationToken cancellationToken = default) =>
            inner.ListAsync(scope, query, cancellationToken);

        private async Task Enter(CancellationToken cancellationToken)
        {
            Calls++;
            if (cancelOnCall is not null)
            {
                await cancelOnCall.CancelAsync();
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }

    [Fact]
    public async Task Generated_correlation_id_is_available_as_a_token()
    {
        using var h = new EngineHarness();
        h.AddSubscription(h.AddEndpoint(), configure: s =>
        {
            s.ExecutionMode = ExecutionMode.Shadow;
            s.PayloadTemplate = """{"ref":"{{CorrelationId}}"}""";
        });

        var result = await h.Execute();

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.False(string.IsNullOrEmpty(result.CorrelationId));
        Assert.Equal($$"""{"ref":"{{result.CorrelationId}}"}""", Assert.Single(h.Store.Logs).RequestBody);
    }
}
