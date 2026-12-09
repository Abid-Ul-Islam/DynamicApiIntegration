using System.Collections.Concurrent;
using DynamicApiIntegration.Core.DependencyInjection;
using DynamicApiIntegration.Core.Hooks;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Triggers;
using DynamicApiIntegration.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace DynamicApiIntegration.EntityFrameworkCore.Tests;

/// <summary>
/// The whole library through a real host: EF stores on SQLite, a WireMock partner, and one <c>Order.Created</c> event
/// published by each of two tenants. Each tenant has its own "Partner" endpoint (same name, different URL and token)
/// whose mode is the test parameter; a shared trigger sends every order to a shared audit endpoint in Live mode.
/// </summary>
public sealed class EndToEndTests : IDisposable
{
    private static readonly string[] Tenants = ["acme", "globex"];

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly WireMockServer _server = WireMockServer.Start();

    public EndToEndTests()
    {
        _connection.Open();
        _server.Given(Request.Create().UsingAnyMethod()).RespondWith(Response.Create().WithStatusCode(200).WithBody("""{"ok":true}"""));
    }

    public void Dispose()
    {
        _server.Dispose();
        _connection.Dispose();
    }

    [Theory]
    [InlineData(ExecutionMode.Live)]
    [InlineData(ExecutionMode.Shadow)]
    [InlineData(ExecutionMode.Off)]
    public async Task Order_created_runs_each_tenant_on_its_own_endpoint_and_credentials(ExecutionMode tenantMode)
    {
        var recorder = new OutcomeRecorder();
        using var host = BuildHost(recorder);
        await SeedAsync(host.Services, tenantMode);
        await host.StartAsync();

        var orderIds = new Dictionary<string, int> { ["acme"] = 101, ["globex"] = 202 };
        foreach (var tenant in Tenants)
        {
            await using var scope = host.Services.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<IApiEventDispatcher>().PublishAsync(new EventPublishRequest
            {
                TenantId = tenant,
                EventName = "Order.Created",
                Payload = $"{{\"order\":{{\"id\":{orderIds[tenant]}}}}}",
            });

            Assert.Empty(result.Errors);
            Assert.Equal(2, result.Executions.Count);
            Assert.All(result.Executions, e => Assert.True(e.Result.IsSuccess, e.Result.ErrorMessage));
        }

        // HTTP: the shared audit call always goes out; the tenant call only in Live. Every request carries the token of
        // the endpoint it went to, so no tenant's request reaches another tenant's URL or credentials.
        var requests = _server.LogEntries
            .Select(e => (Path: e.RequestMessage!.Path, Auth: e.RequestMessage.Headers!["Authorization"].Single(), Body: e.RequestMessage.Body))
            .OrderBy(r => r.Path, StringComparer.Ordinal)
            .ToList();
        var expected = new List<(string, string, string?)>();
        if (tenantMode == ExecutionMode.Live)
        {
            expected.Add(("/acme/orders/101", "Bearer acme-token", """{"orderId":101,"tenant":"acme"}"""));
            expected.Add(("/globex/orders/202", "Bearer globex-token", """{"orderId":202,"tenant":"globex"}"""));
        }

        expected.Add(("/shared/audit/101", "Bearer shared-token", null));
        expected.Add(("/shared/audit/202", "Bearer shared-token", null));
        Assert.Equal(expected.OrderBy(r => r.Item1, StringComparer.Ordinal), requests);

        // Logs: one record per call that was not Off, attributed to the publishing tenant.
        var factory = host.Services.GetRequiredService<IDbContextFactory<DynamicApiDbContext>>();
        await using var check = await factory.CreateDbContextAsync();
        var logs = (await check.ExecutionLogs.AsNoTracking().ToListAsync())
            .Select(l => (l.TenantId, l.EndpointName, l.ExecutionMode, l.ResolvedUrl, l.IsSuccess, l.TriggerEventName))
            .OrderBy(l => l.ResolvedUrl, StringComparer.Ordinal)
            .ToList();
        var expectedLogs = new List<(string?, string?, ExecutionMode, string?, bool, string?)>();
        if (tenantMode != ExecutionMode.Off)
        {
            expectedLogs.Add(("acme", "Partner", tenantMode, _server.Url + "/acme/orders/101", true, "Order.Created"));
            expectedLogs.Add(("globex", "Partner", tenantMode, _server.Url + "/globex/orders/202", true, "Order.Created"));
        }

        expectedLogs.Add(("acme", "Audit", ExecutionMode.Live, _server.Url + "/shared/audit/101", true, "Order.Created"));
        expectedLogs.Add(("globex", "Audit", ExecutionMode.Live, _server.Url + "/shared/audit/202", true, "Order.Created"));
        Assert.Equal(expectedLogs.OrderBy(l => l.Item4, StringComparer.Ordinal), logs);
        Assert.All(await check.ExecutionLogs.AsNoTracking().Select(l => l.RequestHeadersJson ?? "").ToListAsync(), headers =>
        {
            Assert.DoesNotContain("acme-token", headers, StringComparison.Ordinal);
            Assert.DoesNotContain("globex-token", headers, StringComparison.Ordinal);
            Assert.DoesNotContain("shared-token", headers, StringComparison.Ordinal);
        });

        // Hooks: success for every Live call; in Shadow only for the subscription that opts in (acme); none for Off.
        var hooks = recorder.Calls.OrderBy(c => c, StringComparer.Ordinal).ToList();
        var expectedHooks = new List<string> { "success:acme:Audit:Live", "success:globex:Audit:Live" };
        if (tenantMode != ExecutionMode.Off)
        {
            expectedHooks.Add($"success:acme:Partner:{tenantMode}");
        }

        if (tenantMode == ExecutionMode.Live)
        {
            expectedHooks.Add("success:globex:Partner:Live");
        }

        Assert.Equal(expectedHooks.OrderBy(c => c, StringComparer.Ordinal), hooks);
        await host.StopAsync();
    }

    private IHost BuildHost(OutcomeRecorder recorder)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = "Test" });
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Partners:acme"] = "acme-token",
            ["Partners:globex"] = "globex-token",
            ["Partners:shared"] = "shared-token",
        });
        builder.Services.AddSingleton(recorder);
        builder.Services.AddApiOutcomeHandler<RecordingHandler>("record");
        builder.Services.AddDbContextFactory<DynamicApiDbContext>(o => o.UseSqlite(_connection));
        builder.Services.AddDynamicApiIntegration(o =>
        {
            o.Execution.Validation.EnableSharedConfiguration = true;
            o.OutboundSafety.InsecureHttpHosts.Add("localhost");
            o.OutboundSafety.AllowedInternalRanges.Add("127.0.0.0/8");
            o.OutboundSafety.AllowedInternalRanges.Add("::1/128");
        }).AddDynamicApiEntityFrameworkStores();
        return builder.Build();
    }

    private async Task SeedAsync(IServiceProvider services, ExecutionMode tenantMode)
    {
        var factory = services.GetRequiredService<IDbContextFactory<DynamicApiDbContext>>();
        await using (var context = await factory.CreateDbContextAsync())
        {
            await context.Database.EnsureCreatedAsync();
        }

        var seed = new StoreSeed();
        foreach (var tenant in Tenants)
        {
            var endpoint = AddEndpoint(seed, "Partner", tenant, "/" + tenant, tenantMode);
            var subscription = StoreContractTests.Subscription(endpoint, "CreateOrder");
            subscription.RelativePath = "orders/{{OrderId}}";
            subscription.PayloadTemplate = $$$"""{"orderId":{{OrderId}},"tenant":"{{{tenant}}}"}""";
            subscription.OutcomeHandlerKey = "record";
            subscription.ExecuteOutcomeHooksInShadowMode = tenant == "acme"; // globex keeps the default: no hooks in Shadow
            seed.Subscriptions.Add(subscription);
            var trigger = StoreContractTests.Trigger(subscription, "Order.Created", "send-" + tenant);
            trigger.TokenMappingsJson = """{"OrderId":"order.id"}""";
            seed.Triggers.Add(trigger);
        }

        var audit = AddEndpoint(seed, "Audit", null, "/shared", ExecutionMode.Live);
        var auditSubscription = StoreContractTests.Subscription(audit, "RecordOrder");
        auditSubscription.RelativePath = "audit/{{OrderId}}";
        auditSubscription.HttpMethod = HttpMethodType.Get;
        auditSubscription.OutcomeHandlerKey = "record";
        seed.Subscriptions.Add(auditSubscription);
        var auditTrigger = StoreContractTests.Trigger(auditSubscription, "Order.Created", "audit", order: 1);
        auditTrigger.TokenMappingsJson = """{"OrderId":"order.id"}""";
        seed.Triggers.Add(auditTrigger);

        await Seeding.SeedAsync(factory.CreateDbContext, seed);
    }

    private ApiEndpoint AddEndpoint(StoreSeed seed, string name, string? tenant, string basePath, ExecutionMode mode)
    {
        var endpoint = StoreContractTests.Endpoint(name, tenant);
        endpoint.BaseUrl = _server.Url + basePath;
        endpoint.ExecutionMode = mode;
        seed.Endpoints.Add(endpoint);
        seed.Auths.Add(new EndpointAuth
        {
            Id = Guid.NewGuid(),
            EndpointId = endpoint.Id,
            AuthType = AuthType.Bearer,
            BearerToken = "config:Partners:" + (tenant ?? "shared"),
            ResolveSecretsViaResolver = true,
        });
        return endpoint;
    }

    internal sealed class OutcomeRecorder
    {
        private readonly ConcurrentQueue<string> _calls = new();

        public IEnumerable<string> Calls => _calls;

        public void Add(string call) => _calls.Enqueue(call);
    }

    private sealed class RecordingHandler(OutcomeRecorder recorder) : IApiOutcomeHandler
    {
        public ValueTask OnSuccessAsync(ApiSuccessContext context, CancellationToken cancellationToken)
        {
            recorder.Add($"success:{context.TenantId}:{context.Endpoint.Name}:{context.Mode}");
            return ValueTask.CompletedTask;
        }

        public ValueTask OnFailureAsync(ApiFailureContext context, CancellationToken cancellationToken)
        {
            recorder.Add($"failure:{context.TenantId}:{context.Endpoint.Name}:{context.ErrorMessage}");
            return ValueTask.CompletedTask;
        }
    }
}
