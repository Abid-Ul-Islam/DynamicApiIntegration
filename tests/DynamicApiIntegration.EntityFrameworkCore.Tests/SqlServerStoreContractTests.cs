using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Testcontainers.MsSql;

namespace DynamicApiIntegration.EntityFrameworkCore.Tests;

/// <summary>
/// One SQL Server container for the test class. When Docker is not available the tests are skipped, unless the
/// environment variable DYNAMICAPI_REQUIRE_SQLSERVER is "1" (set it in CI), in which case they fail.
/// </summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    private MsSqlContainer? _container;

    public string? ConnectionString { get; private set; }

    public string? UnavailableReason { get; private set; }

    public async Task InitializeAsync()
    {
        try
        {
            _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
            await _container.StartAsync();
            ConnectionString = _container.GetConnectionString();
        }
        catch (Exception ex) when (Environment.GetEnvironmentVariable("DYNAMICAPI_REQUIRE_SQLSERVER") != "1")
        {
            UnavailableReason = $"SQL Server container unavailable ({ex.GetType().Name}: {ex.Message.Split('\n')[0]})";
        }
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    /// <summary>Creates a fresh database and returns options for it.</summary>
    public async Task<DbContextOptions<DynamicApiDbContext>> CreateDatabaseAsync(bool includeOutbox = false)
    {
        Skip.If(UnavailableReason is not null, UnavailableReason);
        var builder = new SqlConnectionStringBuilder(ConnectionString) { InitialCatalog = "dai_" + Guid.NewGuid().ToString("N") };
        var optionsBuilder = new DbContextOptionsBuilder<DynamicApiDbContext>().UseSqlServer(builder.ConnectionString);
        if (includeOutbox)
        {
            optionsBuilder.IncludeDynamicApiOutbox();
        }

        var options = optionsBuilder.Options;
        await using var context = new DynamicApiDbContext(options);
        await context.Database.EnsureCreatedAsync();
        return options;
    }
}

public sealed class SqlServerStoreContractTests(SqlServerFixture fixture) : StoreContractTests, IClassFixture<SqlServerFixture>
{
    protected override async Task<StoreSet> CreateStoresAsync(StoreSeed seed)
    {
        var options = await fixture.CreateDatabaseAsync();
        await Seeding.SeedAsync(() => new DynamicApiDbContext(options), seed);
        var store = new EntityFrameworkIntegrationStore<DynamicApiDbContext>(new OptionsContextFactory<DynamicApiDbContext>(() => new DynamicApiDbContext(options)));
        return new StoreSet(store, store, store, store, store, async () =>
        {
            await using var context = new DynamicApiDbContext(options);
            return await context.ExecutionLogs.AsNoTracking().ToListAsync();
        });
    }

    [SkippableFact]
    public async Task Second_save_of_a_concurrently_edited_subscription_fails()
    {
        var options = await fixture.CreateDatabaseAsync();
        await ConcurrencyTests.AssertSecondSaveFailsAsync(() => new DynamicApiDbContext(options));
    }
}
