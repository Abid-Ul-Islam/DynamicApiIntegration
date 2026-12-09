using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Testing;

namespace DynamicApiIntegration.Core.Tests.Outbox;

public class InMemoryOutboxStoreContractTests : OutboxStoreContractTests
{
    protected override Task<IOutboxStore> CreateStoreAsync() => Task.FromResult<IOutboxStore>(new InMemoryOutboxStore());

    protected override Task<OutboxSnapshot> ReadAsync(IOutboxStore store)
    {
        var memory = (InMemoryOutboxStore)store;
        return Task.FromResult(new OutboxSnapshot(memory.Messages, memory.Deliveries));
    }
}
