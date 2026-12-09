using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.Caching;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Tenancy;
using DynamicApiIntegration.Testing;
using Microsoft.Extensions.Time.Testing;

namespace DynamicApiIntegration.Core.Tests.Caching;

public class ConfigurationCacheTests
{
    private readonly FakeTimeProvider _time = new();
    private readonly InMemoryIntegrationStore _inner = new();
    private readonly DynamicApiConfigurationCache _cache;

    public ConfigurationCacheTests()
    {
        _cache = new DynamicApiConfigurationCache(new ConfigurationCacheOptions { TimeToLive = TimeSpan.FromSeconds(30) }, _time);
    }

    [Fact]
    public async Task Kill_switch_propagates_within_ttl()
    {
        var endpoint = StoreContractTests.Endpoint("Stripe");
        _inner.Save(endpoint);
        IEndpointStore cached = new CachingEndpointStore(_inner, _cache);

        Assert.True((await cached.GetByNameAsync(TenantScope.Shared, "Stripe"))!.IsActive);

        endpoint.IsActive = false;
        _inner.Save(endpoint);

        _time.Advance(TimeSpan.FromSeconds(29));
        Assert.True((await cached.GetByNameAsync(TenantScope.Shared, "Stripe"))!.IsActive);

        _time.Advance(TimeSpan.FromSeconds(1.001));
        Assert.False((await cached.GetByNameAsync(TenantScope.Shared, "Stripe"))!.IsActive);
    }

    [Fact]
    public async Task Explicit_invalidation_takes_effect_immediately()
    {
        var endpoint = StoreContractTests.Endpoint("Stripe");
        var subscription = StoreContractTests.Subscription(endpoint, "Charge");
        _inner.Save(endpoint);
        _inner.Save(subscription);
        ISubscriptionStore cached = new CachingSubscriptionStore(_inner, _cache);
        Assert.Equal("/orders", (await cached.GetByIdAsync(TenantScope.Shared, subscription.Id))!.RelativePath);

        subscription.RelativePath = "/v2/orders";
        _inner.Save(subscription);
        Assert.Equal("/orders", (await cached.GetByIdAsync(TenantScope.Shared, subscription.Id))!.RelativePath);

        _cache.InvalidateAll();
        Assert.Equal("/v2/orders", (await cached.GetByIdAsync(TenantScope.Shared, subscription.Id))!.RelativePath);
    }

    [Fact]
    public async Task Entries_are_kept_per_tenant()
    {
        _inner.Save(StoreContractTests.Endpoint("Stripe", "acme"));
        IEndpointStore cached = new CachingEndpointStore(_inner, _cache);

        Assert.NotNull(await cached.GetByNameAsync(TenantScope.For("acme"), "Stripe"));
        Assert.Null(await cached.GetByNameAsync(TenantScope.For("globex"), "Stripe"));
        Assert.Null(await cached.GetByNameAsync(TenantScope.Shared, "Stripe"));
    }

    [Fact]
    public async Task Invalidating_a_tenant_leaves_other_tenants_cached()
    {
        var acme = StoreContractTests.Endpoint("Stripe", "acme");
        var globex = StoreContractTests.Endpoint("Stripe", "globex");
        _inner.Save(acme);
        _inner.Save(globex);
        IEndpointStore cached = new CachingEndpointStore(_inner, _cache);
        await cached.GetByNameAsync(TenantScope.For("acme"), "Stripe");
        await cached.GetByNameAsync(TenantScope.For("globex"), "Stripe");

        acme.BaseUrl = "https://acme.example.com";
        globex.BaseUrl = "https://globex.example.com";
        _inner.Save(acme);
        _inner.Save(globex);
        _cache.InvalidateTenant("acme");

        Assert.Equal("https://acme.example.com", (await cached.GetByNameAsync(TenantScope.For("acme"), "Stripe"))!.BaseUrl);
        Assert.Equal("https://api.example.com/v1", (await cached.GetByNameAsync(TenantScope.For("globex"), "Stripe"))!.BaseUrl);
    }

    [Fact]
    public async Task Invalidating_shared_configuration_drops_entries_of_tenants_that_include_it()
    {
        var shared = StoreContractTests.Endpoint("Analytics");
        _inner.Save(shared);
        IEndpointStore cached = new CachingEndpointStore(_inner, _cache);
        var acmeWithShared = TenantScope.For("acme", includeShared: true);
        await cached.GetByNameAsync(acmeWithShared, "Analytics");

        shared.IsActive = false;
        _inner.Save(shared);
        _cache.InvalidateTenant(null);

        Assert.False((await cached.GetByNameAsync(acmeWithShared, "Analytics"))!.IsActive);
    }

    [Fact]
    public async Task Not_found_results_are_not_cached()
    {
        IEndpointStore cached = new CachingEndpointStore(_inner, _cache);
        Assert.Null(await cached.GetByNameAsync(TenantScope.Shared, "Stripe"));

        _inner.Save(StoreContractTests.Endpoint("Stripe"));

        Assert.NotNull(await cached.GetByNameAsync(TenantScope.Shared, "Stripe"));
    }

    [Fact]
    public async Task Name_lookups_share_an_entry_regardless_of_case()
    {
        var endpoint = StoreContractTests.Endpoint("Stripe");
        _inner.Save(endpoint);
        IEndpointStore cached = new CachingEndpointStore(_inner, _cache);
        await cached.GetByNameAsync(TenantScope.Shared, "stripe");

        endpoint.IsActive = false;
        _inner.Save(endpoint);

        Assert.True((await cached.GetByNameAsync(TenantScope.Shared, "STRIPE"))!.IsActive);
    }

    [Fact]
    public async Task A_load_racing_with_invalidation_is_not_cached()
    {
        var endpoint = StoreContractTests.Endpoint("Stripe");
        var calls = 0;

        Task<ApiEndpoint?> Load(CancellationToken ct)
        {
            calls++;
            if (calls == 1)
            {
                _cache.InvalidateAll(); // configuration changed while this load was in flight
            }

            return Task.FromResult<ApiEndpoint?>(endpoint);
        }

        await _cache.GetOrLoadAsync(TenantScope.Shared, "k", "v", Load, CancellationToken.None);
        await _cache.GetOrLoadAsync(TenantScope.Shared, "k", "v", Load, CancellationToken.None);

        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Zero_ttl_disables_caching()
    {
        var cache = new DynamicApiConfigurationCache(new ConfigurationCacheOptions { TimeToLive = TimeSpan.Zero }, _time);
        var endpoint = StoreContractTests.Endpoint("Stripe");
        _inner.Save(endpoint);
        IEndpointStore cached = new CachingEndpointStore(_inner, cache);
        await cached.GetByNameAsync(TenantScope.Shared, "Stripe");

        endpoint.IsActive = false;
        _inner.Save(endpoint);

        Assert.False((await cached.GetByNameAsync(TenantScope.Shared, "Stripe"))!.IsActive);
    }

    [Fact]
    public async Task Event_trigger_lists_are_cached_including_empty_lists()
    {
        var endpoint = StoreContractTests.Endpoint("Billing");
        var subscription = StoreContractTests.Subscription(endpoint, "Notify");
        _inner.Save(endpoint);
        _inner.Save(subscription);
        ITriggerStore cached = new CachingTriggerStore(_inner, _cache);
        Assert.Empty(await cached.GetActiveByEventNameAsync(TenantScope.Shared, "Order.Created"));

        _inner.Save(StoreContractTests.Trigger(subscription, "Order.Created", "t"));
        Assert.Empty(await cached.GetActiveByEventNameAsync(TenantScope.Shared, "Order.Created"));

        _time.Advance(TimeSpan.FromSeconds(31));
        Assert.Single(await cached.GetActiveByEventNameAsync(TenantScope.Shared, "order.created"));
    }

    [Fact]
    public async Task Cached_stores_pass_the_store_contract_through()
    {
        var cancelled = new CancellationToken(canceled: true);
        IEndpointStore cached = new CachingEndpointStore(_inner, _cache);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cached.GetByNameAsync(TenantScope.Shared, "x", cancelled));
    }

    [Fact]
    public async Task A_full_cache_stops_caching_new_results()
    {
        var cache = new DynamicApiConfigurationCache(new ConfigurationCacheOptions { TimeToLive = TimeSpan.FromSeconds(30), MaxEntries = 1 }, _time);
        var stripe = StoreContractTests.Endpoint("Stripe");
        var adyen = StoreContractTests.Endpoint("Adyen");
        _inner.Save(stripe);
        _inner.Save(adyen);
        IEndpointStore cached = new CachingEndpointStore(_inner, cache);
        await cached.GetByNameAsync(TenantScope.Shared, "Stripe");
        await cached.GetByNameAsync(TenantScope.Shared, "Adyen");

        stripe.IsActive = false;
        adyen.IsActive = false;
        _inner.Save(stripe);
        _inner.Save(adyen);

        Assert.True((await cached.GetByNameAsync(TenantScope.Shared, "Stripe"))!.IsActive);
        Assert.False((await cached.GetByNameAsync(TenantScope.Shared, "Adyen"))!.IsActive);

        // Once the cached entry expires, the room it held is used again.
        _time.Advance(TimeSpan.FromSeconds(31));
        await cached.GetByNameAsync(TenantScope.Shared, "Adyen");
        adyen.IsActive = true;
        _inner.Save(adyen);
        Assert.False((await cached.GetByNameAsync(TenantScope.Shared, "Adyen"))!.IsActive);
    }
}
