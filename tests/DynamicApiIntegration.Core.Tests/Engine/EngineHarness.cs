using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.Auth;
using DynamicApiIntegration.Core.Execution;
using DynamicApiIntegration.Core.Logging;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Resilience;
using DynamicApiIntegration.Core.Templating;
using DynamicApiIntegration.Core.Tenancy;
using DynamicApiIntegration.Core.Tests.Auth;
using DynamicApiIntegration.Testing;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace DynamicApiIntegration.Core.Tests.Engine;

internal sealed class EngineHarness : IDisposable
{
    private readonly SharedOutboundHttpClientProvider _clients;

    public EngineHarness(Action<EngineHarness>? configure = null)
    {
        Server.Given(Request.Create().UsingAnyMethod()).RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody("""{"ok":true}"""));
        configure?.Invoke(this);

        var safety = new OutboundSafetyOptions { AllowInsecureHttp = true };
        safety.AllowedInternalRanges.Add("127.0.0.0/8");
        safety.AllowedInternalRanges.Add("::1/128");
        var policy = new OutboundRequestPolicy(safety);
        _clients = new SharedOutboundHttpClientProvider(policy);
        var credentials = new CredentialResolver(Secrets, AuthOptions);
        var resilience = new ResilienceOptions { CircuitBreaker = { Enabled = false } };
        Engine = new ApiExecutionEngine(new ApiExecutionEngineDependencies
        {
            Endpoints = EndpointStore ?? Store,
            Auth = Store,
            Subscriptions = SubscriptionStore ?? Store,
            Logs = LogStore ?? Store,
            Templates = new TokenTemplateEngine(),
            TokenResolver = new CompositeTokenResolver(TokenResolvers),
            Credentials = credentials,
            AuthHandlers = new AuthHandlerFactory(),
            Headers = new HeaderCollectionBuilder(new TokenTemplateEngine(), credentials, AuthOptions),
            OutboundPolicy = policy,
            Executor = new ResilientRequestExecutor(new HttpAttemptSender(policy), new EndpointResilienceRegistry(resilience), resilience),
            Clients = _clients,
            Sanitizer = new DefaultLogSanitizer(),
            Options = Options,
            TenantAccessor = TenantAccessor,
            OutcomeDispatcher = Dispatcher,
            Logger = Logger,
        });
    }

    public WireMockServer Server { get; } = WireMockServer.Start();

    public InMemoryIntegrationStore Store { get; } = new();

    public IEndpointStore? EndpointStore { get; set; }

    public ISubscriptionStore? SubscriptionStore { get; set; }

    public IExecutionLogStore? LogStore { get; set; }

    public List<Abstractions.ITokenResolver> TokenResolvers { get; } = [];

    public ITenantContextAccessor? TenantAccessor { get; set; }

    public global::DynamicApiIntegration.Core.Hooks.IApiOutcomeDispatcher? Dispatcher { get; set; }

    public FakeSecretResolver Secrets { get; } = new(new Dictionary<string, string> { ["kv://token"] = "tok-123", ["kv://key"] = "key&456" });

    public AuthenticationOptions AuthOptions { get; } = new();

    public ExecutionOptions Options { get; } = new();

    public ListLogger<ApiExecutionEngine> Logger { get; } = new();

    public ApiExecutionEngine Engine { get; }

    public IReadOnlyList<WireMock.Logging.ILogEntry> Sent => Server.LogEntries.ToList();

    public ApiEndpoint AddEndpoint(string name = "Partner", string? tenant = null, AuthType auth = AuthType.Bearer)
    {
        var endpoint = StoreContractTests.Endpoint(name, tenant);
        endpoint.BaseUrl = Server.Url + "/v1";
        Store.Save(endpoint);
        if (auth == AuthType.Bearer)
        {
            Store.Save(new EndpointAuth { Id = Guid.NewGuid(), EndpointId = endpoint.Id, AuthType = AuthType.Bearer, BearerToken = "kv://token", ResolveSecretsViaResolver = true });
        }
        else if (auth == AuthType.ApiKeyQuery)
        {
            Store.Save(new EndpointAuth { Id = Guid.NewGuid(), EndpointId = endpoint.Id, AuthType = AuthType.ApiKeyQuery, ApiKeyName = "api_key", ApiKeyValue = "kv://key", ResolveSecretsViaResolver = true });
        }

        return endpoint;
    }

    public ApiSubscription AddSubscription(ApiEndpoint endpoint, string name = "CreateOrder", Action<ApiSubscription>? configure = null)
    {
        var subscription = StoreContractTests.Subscription(endpoint, name);
        subscription.RelativePath = "orders/{{OrderId}}";
        subscription.PayloadTemplate = """{"id":{{OrderId}},"card":{"cardNumber":"4111111111111111"}}""";
        subscription.HttpMethod = HttpMethodType.Post;
        configure?.Invoke(subscription);
        Store.Save(subscription);
        return subscription;
    }

    public Task<ExecutionResult> Execute(string endpoint = "Partner", string subscription = "CreateOrder", string? tenant = null, Action<Dictionary<string, object?>>? tokens = null, CancellationToken cancellationToken = default)
    {
        var values = new Dictionary<string, object?> { ["OrderId"] = 42 };
        tokens?.Invoke(values);
        return Engine.ExecuteAsync(new ExecutionRequest { EndpointName = endpoint, SubscriptionName = subscription, TenantId = tenant, Tokens = values }, cancellationToken);
    }

    public void Dispose()
    {
        _clients.Dispose();
        Server.Stop();
        Server.Dispose();
    }
}
