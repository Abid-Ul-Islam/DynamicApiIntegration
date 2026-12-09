using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Testing;
using Microsoft.EntityFrameworkCore;

namespace DynamicApiIntegration.EntityFrameworkCore.Tests;

public sealed class SqliteStoreContractTests : StoreContractTests, IDisposable
{
    private readonly SqliteDatabase _database = new();

    protected override async Task<StoreSet> CreateStoresAsync(StoreSeed seed)
    {
        await Seeding.SeedAsync(_database.CreateContext, seed);
        var store = new EntityFrameworkIntegrationStore<DynamicApiDbContext>(_database.Factory);
        return new StoreSet(store, store, store, store, store, ReadLogs);
    }

    private async Task<IReadOnlyList<ApiExecutionLog>> ReadLogs()
    {
        await using var context = _database.CreateContext();
        return await context.ExecutionLogs.AsNoTracking().ToListAsync();
    }

    public void Dispose() => _database.Dispose();
}
