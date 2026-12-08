using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Testing;

namespace DynamicApiIntegration.Core.Tests.Stores;

public class InMemoryStoreContractTests : StoreContractTests
{
    protected override Task<StoreSet> CreateStoresAsync(StoreSeed seed)
    {
        var store = new InMemoryIntegrationStore();
        seed.Endpoints.ForEach(store.Save);
        seed.Auths.ForEach(store.Save);
        seed.Subscriptions.ForEach(store.Save);
        seed.Triggers.ForEach(store.Save);
        return Task.FromResult(new StoreSet(store, store, store, store, store, () => Task.FromResult(store.Logs)));
    }

    [Fact]
    public void Duplicate_endpoint_name_is_a_configuration_error()
    {
        var store = new InMemoryIntegrationStore();
        store.Save(Endpoint("Stripe"));

        Assert.Throws<EndpointConfigurationException>(() => store.Save(Endpoint("stripe")));
    }
}
