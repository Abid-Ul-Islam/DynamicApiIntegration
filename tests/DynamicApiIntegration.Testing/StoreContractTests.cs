using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Tenancy;

namespace DynamicApiIntegration.Testing;

/// <summary>The configuration to seed a store with.</summary>
public sealed class StoreSeed
{
    /// <summary>Endpoints.</summary>
    public List<ApiEndpoint> Endpoints { get; } = [];

    /// <summary>Auth records.</summary>
    public List<EndpointAuth> Auths { get; } = [];

    /// <summary>Subscriptions.</summary>
    public List<ApiSubscription> Subscriptions { get; } = [];

    /// <summary>Triggers.</summary>
    public List<ApiTrigger> Triggers { get; } = [];
}

/// <summary>The store implementations under test.</summary>
public sealed record StoreSet(
    IEndpointStore Endpoints,
    IEndpointAuthStore Auths,
    ISubscriptionStore Subscriptions,
    ITriggerStore Triggers,
    IExecutionLogStore Logs,
    Func<Task<IReadOnlyList<ApiExecutionLog>>> ReadLogs);

/// <summary>
/// Behavior every store implementation must have (spec: integration-configuration, tenant-isolation).
/// Derive once per implementation and create the stores in <see cref="CreateStoresAsync"/>.
/// </summary>
public abstract class StoreContractTests
{
    /// <summary>Creates stores seeded with <paramref name="seed"/>. Must throw when the seed breaks a uniqueness rule.</summary>
    protected abstract Task<StoreSet> CreateStoresAsync(StoreSeed seed);

    private static readonly TenantScope Acme = TenantScope.For("acme");
    private static readonly TenantScope AcmeWithShared = TenantScope.For("acme", includeShared: true);
    private static readonly TenantScope Globex = TenantScope.For("globex");

    /// <summary>Asserts that seeding fails, letting a skip (the store is unavailable) through instead of counting it as the failure.</summary>
    private async Task AssertRejectedAsync(StoreSeed seed)
    {
        var ex = await Record.ExceptionAsync(() => CreateStoresAsync(seed));
        if (ex is SkipException)
        {
            throw ex;
        }

        Assert.NotNull(ex);
    }

    // ----- Builders ---------------------------------------------------------------------------------------

    /// <summary>Creates an endpoint.</summary>
    public static ApiEndpoint Endpoint(string name, string? tenant = null, bool active = true) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenant,
        Name = name,
        BaseUrl = "https://api.example.com/v1",
        IsActive = active,
        CreatedAtUtc = DateTimeOffset.UnixEpoch,
    };

    /// <summary>Creates a subscription on an endpoint, in the endpoint's tenant.</summary>
    public static ApiSubscription Subscription(ApiEndpoint endpoint, string name, bool active = true) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = endpoint.TenantId,
        EndpointId = endpoint.Id,
        Name = name,
        RelativePath = "/orders",
        HttpMethod = HttpMethodType.Post,
        IsActive = active,
        CreatedAtUtc = DateTimeOffset.UnixEpoch,
    };

    /// <summary>Creates a trigger for a subscription, in the subscription's tenant unless given.</summary>
    public static ApiTrigger Trigger(ApiSubscription subscription, string eventName, string name, int order = 0, bool active = true, string? tenant = null) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenant ?? subscription.TenantId,
        SubscriptionId = subscription.Id,
        EventName = eventName,
        Name = name,
        ExecutionOrder = order,
        IsActive = active,
        CreatedAtUtc = DateTimeOffset.UnixEpoch,
    };

    /// <summary>Creates an auth record for an endpoint.</summary>
    public static EndpointAuth Auth(ApiEndpoint endpoint) => new()
    {
        Id = Guid.NewGuid(),
        EndpointId = endpoint.Id,
        AuthType = AuthType.Bearer,
        BearerToken = "secret-ref",
        ResolveSecretsViaResolver = true,
        CreatedAtUtc = DateTimeOffset.UnixEpoch,
    };

    // ----- Endpoints -------------------------------------------------------------------------------------

    [SkippableFact]
    public async Task Endpoint_lookup_by_id_and_by_name_is_case_insensitive()
    {
        var stripe = Endpoint("Stripe");
        var seed = new StoreSeed();
        seed.Endpoints.Add(stripe);
        var stores = await CreateStoresAsync(seed);

        Assert.Equal("Stripe", (await stores.Endpoints.GetByIdAsync(TenantScope.Shared, stripe.Id))?.Name);
        Assert.Equal(stripe.Id, (await stores.Endpoints.GetByNameAsync(TenantScope.Shared, "STRIPE"))?.Id);
        Assert.Null(await stores.Endpoints.GetByNameAsync(TenantScope.Shared, "Missing"));
        Assert.Null(await stores.Endpoints.GetByIdAsync(TenantScope.Shared, Guid.NewGuid()));
    }

    [SkippableFact]
    public async Task Endpoint_list_filters_active_and_pages_by_name()
    {
        var seed = new StoreSeed();
        seed.Endpoints.AddRange([Endpoint("C"), Endpoint("A"), Endpoint("B", active: false), Endpoint("D")]);
        var stores = await CreateStoresAsync(seed);

        var all = await stores.Endpoints.ListAsync(TenantScope.Shared, new EndpointListQuery());
        Assert.Equal(["A", "B", "C", "D"], all.Select(e => e.Name));

        var activePage = await stores.Endpoints.ListAsync(TenantScope.Shared, new EndpointListQuery(ActiveOnly: true, Skip: 1, Take: 1));
        Assert.Equal(["C"], activePage.Select(e => e.Name));
    }

    [SkippableFact]
    public async Task Duplicate_endpoint_name_in_same_tenant_is_rejected()
    {
        var seed = new StoreSeed();
        seed.Endpoints.AddRange([Endpoint("Stripe", "acme"), Endpoint("STRIPE", "acme")]);
        await AssertRejectedAsync(seed);
    }

    [SkippableFact]
    public async Task Duplicate_shared_endpoint_name_is_rejected()
    {
        var seed = new StoreSeed();
        seed.Endpoints.AddRange([Endpoint("Stripe"), Endpoint("Stripe")]);
        await AssertRejectedAsync(seed);
    }

    [SkippableFact]
    public async Task Same_endpoint_name_in_two_tenants_is_accepted()
    {
        var acme = Endpoint("Stripe", "acme");
        var globex = Endpoint("Stripe", "globex");
        var seed = new StoreSeed();
        seed.Endpoints.AddRange([acme, globex]);
        var stores = await CreateStoresAsync(seed);

        Assert.Equal(acme.Id, (await stores.Endpoints.GetByNameAsync(Acme, "Stripe"))?.Id);
        Assert.Equal(globex.Id, (await stores.Endpoints.GetByNameAsync(Globex, "Stripe"))?.Id);
    }

    // ----- Auth ------------------------------------------------------------------------------------------

    [SkippableFact]
    public async Task Auth_is_found_by_endpoint()
    {
        var endpoint = Endpoint("Stripe");
        var auth = Auth(endpoint);
        var seed = new StoreSeed();
        seed.Endpoints.Add(endpoint);
        seed.Auths.Add(auth);
        var stores = await CreateStoresAsync(seed);

        Assert.Equal(auth.Id, (await stores.Auths.GetByEndpointIdAsync(TenantScope.Shared, endpoint.Id))?.Id);
    }

    [SkippableFact]
    public async Task Second_auth_record_for_an_endpoint_is_rejected()
    {
        var endpoint = Endpoint("Stripe");
        var seed = new StoreSeed();
        seed.Endpoints.Add(endpoint);
        seed.Auths.AddRange([Auth(endpoint), Auth(endpoint)]);
        await AssertRejectedAsync(seed);
    }

    [SkippableFact]
    public async Task Auth_of_another_tenants_endpoint_is_not_visible()
    {
        var globex = Endpoint("Stripe", "globex");
        var seed = new StoreSeed();
        seed.Endpoints.Add(globex);
        seed.Auths.Add(Auth(globex));
        var stores = await CreateStoresAsync(seed);

        Assert.Null(await stores.Auths.GetByEndpointIdAsync(Acme, globex.Id));
    }

    // ----- Subscriptions ---------------------------------------------------------------------------------

    [SkippableFact]
    public async Task Subscription_lookups()
    {
        var endpoint = Endpoint("Stripe");
        var create = Subscription(endpoint, "CreatePayment");
        var refund = Subscription(endpoint, "Refund");
        var inactive = Subscription(endpoint, "Old", active: false);
        var seed = new StoreSeed();
        seed.Endpoints.Add(endpoint);
        seed.Subscriptions.AddRange([refund, create, inactive]);
        var stores = await CreateStoresAsync(seed);

        Assert.Equal("CreatePayment", (await stores.Subscriptions.GetByIdAsync(TenantScope.Shared, create.Id))?.Name);
        Assert.Equal(create.Id, (await stores.Subscriptions.GetByEndpointIdAndNameAsync(TenantScope.Shared, endpoint.Id, "createpayment"))?.Id);
        var active = await stores.Subscriptions.GetActiveByEndpointIdAsync(TenantScope.Shared, endpoint.Id);
        Assert.Equal(["CreatePayment", "Refund"], active.Select(s => s.Name));
    }

    [SkippableFact]
    public async Task Duplicate_subscription_name_on_one_endpoint_is_rejected()
    {
        var endpoint = Endpoint("Stripe");
        var seed = new StoreSeed();
        seed.Endpoints.Add(endpoint);
        seed.Subscriptions.AddRange([Subscription(endpoint, "Sync"), Subscription(endpoint, "Sync")]);
        await AssertRejectedAsync(seed);
    }

    [SkippableFact]
    public async Task Same_subscription_name_under_different_endpoints_is_accepted()
    {
        var a = Endpoint("A");
        var b = Endpoint("B");
        var seed = new StoreSeed();
        seed.Endpoints.AddRange([a, b]);
        seed.Subscriptions.AddRange([Subscription(a, "Sync"), Subscription(b, "Sync")]);
        var stores = await CreateStoresAsync(seed);

        Assert.NotNull(await stores.Subscriptions.GetByEndpointIdAndNameAsync(TenantScope.Shared, a.Id, "Sync"));
        Assert.NotNull(await stores.Subscriptions.GetByEndpointIdAndNameAsync(TenantScope.Shared, b.Id, "Sync"));
    }

    // ----- Triggers --------------------------------------------------------------------------------------

    [SkippableFact]
    public async Task Active_triggers_for_an_event_are_returned_in_execution_order()
    {
        var endpoint = Endpoint("Billing");
        var subscription = Subscription(endpoint, "Notify");
        var seed = new StoreSeed();
        seed.Endpoints.Add(endpoint);
        seed.Subscriptions.Add(subscription);
        seed.Triggers.AddRange([
            Trigger(subscription, "Order.Created", "third", order: 30),
            Trigger(subscription, "Order.Created", "first", order: 10),
            Trigger(subscription, "Order.Created", "second", order: 20),
            Trigger(subscription, "Order.Created", "disabled", order: 0, active: false),
            Trigger(subscription, "Order.Deleted", "other"),
        ]);
        var stores = await CreateStoresAsync(seed);

        var triggers = await stores.Triggers.GetActiveByEventNameAsync(TenantScope.Shared, "order.created");
        Assert.Equal(["first", "second", "third"], triggers.Select(t => t.Name));

        var bySubscription = await stores.Triggers.GetBySubscriptionIdAsync(TenantScope.Shared, subscription.Id);
        Assert.Equal(5, bySubscription.Count);

        var byId = await stores.Triggers.GetByIdAsync(TenantScope.Shared, triggers[0].Id);
        Assert.Equal("first", byId?.Name);
    }

    // ----- Logs ------------------------------------------------------------------------------------------

    [SkippableFact]
    public async Task Execution_log_is_written()
    {
        var stores = await CreateStoresAsync(new StoreSeed());
        var log = new ApiExecutionLog
        {
            Id = Guid.NewGuid(),
            TenantId = "acme",
            CorrelationId = "corr-1",
            HttpMethod = "POST",
            ExecutionMode = ExecutionMode.Shadow,
            ErrorCategory = ErrorCategory.HttpError,
            ExecutedAtUtc = DateTimeOffset.UnixEpoch,
        };

        await stores.Logs.WriteAsync(log);

        var written = Assert.Single(await stores.ReadLogs());
        Assert.Equal(log.Id, written.Id);
        Assert.Equal("acme", written.TenantId);
        Assert.Equal(ErrorCategory.HttpError, written.ErrorCategory);
    }

    // ----- Cancellation ----------------------------------------------------------------------------------

    [SkippableFact]
    public async Task Cancelled_lookups_throw_OperationCanceledException()
    {
        var stores = await CreateStoresAsync(new StoreSeed());
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stores.Endpoints.GetByNameAsync(TenantScope.Shared, "x", cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stores.Endpoints.GetByIdAsync(TenantScope.Shared, Guid.NewGuid(), cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stores.Auths.GetByEndpointIdAsync(TenantScope.Shared, Guid.NewGuid(), cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stores.Subscriptions.GetByIdAsync(TenantScope.Shared, Guid.NewGuid(), cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stores.Triggers.GetActiveByEventNameAsync(TenantScope.Shared, "e", cts.Token));
    }

    // ----- Tenant isolation ------------------------------------------------------------------------------

    [SkippableFact]
    public async Task Event_does_not_cross_tenants()
    {
        var acmeEndpoint = Endpoint("Billing", "acme");
        var globexEndpoint = Endpoint("Billing", "globex");
        var acmeSub = Subscription(acmeEndpoint, "Notify");
        var globexSub = Subscription(globexEndpoint, "Notify");
        var seed = new StoreSeed();
        seed.Endpoints.AddRange([acmeEndpoint, globexEndpoint]);
        seed.Subscriptions.AddRange([acmeSub, globexSub]);
        seed.Triggers.AddRange([Trigger(acmeSub, "Order.Created", "acme"), Trigger(globexSub, "Order.Created", "globex")]);
        var stores = await CreateStoresAsync(seed);

        var triggers = await stores.Triggers.GetActiveByEventNameAsync(Acme, "Order.Created");

        Assert.Equal(["acme"], triggers.Select(t => t.Name));
    }

    [SkippableFact]
    public async Task Tenant_cannot_see_another_tenants_endpoint_by_name()
    {
        var seed = new StoreSeed();
        seed.Endpoints.Add(Endpoint("Stripe", "globex"));
        var stores = await CreateStoresAsync(seed);

        Assert.Null(await stores.Endpoints.GetByNameAsync(Acme, "Stripe"));
        Assert.Null(await stores.Endpoints.GetByNameAsync(AcmeWithShared, "Stripe"));
        Assert.Empty(await stores.Endpoints.ListAsync(Acme, new EndpointListQuery()));
    }

    [SkippableFact]
    public async Task Tenant_cannot_probe_another_tenants_records_by_id()
    {
        var globexEndpoint = Endpoint("Stripe", "globex");
        var globexSub = Subscription(globexEndpoint, "Charge");
        var globexTrigger = Trigger(globexSub, "Order.Created", "t");
        var seed = new StoreSeed();
        seed.Endpoints.Add(globexEndpoint);
        seed.Subscriptions.Add(globexSub);
        seed.Triggers.Add(globexTrigger);
        var stores = await CreateStoresAsync(seed);

        Assert.Null(await stores.Endpoints.GetByIdAsync(AcmeWithShared, globexEndpoint.Id));
        Assert.Null(await stores.Subscriptions.GetByIdAsync(AcmeWithShared, globexSub.Id));
        Assert.Null(await stores.Subscriptions.GetByEndpointIdAndNameAsync(AcmeWithShared, globexEndpoint.Id, "Charge"));
        Assert.Empty(await stores.Subscriptions.GetActiveByEndpointIdAsync(AcmeWithShared, globexEndpoint.Id));
        Assert.Null(await stores.Triggers.GetByIdAsync(AcmeWithShared, globexTrigger.Id));
        Assert.Empty(await stores.Triggers.GetBySubscriptionIdAsync(AcmeWithShared, globexSub.Id));
    }

    [SkippableFact]
    public async Task Untenanted_request_ignores_tenant_records()
    {
        var acmeEndpoint = Endpoint("Billing", "acme");
        var acmeSub = Subscription(acmeEndpoint, "Notify");
        var seed = new StoreSeed();
        seed.Endpoints.Add(acmeEndpoint);
        seed.Subscriptions.Add(acmeSub);
        seed.Triggers.Add(Trigger(acmeSub, "Order.Created", "acme"));
        var stores = await CreateStoresAsync(seed);

        Assert.Empty(await stores.Triggers.GetActiveByEventNameAsync(TenantScope.Shared, "Order.Created"));
        Assert.Empty(await stores.Triggers.GetActiveByEventNameAsync(TenantScope.For(null, includeShared: true), "Order.Created"));
        Assert.Null(await stores.Endpoints.GetByNameAsync(TenantScope.Shared, "Billing"));
    }

    [SkippableFact]
    public async Task Shared_configuration_is_visible_only_when_enabled()
    {
        var analytics = Endpoint("Analytics");
        var analyticsSub = Subscription(analytics, "Track");
        var seed = new StoreSeed();
        seed.Endpoints.Add(analytics);
        seed.Subscriptions.Add(analyticsSub);
        seed.Triggers.Add(Trigger(analyticsSub, "Order.Created", "shared"));
        var stores = await CreateStoresAsync(seed);

        Assert.Empty(await stores.Triggers.GetActiveByEventNameAsync(Acme, "Order.Created"));
        Assert.Null(await stores.Endpoints.GetByNameAsync(Acme, "Analytics"));
        Assert.Null(await stores.Subscriptions.GetByIdAsync(Acme, analyticsSub.Id));

        Assert.Equal(["shared"], (await stores.Triggers.GetActiveByEventNameAsync(AcmeWithShared, "Order.Created")).Select(t => t.Name));
        Assert.Equal(analytics.Id, (await stores.Endpoints.GetByNameAsync(AcmeWithShared, "Analytics"))?.Id);
        Assert.NotNull(await stores.Subscriptions.GetByIdAsync(AcmeWithShared, analyticsSub.Id));
    }

    [SkippableFact]
    public async Task Tenant_endpoint_overrides_shared_endpoint_with_same_name()
    {
        // Both insertion orders, so the result cannot depend on the order a database happens to return rows in.
        var shared = Endpoint("Stripe");
        var acme = Endpoint("Stripe", "acme");
        var acmeFirst = Endpoint("Adyen", "acme");
        var sharedSecond = Endpoint("Adyen");
        var seed = new StoreSeed();
        seed.Endpoints.AddRange([shared, acme, acmeFirst, sharedSecond]);
        var stores = await CreateStoresAsync(seed);

        Assert.Equal(acme.Id, (await stores.Endpoints.GetByNameAsync(AcmeWithShared, "Stripe"))?.Id);
        Assert.Equal(acmeFirst.Id, (await stores.Endpoints.GetByNameAsync(AcmeWithShared, "Adyen"))?.Id);
        Assert.Equal(shared.Id, (await stores.Endpoints.GetByNameAsync(TenantScope.For("globex", includeShared: true), "Stripe"))?.Id);
        Assert.Equal(shared.Id, (await stores.Endpoints.GetByNameAsync(TenantScope.Shared, "Stripe"))?.Id);
    }

    [SkippableFact]
    public async Task Shared_and_tenant_triggers_both_run_for_a_tenant_when_sharing_is_enabled()
    {
        var analytics = Endpoint("Analytics");
        var analyticsSub = Subscription(analytics, "Track");
        var acmeEndpoint = Endpoint("Billing", "acme");
        var acmeSub = Subscription(acmeEndpoint, "Notify");
        var seed = new StoreSeed();
        seed.Endpoints.AddRange([analytics, acmeEndpoint]);
        seed.Subscriptions.AddRange([analyticsSub, acmeSub]);
        seed.Triggers.AddRange([Trigger(analyticsSub, "Order.Created", "shared", order: 2), Trigger(acmeSub, "Order.Created", "acme", order: 1)]);
        var stores = await CreateStoresAsync(seed);

        var triggers = await stores.Triggers.GetActiveByEventNameAsync(AcmeWithShared, "Order.Created");
        Assert.Equal(["acme", "shared"], triggers.Select(t => t.Name));
    }
}
