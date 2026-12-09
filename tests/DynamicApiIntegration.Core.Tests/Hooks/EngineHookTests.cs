using DynamicApiIntegration.Core.Hooks;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Templating;
using DynamicApiIntegration.Core.Tests.Engine;
using Microsoft.Extensions.DependencyInjection;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;

namespace DynamicApiIntegration.Core.Tests.Hooks;

public sealed class EngineHookTests : IDisposable
{
    private ServiceProvider? _provider;

    public void Dispose() => _provider?.Dispose();

    private EngineHarness Harness(Action<IServiceCollection> register, out HookRecorder recorder, Action<EngineHarness>? configure = null)
    {
        var (dispatcher, hookRecorder, provider) = HookHost.Create(register);
        _provider = provider;
        recorder = hookRecorder;
        return new EngineHarness(h =>
        {
            h.Dispatcher = dispatcher;
            configure?.Invoke(h);
        });
    }

    [Fact]
    public async Task Live_call_runs_the_success_hook_with_context()
    {
        using var h = Harness(s => s.AddApiOutcomeHandler<BothHandler>("CreateOrder"), out var recorder);
        h.AddSubscription(h.AddEndpoint(tenant: "acme"));

        var result = await h.Engine.ExecuteAsync(new ExecutionRequest
        {
            EndpointName = "Partner",
            SubscriptionName = "CreateOrder",
            TenantId = "acme",
            Tokens = new Dictionary<string, object?> { ["OrderId"] = 42, ["Card"] = "4111" },
            SensitiveTokens = ["Card"],
        });

        Assert.True(result.IsSuccess);
        Assert.Equal(["both:success"], recorder.Calls);
        var context = Assert.IsType<ApiSuccessContext>(Assert.Single(recorder.Contexts));
        Assert.Equal(200, context.StatusCode);
        Assert.Equal("""{"ok":true}""", context.ResponseBody);
        Assert.Equal(ExecutionMode.Live, context.Mode);
        Assert.Equal("acme", context.TenantId);
        Assert.Equal(result.CorrelationId, context.CorrelationId);
        Assert.Equal(42, context.Tokens["OrderId"]);
        Assert.Equal(Redaction.Marker, context.Tokens["Card"]);
        Assert.Equal("acme", context.Tokens["TenantId"]);
        Assert.Equal(result.ExecutionLogId, context.ExecutionLogId);
        Assert.Equal(Assert.Single(h.Store.Logs).Id, context.ExecutionLogId);
    }

    [Fact]
    public async Task Failure_context_after_retries()
    {
        using var h = Harness(s => s.AddApiOutcomeHandler<BothHandler>("Sync"), out var recorder);
        h.Server.ResetMappings();
        h.Server.Given(Request.Create().UsingGet()).RespondWith(Response.Create().WithStatusCode(503));
        h.AddSubscription(h.AddEndpoint(), "Sync", s =>
        {
            s.HttpMethod = HttpMethodType.Get;
            s.PayloadTemplate = null;
            s.MaxRetryCount = 2;
            s.RetryDelayMilliseconds = 1;
        });

        var result = await h.Execute(subscription: "Sync");

        Assert.False(result.IsSuccess);
        var context = Assert.IsType<ApiFailureContext>(Assert.Single(recorder.Contexts));
        Assert.Equal(3, context.AttemptCount);
        Assert.Equal(503, context.StatusCode);
        Assert.True(context.IsTransient);
        Assert.Equal(ErrorCategory.HttpError, context.ErrorCategory);
    }

    [Fact]
    public async Task Configuration_failure_is_not_transient()
    {
        using var h = Harness(s => s.AddApiOutcomeHandler<BothHandler>("CreateOrder"), out var recorder);
        h.AddSubscription(h.AddEndpoint(), configure: s => s.RetryOnStatusCodes = "abc");

        await h.Execute();

        var context = Assert.IsType<ApiFailureContext>(Assert.Single(recorder.Contexts));
        Assert.Equal(ErrorCategory.Configuration, context.ErrorCategory);
        Assert.False(context.IsTransient);
        Assert.IsType<Exceptions.EndpointConfigurationException>(context.Exception);
    }

    [Fact]
    public async Task Throwing_hook_keeps_the_result_and_is_logged()
    {
        using var h = Harness(s => s.AddApiOutcomeHandler<ThrowingHandler>("CreateOrder", 1).AddApiOutcomeHandler<SecondHandler>("CreateOrder", 2), out var recorder);
        h.AddSubscription(h.AddEndpoint());

        var result = await h.Execute();

        Assert.True(result.IsSuccess);
        Assert.Equal(["second:success"], recorder.Calls);
        var log = Assert.Single(h.Store.Logs);
        Assert.Contains(nameof(ThrowingHandler), log.OutcomeHookErrorsJson, StringComparison.Ordinal);
        Assert.Contains("handler broke", log.OutcomeHookErrorsJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Off_runs_no_hook()
    {
        using var h = Harness(s => s.AddApiOutcomeHandler<BothHandler>("CreateOrder"), out var recorder);
        h.AddSubscription(h.AddEndpoint(), configure: s => s.ExecutionMode = ExecutionMode.Off);

        await h.Execute();

        Assert.Empty(recorder.Calls);
    }

    [Fact]
    public async Task Shadow_skips_hooks_by_default()
    {
        using var h = Harness(s => s.AddApiOutcomeHandler<BothHandler>("CreateOrder"), out var recorder);
        h.AddSubscription(h.AddEndpoint(), configure: s => s.ExecutionMode = ExecutionMode.Shadow);

        await h.Execute();
        await h.Execute(tokens: t => t.Remove("OrderId"));

        Assert.Empty(recorder.Calls);
    }

    [Fact]
    public async Task Shadow_runs_hooks_when_enabled_including_render_failures()
    {
        using var h = Harness(s => s.AddApiOutcomeHandler<BothHandler>("CreateOrder"), out var recorder);
        h.AddSubscription(h.AddEndpoint(), configure: s =>
        {
            s.ExecutionMode = ExecutionMode.Shadow;
            s.ExecuteOutcomeHooksInShadowMode = true;
        });

        await h.Execute();
        await h.Execute(tokens: t => t.Remove("OrderId"));

        Assert.Equal(["both:success", "both:failure"], recorder.Calls);
        Assert.Null(recorder.Contexts[0].StatusCode);
        Assert.Equal(ErrorCategory.TokenResolution, ((ApiFailureContext)recorder.Contexts[1]).ErrorCategory);
        Assert.Empty(h.Sent);
    }

    [Fact]
    public async Task Unknown_subscription_runs_no_hook()
    {
        using var h = Harness(s => s.AddApiOutcomeHandler<BothHandler>("CreateOrder"), out var recorder);
        h.AddSubscription(h.AddEndpoint());

        await h.Execute(subscription: "Missing");

        Assert.Empty(recorder.Calls);
    }

    [Fact]
    public async Task Inactive_subscription_runs_the_failure_hook()
    {
        using var h = Harness(s => s.AddApiOutcomeHandler<BothHandler>("CreateOrder"), out var recorder);
        h.AddSubscription(h.AddEndpoint(), configure: s => s.IsActive = false);

        var result = await h.Execute();

        Assert.Equal(ErrorCategory.Configuration, result.ErrorCategory);
        var context = Assert.IsType<ApiFailureContext>(Assert.Single(recorder.Contexts));
        Assert.Equal(ErrorCategory.Configuration, context.ErrorCategory);
        Assert.Empty(h.Server.LogEntries);
    }

    [Theory]
    [InlineData(AuthType.Bearer, "tok-123")]
    [InlineData(AuthType.ApiKeyQuery, "key&456")]
    public async Task Unauthorized_response_leaks_no_credential(AuthType auth, string secret)
    {
        using var h = Harness(s => s.AddApiOutcomeHandler<BothHandler>("CreateOrder"), out var recorder);
        h.Server.ResetMappings();
        h.Server.Given(Request.Create().UsingAnyMethod()).RespondWith(Response.Create().WithStatusCode(401).WithBody("unauthorized"));
        h.AddSubscription(h.AddEndpoint(auth: auth));

        var result = await h.Execute();

        Assert.Equal(401, result.StatusCode);
        Assert.Single(h.Sent);
        var context = Assert.IsType<ApiFailureContext>(Assert.Single(recorder.Contexts));
        foreach (var text in Texts(Assert.Single(h.Store.Logs)).Concat(Texts(context)).Concat(Texts(result)))
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
            Assert.DoesNotContain(Uri.EscapeDataString(secret), text, StringComparison.Ordinal);
        }
    }

    private static IEnumerable<string> Texts(object value) =>
        value.GetType().GetProperties()
            .Select(p => p.GetValue(value))
            .SelectMany(v => v switch
            {
                null => [],
                string s => [s],
                System.Collections.IEnumerable e => e.Cast<object?>().Select(x => x?.ToString() ?? string.Empty),
                _ => [v.ToString() ?? string.Empty],
            });
}
