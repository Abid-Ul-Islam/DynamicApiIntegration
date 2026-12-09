using DynamicApiIntegration.Core.DependencyInjection;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Outbox;
using DynamicApiIntegration.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace DynamicApiIntegration.EntityFrameworkCore.Tests;

/// <summary>
/// The outbox through real hosts sharing one SQLite database file: an application enqueues inside its EF transaction and
/// stops before anything is delivered (as a crash would); a restarted host delivers; a third start sends nothing more.
/// </summary>
public sealed class OutboxEndToEndTests : IDisposable
{
    private readonly SqliteOutboxDatabase _database = new();
    private readonly WireMockServer _partner = WireMockServer.Start();

    public OutboxEndToEndTests()
    {
        // The audit partner fails its first call with 503, so one delivery is retried by the outbox.
        _partner.Given(Request.Create().WithPath("/audit/*")).InScenario("audit").WillSetStateTo("recovered")
            .RespondWith(Response.Create().WithStatusCode(503));
        _partner.Given(Request.Create().WithPath("/audit/*")).InScenario("audit").WhenStateIs("recovered")
            .RespondWith(Response.Create().WithStatusCode(200));
        _partner.Given(Request.Create().WithPath("/orders/*")).RespondWith(Response.Create().WithStatusCode(201));
    }

    public void Dispose()
    {
        _partner.Dispose();
        _database.Dispose();
    }

    [Fact]
    public async Task Committed_events_survive_a_restart_and_reach_each_trigger_once_with_stable_keys()
    {
        var (createOrder, audit) = await SeedAsync();
        Guid committed;

        // 1. The application enqueues in its own transaction and stops before any delivery is attempted.
        using (var application = BuildHost())
        {
            await using var scope = application.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DynamicApiDbContext>();
            var outbox = scope.ServiceProvider.GetRequiredService<IApiEventOutbox>();

            await using (var transaction = await db.Database.BeginTransactionAsync())
            {
                await outbox.EnqueueAsync(new OutboxEnqueueRequest { EventName = "Order.Created", Payload = """{"order":{"id":8}}""", IdempotencyKey = "order-8-created" });
                await db.SaveChangesAsync();
                await transaction.RollbackAsync();
            }

            db.ChangeTracker.Clear();
            await using (var transaction = await db.Database.BeginTransactionAsync())
            {
                committed = await outbox.EnqueueAsync(new OutboxEnqueueRequest { EventName = "Order.Created", Payload = """{"order":{"id":7}}""", IdempotencyKey = "order-7-created", PartitionKey = "order-7" });
                await db.SaveChangesAsync();
                await transaction.CommitAsync();
            }
        }

        Assert.Empty(_partner.LogEntries);

        // 2. After the restart the worker delivers the committed event, retrying the audit call once.
        using (var restarted = BuildHost())
        {
            await restarted.StartAsync();
            await WaitUntilAsync(async () => (await MessageAsync(committed)).Status == OutboxMessageStatus.Completed);
            await restarted.StopAsync();
        }

        var orders = Requests("/orders/");
        var audits = Requests("/audit/");
        Assert.Equal(["/orders/7"], orders.Select(r => r.Path));
        Assert.Equal(["/audit/7", "/audit/7"], audits.Select(r => r.Path));
        Assert.Equal($"order-7-created:{createOrder:N}", Assert.Single(orders).Key);
        Assert.Equal([$"order-7-created:{audit:N}"], audits.Select(r => r.Key).Distinct());

        // 3. Another restart sends nothing: completed deliveries are not replayed.
        var sent = _partner.LogEntries.Count();
        using (var again = BuildHost())
        {
            await again.StartAsync();
            await Task.Delay(TimeSpan.FromMilliseconds(300));
            await again.StopAsync();
        }

        Assert.Equal(sent, _partner.LogEntries.Count());
        await using var context = _database.CreateContext();
        var deliveries = await context.Set<OutboxDelivery>().AsNoTracking().ToListAsync();
        Assert.Equal(2, deliveries.Count);
        Assert.All(deliveries, d => Assert.Equal(OutboxDeliveryStatus.Completed, d.Status));
        Assert.Equal(2, deliveries.Single(d => d.TriggerId == audit).AttemptCount);
        Assert.Single(await context.Set<OutboxMessage>().AsNoTracking().ToListAsync());
    }

    private IHost BuildHost()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = "Test" });
        builder.Logging.ClearProviders();
        builder.Services.AddDbContextFactory<DynamicApiDbContext>(o => o.UseSqlite(_database.ConnectionString).IncludeDynamicApiOutbox());
        builder.Services.AddDynamicApiIntegration(o =>
        {
            o.OutboundSafety.InsecureHttpHosts.Add("localhost");
            o.OutboundSafety.AllowedInternalRanges.Add("127.0.0.0/8");
            o.OutboundSafety.AllowedInternalRanges.Add("::1/128");
        })
        .AddDynamicApiEntityFrameworkStores()
        .AddDynamicApiOutbox(o =>
        {
            o.PollingInterval = TimeSpan.FromMilliseconds(20);
            o.MaxIdlePollingInterval = TimeSpan.FromMilliseconds(50);
            o.RetryBaseDelay = TimeSpan.FromMilliseconds(50);
            o.RetryMaxDelay = TimeSpan.FromMilliseconds(100);
        });
        return builder.Build();
    }

    /// <summary>Seeds one partner endpoint with two subscriptions, each triggered by <c>Order.Created</c>.</summary>
    private async Task<(Guid CreateOrder, Guid Audit)> SeedAsync()
    {
        var endpoint = StoreContractTests.Endpoint("Partner");
        endpoint.BaseUrl = _partner.Url!;
        var seed = new StoreSeed();
        seed.Endpoints.Add(endpoint);
        ApiTrigger Add(string name, string path)
        {
            var subscription = StoreContractTests.Subscription(endpoint, name);
            subscription.RelativePath = path + "/{{OrderId}}";
            subscription.EnableIdempotencyKey = true;
            subscription.MaxRetryCount = 0; // retries come from the outbox, across restarts
            seed.Subscriptions.Add(subscription);
            var trigger = StoreContractTests.Trigger(subscription, "Order.Created", name);
            trigger.TokenMappingsJson = """{"OrderId":"order.id"}""";
            seed.Triggers.Add(trigger);
            return trigger;
        }

        var createOrder = Add("CreateOrder", "orders");
        var audit = Add("Audit", "audit");
        await Seeding.SeedAsync(_database.CreateContext, seed);
        return (createOrder.Id, audit.Id);
    }

    private List<(string Path, string Key)> Requests(string prefix) =>
        _partner.LogEntries
            .Where(e => e.RequestMessage!.Path.StartsWith(prefix, StringComparison.Ordinal))
            .OrderBy(e => e.RequestMessage!.DateTime)
            .Select(e => (e.RequestMessage!.Path, e.RequestMessage.Headers!["Idempotency-Key"].Single()))
            .ToList();

    private async Task<OutboxMessage> MessageAsync(Guid id)
    {
        await using var context = _database.CreateContext();
        return await context.Set<OutboxMessage>().AsNoTracking().SingleAsync(m => m.Id == id);
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The outbox did not finish delivering in time.");
            await Task.Delay(20);
        }
    }
}
