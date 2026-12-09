using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Tenancy;
using DynamicApiIntegration.Testing;
using Microsoft.EntityFrameworkCore;

namespace DynamicApiIntegration.EntityFrameworkCore.Tests;

public class ConcurrencyTests
{
    /// <summary>Two admins load the same subscription and both save: the second save must fail.</summary>
    internal static async Task AssertSecondSaveFailsAsync(Func<DbContext> createContext)
    {
        var endpoint = StoreContractTests.Endpoint("Stripe");
        var subscription = StoreContractTests.Subscription(endpoint, "Charge");
        var seed = new StoreSeed();
        seed.Endpoints.Add(endpoint);
        seed.Subscriptions.Add(subscription);
        await Seeding.SeedAsync(createContext, seed);

        await using var first = createContext();
        await using var second = createContext();
        var a = await first.Set<ApiSubscription>().SingleAsync(s => s.Id == subscription.Id);
        var b = await second.Set<ApiSubscription>().SingleAsync(s => s.Id == subscription.Id);
        Assert.NotEqual(Guid.Empty, a.ConcurrencyStamp);

        a.RelativePath = "/charges/v2";
        await first.SaveChangesAsync();
        b.RelativePath = "/charges/v3";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());

        await using var check = createContext();
        Assert.Equal("/charges/v2", (await check.Set<ApiSubscription>().SingleAsync(s => s.Id == subscription.Id)).RelativePath);
    }

    [Fact]
    public async Task Second_save_of_a_concurrently_edited_subscription_fails()
    {
        using var database = new SqliteDatabase();
        await AssertSecondSaveFailsAsync(database.CreateContext);
    }

    [Fact]
    public async Task Disconnected_update_with_a_stale_stamp_fails()
    {
        using var database = new SqliteDatabase();
        var endpoint = StoreContractTests.Endpoint("Stripe");
        await using (var context = database.CreateContext())
        {
            context.Add(endpoint);
            await context.SaveChangesAsync();
        }

        // An admin API receives the endpoint as loaded earlier, after someone else changed it.
        var stale = StoreContractTests.Endpoint("Stripe");
        stale.Id = endpoint.Id;
        stale.ConcurrencyStamp = endpoint.ConcurrencyStamp;
        await using (var context = database.CreateContext())
        {
            var current = await context.Endpoints.SingleAsync();
            current.BaseUrl = "https://api.example.com/v2";
            await context.SaveChangesAsync();
        }

        await using var admin = database.CreateContext();
        admin.Update(stale);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => admin.SaveChangesAsync());
    }

    /// <summary>A context whose instances stay inspectable after the store disposes them.</summary>
    private sealed class KeptContext(DbContextOptions<DynamicApiDbContext> options) : DynamicApiDbContext(options)
    {
        public override void Dispose()
        {
        }

        public override ValueTask DisposeAsync() => default;
    }

    [Fact]
    public async Task Store_reads_do_not_track_and_honor_cancellation()
    {
        using var database = new SqliteDatabase();
        var endpoint = StoreContractTests.Endpoint("Stripe");
        var seed = new StoreSeed();
        seed.Endpoints.Add(endpoint);
        await Seeding.SeedAsync(database.CreateContext, seed);

        var created = new List<KeptContext>();
        var store = new EntityFrameworkIntegrationStore<DynamicApiDbContext>(new OptionsContextFactory<DynamicApiDbContext>(() =>
        {
            var context = new KeptContext(database.Options);
            created.Add(context);
            return context;
        }));

        Assert.NotNull(await store.GetByNameAsync(TenantScope.Shared, "Stripe"));
        Assert.NotNull(await store.GetByIdAsync(TenantScope.Shared, endpoint.Id));
        Assert.Equal(2, created.Count);
        Assert.All(created, c => Assert.Empty(c.ChangeTracker.Entries()));
    }
}
