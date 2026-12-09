using DynamicApiIntegration.Core.Abstractions;
using DynamicApiIntegration.Core.DependencyInjection;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DynamicApiIntegration.EntityFrameworkCore.Tests;

public sealed class StorageBehaviourTests
{
    [Fact]
    public async Task Endpoint_with_subscriptions_cannot_be_deleted_but_its_auth_goes_with_it()
    {
        using var db = new SqliteDatabase();
        var endpoint = StoreContractTests.Endpoint("Partner");
        var other = StoreContractTests.Endpoint("Other");
        var seed = new StoreSeed();
        seed.Endpoints.Add(endpoint);
        seed.Endpoints.Add(other);
        seed.Auths.Add(StoreContractTests.Auth(endpoint));
        seed.Auths.Add(StoreContractTests.Auth(other));
        seed.Subscriptions.Add(StoreContractTests.Subscription(endpoint, "CreateOrder"));
        await Seeding.SeedAsync(db.CreateContext, seed);

        await using (var context = db.CreateContext())
        {
            context.Endpoints.Remove(await context.Endpoints.SingleAsync(e => e.Id == endpoint.Id));
            await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        }

        await using (var context = db.CreateContext())
        {
            context.Endpoints.Remove(await context.Endpoints.SingleAsync(e => e.Id == other.Id));
            await context.SaveChangesAsync();
        }

        await using var check = db.CreateContext();
        Assert.True(await check.Endpoints.AnyAsync(e => e.Id == endpoint.Id));
        Assert.Equal(1, await check.Subscriptions.CountAsync());
        Assert.Equal([endpoint.Id], await check.EndpointAuths.Select(a => a.EndpointId).ToListAsync());
    }

    [Fact]
    public async Task Log_write_does_not_save_the_applications_pending_changes()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Services.AddDbContextFactory<DynamicApiDbContext>(o => o.UseSqlite(connection));
        builder.Services.AddDynamicApiIntegration(o => o.Execution.MaxAllowedExecutionMode = ExecutionMode.Shadow).AddDynamicApiEntityFrameworkStores();
        using var host = builder.Build();

        var factory = host.Services.GetRequiredService<IDbContextFactory<DynamicApiDbContext>>();
        await using (var context = await factory.CreateDbContextAsync())
        {
            await context.Database.EnsureCreatedAsync();
        }

        var endpoint = StoreContractTests.Endpoint("Partner");
        var seed = new StoreSeed();
        seed.Endpoints.Add(endpoint);
        seed.Subscriptions.Add(StoreContractTests.Subscription(endpoint, "CreateOrder"));
        await Seeding.SeedAsync(factory.CreateDbContext, seed);
        await host.StartAsync();

        await using (var scope = host.Services.CreateAsyncScope())
        {
            // The application's own unit of work has an unsaved change while the library runs.
            var appContext = scope.ServiceProvider.GetRequiredService<DynamicApiDbContext>();
            appContext.Endpoints.Add(StoreContractTests.Endpoint("Unsaved"));

            var result = await scope.ServiceProvider.GetRequiredService<IApiExecutionEngine>().ExecuteAsync(new ExecutionRequest
            {
                EndpointName = "Partner",
                SubscriptionName = "CreateOrder",
            });
            Assert.True(result.IsSuccess, result.ErrorMessage);
        }

        await using var check = await factory.CreateDbContextAsync();
        Assert.Equal(1, await check.ExecutionLogs.CountAsync());
        Assert.False(await check.Endpoints.AnyAsync(e => e.Name == "Unsaved"));
        await host.StopAsync();
    }

    [Fact]
    public async Task Enums_are_stored_as_their_names()
    {
        using var db = new SqliteDatabase();
        var endpoint = StoreContractTests.Endpoint("Partner");
        endpoint.ExecutionMode = ExecutionMode.Shadow;
        var seed = new StoreSeed();
        seed.Endpoints.Add(endpoint);
        await Seeding.SeedAsync(db.CreateContext, seed);

        await using var context = db.CreateContext();
        var connection = context.Database.GetDbConnection();
        await context.Database.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT \"ExecutionMode\" FROM \"Endpoints\"";
        Assert.Equal("Shadow", await command.ExecuteScalarAsync());
    }
}
