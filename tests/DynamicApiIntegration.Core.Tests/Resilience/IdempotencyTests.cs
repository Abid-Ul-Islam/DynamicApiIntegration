using DynamicApiIntegration.Core.Auth;
using DynamicApiIntegration.Core.Execution;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Resilience;
using DynamicApiIntegration.Core.Templating;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace DynamicApiIntegration.Core.Tests.Resilience;

public sealed class IdempotencyTests : IDisposable
{
    private readonly WireMockServer _server = WireMockServer.Start();

    public void Dispose()
    {
        _server.Stop();
        _server.Dispose();
    }

    private static ApiSubscription Post(bool idempotent, int? retries) => new()
    {
        Name = "charge",
        HttpMethod = HttpMethodType.Post,
        EnableIdempotencyKey = idempotent,
        MaxRetryCount = retries,
        RetryDelayMilliseconds = 1,
        UseJitter = false,
    };

    private async Task<ResilientOutcome> Execute(ApiSubscription subscription, string? callerKey)
    {
        var endpoint = new ApiEndpoint { Id = Guid.NewGuid(), Name = "Partner", BaseUrl = _server.Url!, DefaultTimeoutSeconds = 10 };
        var options = new AuthenticationOptions();
        var headers = await new HeaderCollectionBuilder(new TokenTemplateEngine(), new CredentialResolver(null, options), options).BuildAsync(
            new HeaderBuildContext { Endpoint = endpoint, IdempotencyHeader = IdempotencyKey.CreateHeader(subscription, callerKey) },
            default);
        var request = OutboundRequest.Create(subscription.HttpMethod, UriAndQueryBuilder.Build(endpoint.BaseUrl, "charges", null), "{\"amount\":5}", "application/json", headers);

        var safety = new OutboundSafetyOptions { AllowInsecureHttp = true };
        safety.AllowedInternalRanges.Add("127.0.0.0/8");
        safety.AllowedInternalRanges.Add("::1/128");
        var policy = new OutboundRequestPolicy(safety);
        var resilience = new ResilienceOptions { CircuitBreaker = { Enabled = false } };
        using var client = new HttpClient(OutboundHttpHandlerFactory.Create(policy));
        var executor = new ResilientRequestExecutor(new HttpAttemptSender(policy), new EndpointResilienceRegistry(resilience), resilience);
        return await executor.ExecuteAsync(client, request, endpoint, subscription, "acme", default);
    }

    private List<string> SentKeys(string header = "Idempotency-Key") =>
        _server.LogEntries.Select(e => e.RequestMessage!.Headers!.TryGetValue(header, out var v) ? v.Single() : "<none>").ToList();

    [Fact]
    public async Task Same_key_across_retries()
    {
        _server.Given(Request.Create().UsingPost()).RespondWith(Response.Create().WithStatusCode(503));

        var result = await Execute(Post(idempotent: true, retries: 2), callerKey: null);

        Assert.Equal(3, result.AttemptCount);
        var keys = SentKeys();
        Assert.Equal(3, keys.Count);
        Assert.Single(keys.Distinct());
        Assert.Matches("^[0-9a-f]{32}$", keys[0]);
    }

    [Fact]
    public async Task Caller_key_is_used_as_is_and_not_rendered()
    {
        _server.Given(Request.Create().UsingPost()).RespondWith(Response.Create().WithStatusCode(200));

        await Execute(Post(idempotent: true, retries: 2), callerKey: "order-42-{{Secret}}");

        Assert.Equal(["order-42-{{Secret}}"], SentKeys());
    }

    [Fact]
    public async Task Custom_header_name()
    {
        _server.Given(Request.Create().UsingPost()).RespondWith(Response.Create().WithStatusCode(200));
        var subscription = Post(idempotent: true, retries: 0);
        subscription.IdempotencyHeaderName = "X-Request-Key";

        await Execute(subscription, "k1");

        Assert.Equal(["k1"], SentKeys("X-Request-Key"));
    }

    [Fact]
    public async Task Post_without_key_is_sent_once_and_carries_no_key()
    {
        _server.Given(Request.Create().UsingPost()).RespondWith(Response.Create().WithStatusCode(503));

        var result = await Execute(Post(idempotent: false, retries: 3), callerKey: "ignored");

        Assert.Equal(1, result.AttemptCount);
        Assert.Equal(["<none>"], SentKeys());
    }

    [Fact]
    public void Two_executions_get_different_generated_keys()
    {
        var subscription = Post(idempotent: true, retries: 1);
        Assert.NotEqual(IdempotencyKey.CreateHeader(subscription, null)!.Value, IdempotencyKey.CreateHeader(subscription, null)!.Value);
        Assert.Null(IdempotencyKey.CreateHeader(Post(idempotent: false, retries: 1), "k"));
        Assert.Throws<Exceptions.EndpointConfigurationException>(() => IdempotencyKey.CreateHeader(subscription, "a\r\nb"));
    }
}
