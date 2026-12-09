using DynamicApiIntegration.Core.Abstractions;
using DynamicApiIntegration.Core.DependencyInjection;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Triggers;
using DynamicApiIntegration.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DynamicApiIntegration.EntityFrameworkCore.Tests;

public sealed class HostingTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    public HostingTests() => _connection.Open();

    public void Dispose() => _connection.Dispose();

    private IHost BuildHost(Action<IServiceCollection> configure)
    {
        var builder = Host.CreateApplicationBuilder();
        configure(builder.Services);
        return builder.Build();
    }

    [Fact]
    public async Task Shadow_execution_and_event_use_the_database()
    {
        using var host = BuildHost(services =>
        {
            services.AddDbContextFactory<DynamicApiDbContext>(o => o.UseSqlite(_connection));
            services.AddDynamicApiIntegration(o => o.Execution.MaxAllowedExecutionMode = ExecutionMode.Shadow).AddDynamicApiEntityFrameworkStores();
        });

        var factory = host.Services.GetRequiredService<IDbContextFactory<DynamicApiDbContext>>();
        var endpoint = StoreContractTests.Endpoint("Partner");
        var subscription = StoreContractTests.Subscription(endpoint, "CreateOrder");
        subscription.RelativePath = "orders/{{OrderId}}";
        var trigger = StoreContractTests.Trigger(subscription, "Order.Created", "send");
        trigger.TokenMappingsJson = """{"OrderId":"order.id"}""";
        await using (var context = await factory.CreateDbContextAsync())
        {
            await context.Database.EnsureCreatedAsync();
        }

        var seed = new StoreSeed();
        seed.Endpoints.Add(endpoint);
        seed.Subscriptions.Add(subscription);
        seed.Triggers.Add(trigger);
        await Seeding.SeedAsync(factory.CreateDbContext, seed);

        await host.StartAsync();
        await using var scope = host.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<IApiExecutionEngine>().ExecuteAsync(new ExecutionRequest
        {
            EndpointName = "Partner",
            SubscriptionName = "CreateOrder",
            Tokens = new Dictionary<string, object?> { ["OrderId"] = 7 },
        });
        Assert.True(result.IsSuccess, result.ErrorMessage);

        var dispatch = await scope.ServiceProvider.GetRequiredService<IApiEventDispatcher>().PublishAsync(new EventPublishRequest
        {
            EventName = "order.created",
            Payload = """{"order":{"id":8}}""",
        });
        Assert.Single(dispatch.Executions);

        await using var check = await factory.CreateDbContextAsync();
        var urls = await check.ExecutionLogs.OrderBy(l => l.ExecutedAtUtc).Select(l => l.ResolvedUrl).ToListAsync();
        Assert.Equal(["https://api.example.com/v1/orders/7", "https://api.example.com/v1/orders/8"], urls);
        await host.StopAsync();
    }

    private sealed class NoInterceptorContext(DbContextOptions<NoInterceptorContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyDynamicApiIntegrationConfigurations(this);
    }

    private sealed class NoMappingsContext(DbContextOptions<NoMappingsContext> options) : DbContext(options);

    [Fact]
    public async Task Embedded_context_without_concurrency_stamps_fails_start()
    {
        using var host = BuildHost(services =>
        {
            services.AddDbContextFactory<NoInterceptorContext>(o => o.UseSqlite(_connection));
            services.AddDynamicApiIntegration().AddDynamicApiEntityFrameworkStores<NoInterceptorContext>();
        });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());
        Assert.Contains("AddDynamicApiConcurrencyStamps()", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Context_without_mappings_fails_start()
    {
        using var host = BuildHost(services =>
        {
            services.AddDbContextFactory<NoMappingsContext>(o => o.UseSqlite(_connection).AddDynamicApiConcurrencyStamps());
            services.AddDynamicApiIntegration().AddDynamicApiEntityFrameworkStores<NoMappingsContext>();
        });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());
        Assert.Contains("ApplyDynamicApiIntegrationConfigurations(this)", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_context_factory_fails_start()
    {
        using var host = BuildHost(services =>
        {
            services.AddDbContext<DynamicApiDbContext>(o => o.UseSqlite(_connection));
            services.AddDynamicApiIntegration().AddDynamicApiEntityFrameworkStores();
        });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());
        Assert.Contains("AddDbContextFactory<DynamicApiDbContext>", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Outbox_without_the_opt_in_fails_start_naming_the_call()
    {
        using var host = BuildHost(services =>
        {
            services.AddDbContextFactory<DynamicApiDbContext>(o => o.UseSqlite(_connection));
            services.AddDynamicApiIntegration().AddDynamicApiEntityFrameworkStores().AddDynamicApiOutbox();
        });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());

        Assert.Contains("IncludeDynamicApiOutbox()", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Own_context_without_the_outbox_mappings_fails_start_naming_the_call()
    {
        using var host = BuildHost(services =>
        {
            services.AddDbContextFactory<ShopContext>(o => o.UseSqlite(_connection).AddDynamicApiConcurrencyStamps());
            services.AddDynamicApiIntegration().AddDynamicApiEntityFrameworkStores<ShopContext>().AddDynamicApiOutbox();
        });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());

        Assert.Contains("ApplyDynamicApiOutboxConfigurations(this)", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Outbox_with_the_opt_in_starts_and_enqueues_through_the_scoped_context()
    {
        using var host = BuildHost(services =>
        {
            services.AddDbContextFactory<DynamicApiDbContext>(o => o.UseSqlite(_connection).IncludeDynamicApiOutbox());
            services.AddDynamicApiIntegration().AddDynamicApiEntityFrameworkStores().AddDynamicApiOutbox();
        });
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<DynamicApiDbContext>>().CreateDbContextAsync())
        {
            await context.Database.EnsureCreatedAsync();
        }

        await host.StartAsync();
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Core.Outbox.IApiEventOutbox>().EnqueueAsync(new Core.Outbox.OutboxEnqueueRequest { EventName = "Order.Created" });
            await scope.ServiceProvider.GetRequiredService<DynamicApiDbContext>().SaveChangesAsync();
        }

        await host.StopAsync();
        await using var check = await host.Services.GetRequiredService<IDbContextFactory<DynamicApiDbContext>>().CreateDbContextAsync();
        Assert.Equal("Order.Created", Assert.Single(await check.Set<Core.Outbox.OutboxMessage>().ToListAsync()).EventName);
    }
}
