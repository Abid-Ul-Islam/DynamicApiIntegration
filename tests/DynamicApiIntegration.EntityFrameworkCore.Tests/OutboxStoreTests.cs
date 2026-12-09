using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.Outbox;
using DynamicApiIntegration.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DynamicApiIntegration.EntityFrameworkCore.Tests;

/// <summary>
/// A SQLite database in a temporary file with the outbox tables. Each context opens its own connection, so concurrent
/// workers really run concurrently (WAL journal, busy waits up to the command timeout).
/// </summary>
internal sealed class SqliteOutboxDatabase : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"dai-outbox-{Guid.NewGuid():N}.db");

    public SqliteOutboxDatabase()
    {
        using var context = CreateContext();
        context.Database.EnsureCreated();
        context.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
    }

    public string ConnectionString => $"Data Source={_path};Pooling=False;Default Timeout=30";

    public DbContextOptions<DynamicApiDbContext> Options =>
        new DbContextOptionsBuilder<DynamicApiDbContext>().UseSqlite(ConnectionString).IncludeDynamicApiOutbox().Options;

    public DynamicApiDbContext CreateContext() => new(Options);

    public IDbContextFactory<DynamicApiDbContext> Factory => new OptionsContextFactory<DynamicApiDbContext>(CreateContext);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
        {
            File.Delete(file);
        }
    }
}

/// <summary>The outbox store contract against an EF context; one fresh database per store.</summary>
public abstract class EntityFrameworkOutboxStoreContractTests : OutboxStoreContractTests
{
    private readonly Dictionary<IOutboxStore, Func<DynamicApiDbContext>> _databases = [];

    /// <summary>Creates a fresh database with the outbox tables and returns how to open a context on it.</summary>
    protected abstract Task<Func<DynamicApiDbContext>> CreateDatabaseAsync();

    protected override async Task<IOutboxStore> CreateStoreAsync()
    {
        var create = await CreateDatabaseAsync();
        var store = new EntityFrameworkOutboxStore<DynamicApiDbContext>(new OptionsContextFactory<DynamicApiDbContext>(create));
        _databases[store] = create;
        return store;
    }

    /// <summary>Enqueues through an application context, as a request would, and saves that context.</summary>
    protected override async Task EnqueueAndCommitAsync(IOutboxStore store, OutboxMessage message)
    {
        var create = _databases[store];
        await using var application = create();
        await new EntityFrameworkOutboxStore<DynamicApiDbContext>(new OptionsContextFactory<DynamicApiDbContext>(create), application).EnqueueAsync(message);
        await application.SaveChangesAsync();
    }

    protected override async Task<OutboxSnapshot> ReadAsync(IOutboxStore store)
    {
        await using var context = _databases[store]();
        return new OutboxSnapshot(
            await context.Set<OutboxMessage>().AsNoTracking().OrderBy(m => m.Sequence).ToListAsync(),
            await context.Set<OutboxDelivery>().AsNoTracking().ToListAsync());
    }

    [SkippableFact]
    public async Task Enqueued_message_commits_and_rolls_back_with_the_application_transaction()
    {
        var store = await CreateStoreAsync();
        var create = _databases[store];
        var kept = Message();
        var dropped = Message();

        await using (var application = create())
        {
            var outbox = new EntityFrameworkOutboxStore<DynamicApiDbContext>(new OptionsContextFactory<DynamicApiDbContext>(create), application);
            await using (var transaction = await application.Database.BeginTransactionAsync())
            {
                await outbox.EnqueueAsync(dropped);
                await application.SaveChangesAsync();
                await transaction.RollbackAsync();
            }

            application.ChangeTracker.Clear();
            await using (var transaction = await application.Database.BeginTransactionAsync())
            {
                await outbox.EnqueueAsync(kept);
                await application.SaveChangesAsync();
                await transaction.CommitAsync();
            }
        }

        Assert.Equal([kept.Id], (await ReadAsync(store)).Messages.Select(m => m.Id));
        Assert.Equal([kept.Id], (await store.ClaimPendingMessagesAsync(10, DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1))).Select(m => m.Id));
    }

    [SkippableFact]
    public async Task Enqueue_does_not_save_the_application_context()
    {
        var store = await CreateStoreAsync();
        var create = _databases[store];
        await using var application = create();

        await new EntityFrameworkOutboxStore<DynamicApiDbContext>(new OptionsContextFactory<DynamicApiDbContext>(create), application).EnqueueAsync(Message());

        Assert.Empty((await ReadAsync(store)).Messages);
        Assert.Single(application.ChangeTracker.Entries<OutboxMessage>(), e => e.State == EntityState.Added);
    }

    [SkippableFact]
    public async Task Enqueue_without_an_application_context_names_the_missing_registration()
    {
        var store = await CreateStoreAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => store.EnqueueAsync(Message()));

        Assert.Contains("scoped service", error.Message, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task Two_workers_on_separate_connections_never_claim_a_delivery_twice()
    {
        var store = await CreateStoreAsync();
        var create = _databases[store];
        for (var i = 0; i < 30; i++)
        {
            var message = Message(partitionKey: i % 3 == 0 ? $"order-{i}" : null);
            await EnqueueAndCommitAsync(store, message);
            Assert.True(await store.ExpandAsync(message.Id, [Delivery(message), Delivery(message)], T0));
        }

        var workers = Enumerable.Range(0, 2)
            .Select(w => new EntityFrameworkOutboxStore<DynamicApiDbContext>(new OptionsContextFactory<DynamicApiDbContext>(create)))
            .ToArray();
        var claimed = new List<Guid>[] { [], [] };
        await Task.WhenAll(Enumerable.Range(0, 2).Select(w => Task.Run(async () =>
        {
            for (var round = 0; round < 40; round++)
            {
                foreach (var claim in await workers[w].ClaimAsync(new OutboxClaimRequest { Owner = $"w{w}", NowUtc = T0, LeaseDuration = TimeSpan.FromMinutes(2), MaxCount = 3 }))
                {
                    claimed[w].Add(claim.Delivery.Id);
                    Assert.True(await workers[w].CompleteAsync(new OutboxAttemptOutcome(claim.Delivery.Id, $"w{w}", T0)));
                }
            }
        })));

        var all = claimed[0].Concat(claimed[1]).ToList();
        Assert.Equal(60, all.Count);
        Assert.Equal(60, all.Distinct().Count());
        Assert.All((await ReadAsync(store)).Messages, m => Assert.Equal(OutboxMessageStatus.Completed, m.Status));
    }
}

public sealed class SqliteOutboxStoreContractTests : EntityFrameworkOutboxStoreContractTests, IDisposable
{
    private readonly List<SqliteOutboxDatabase> _databases = [];

    protected override Task<Func<DynamicApiDbContext>> CreateDatabaseAsync()
    {
        var database = new SqliteOutboxDatabase();
        _databases.Add(database);
        return Task.FromResult<Func<DynamicApiDbContext>>(database.CreateContext);
    }

    public void Dispose()
    {
        foreach (var database in _databases)
        {
            database.Dispose();
        }
    }
}

public sealed class SqlServerOutboxStoreContractTests(SqlServerFixture fixture) : EntityFrameworkOutboxStoreContractTests, IClassFixture<SqlServerFixture>
{
    protected override async Task<Func<DynamicApiDbContext>> CreateDatabaseAsync()
    {
        var options = await fixture.CreateDatabaseAsync(includeOutbox: true);
        return () => new DynamicApiDbContext(options);
    }
}
