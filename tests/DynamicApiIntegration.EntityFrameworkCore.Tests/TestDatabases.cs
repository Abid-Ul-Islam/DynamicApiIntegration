using DynamicApiIntegration.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DynamicApiIntegration.EntityFrameworkCore.Tests;

/// <summary>Creates contexts from fixed options.</summary>
internal sealed class OptionsContextFactory<TContext>(Func<TContext> create) : IDbContextFactory<TContext>
    where TContext : DbContext
{
    public TContext CreateDbContext() => create();
}

/// <summary>An in-memory SQLite database that lives as long as this object.</summary>
internal sealed class SqliteDatabase : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    public SqliteDatabase()
    {
        _connection.Open();
        using var context = CreateContext();
        context.Database.EnsureCreated();
    }

    public DbContextOptions<DynamicApiDbContext> Options => new DbContextOptionsBuilder<DynamicApiDbContext>().UseSqlite(_connection).Options;

    public DynamicApiDbContext CreateContext() => new(Options);

    public IDbContextFactory<DynamicApiDbContext> Factory => new OptionsContextFactory<DynamicApiDbContext>(CreateContext);

    public void Dispose() => _connection.Dispose();
}

internal static class Seeding
{
    /// <summary>Saves each record on its own, so the database (not EF's change tracker) enforces the constraints.</summary>
    public static async Task SeedAsync(Func<DbContext> createContext, StoreSeed seed)
    {
        foreach (var entity in seed.Endpoints.Cast<object>().Concat(seed.Auths).Concat(seed.Subscriptions).Concat(seed.Triggers))
        {
            await using var context = createContext();
            context.Add(entity);
            await context.SaveChangesAsync();
        }
    }
}
