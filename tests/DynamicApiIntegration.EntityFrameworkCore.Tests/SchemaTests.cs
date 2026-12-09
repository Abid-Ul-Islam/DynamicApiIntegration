using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Testing;
using Microsoft.EntityFrameworkCore;

namespace DynamicApiIntegration.EntityFrameworkCore.Tests;

/// <summary>A consumer's own context that embeds the tables with a schema and prefix.</summary>
public sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyDynamicApiIntegrationConfigurations(this, schema: "integrations", tablePrefix: "dai_");
}

public class SchemaTests
{
    private static string Normalize(string sql) => string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string SqliteScript()
    {
        using var database = new SqliteDatabase();
        using var context = database.CreateContext();
        return Normalize(context.Database.GenerateCreateScript());
    }

    private static string SqlServerScript<TContext>(Func<DbContextOptions<TContext>, TContext> create)
        where TContext : DbContext
    {
        // Generating the script needs no server.
        using var context = create(new DbContextOptionsBuilder<TContext>().UseSqlServer("Server=unused;Database=unused").Options);
        return Normalize(context.Database.GenerateCreateScript());
    }

    [Fact]
    public void Sqlite_schema_has_the_expected_constraints()
    {
        var sql = SqliteScript();

        // Names are case-insensitive; a null tenant is one scope (second, filtered unique index).
        Assert.Contains("\"Name\" TEXT COLLATE NOCASE NOT NULL", sql, StringComparison.Ordinal);
        Assert.Contains("\"EventName\" TEXT COLLATE NOCASE NOT NULL", sql, StringComparison.Ordinal);
        Assert.Contains("CREATE UNIQUE INDEX \"UX_Endpoints_Tenant_Name\" ON \"Endpoints\" (\"TenantId\", \"Name\");", sql, StringComparison.Ordinal);
        Assert.Contains("CREATE UNIQUE INDEX \"UX_Endpoints_Shared_Name\" ON \"Endpoints\" (\"Name\") WHERE \"TenantId\" IS NULL;", sql, StringComparison.Ordinal);

        // 1:1 auth, subscription names per endpoint, foreign keys.
        Assert.Contains("CREATE UNIQUE INDEX \"UX_EndpointAuths_EndpointId\" ON \"EndpointAuths\" (\"EndpointId\");", sql, StringComparison.Ordinal);
        Assert.Contains("CREATE UNIQUE INDEX \"UX_Subscriptions_EndpointId_Name\" ON \"Subscriptions\" (\"EndpointId\", \"Name\");", sql, StringComparison.Ordinal);
        Assert.Contains("FOREIGN KEY (\"EndpointId\") REFERENCES \"Endpoints\" (\"Id\") ON DELETE CASCADE", sql, StringComparison.Ordinal);
        Assert.Contains("FOREIGN KEY (\"EndpointId\") REFERENCES \"Endpoints\" (\"Id\") ON DELETE RESTRICT", sql, StringComparison.Ordinal);
        Assert.Contains("FOREIGN KEY (\"SubscriptionId\") REFERENCES \"Subscriptions\" (\"Id\") ON DELETE RESTRICT", sql, StringComparison.Ordinal);

        // Trigger lookup and log indexes.
        Assert.Contains("ON \"Triggers\" (\"TenantId\", \"EventName\", \"IsActive\", \"ExecutionOrder\");", sql, StringComparison.Ordinal);
        Assert.Contains("ON \"ExecutionLogs\" (\"ExecutedAtUtc\");", sql, StringComparison.Ordinal);
        Assert.Contains("ON \"ExecutionLogs\" (\"CorrelationId\");", sql, StringComparison.Ordinal);
        Assert.Contains("ON \"ExecutionLogs\" (\"SubscriptionId\", \"ExecutedAtUtc\");", sql, StringComparison.Ordinal);
        Assert.Contains("ON \"ExecutionLogs\" (\"TenantId\", \"ExecutedAtUtc\");", sql, StringComparison.Ordinal);

        // JSON is plain text; dates are sortable integers on SQLite.
        Assert.Contains("\"SuccessConditionJson\" TEXT NULL", sql, StringComparison.Ordinal);
        Assert.Contains("\"ExecutedAtUtc\" INTEGER NOT NULL", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Concurrency_tokens_are_on_every_configuration_entity()
    {
        using var database = new SqliteDatabase();
        using var context = database.CreateContext();
        foreach (var type in new[] { typeof(ApiEndpoint), typeof(EndpointAuth), typeof(ApiSubscription), typeof(ApiTrigger) })
        {
            Assert.True(context.Model.FindEntityType(type)!.FindProperty("ConcurrencyStamp")!.IsConcurrencyToken, type.Name);
        }
    }

    [Fact]
    public void Sql_server_schema_keeps_null_tenants_unique_and_tenant_ids_exact()
    {
        var sql = SqlServerScript<DynamicApiDbContext>(o => new DynamicApiDbContext(o));

        // EF's default "WHERE [TenantId] IS NOT NULL" filter would let two shared endpoints share a name.
        Assert.Contains("CREATE UNIQUE INDEX [UX_Endpoints_Tenant_Name] ON [Endpoints] ([TenantId], [Name]);", sql, StringComparison.Ordinal);
        Assert.Contains("[TenantId] nvarchar(128) COLLATE Latin1_General_BIN2 NULL", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("NOCASE", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Embedded_context_uses_schema_and_prefix()
    {
        var sql = SqlServerScript<ShopContext>(o => new ShopContext(o));

        Assert.Contains("CREATE TABLE [integrations].[dai_Endpoints]", sql, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE [integrations].[dai_EndpointAuths]", sql, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE [integrations].[dai_Subscriptions]", sql, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE [integrations].[dai_Triggers]", sql, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE [integrations].[dai_ExecutionLogs]", sql, StringComparison.Ordinal);
        Assert.Contains("REFERENCES [integrations].[dai_Endpoints] ([Id])", sql, StringComparison.Ordinal);
        Assert.Contains("[UX_dai_Endpoints_Tenant_Name]", sql, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Database_rejects_a_second_auth_record_for_an_endpoint()
    {
        using var database = new SqliteDatabase();
        var endpoint = StoreContractTests.Endpoint("Stripe");
        var seed = new StoreSeed();
        seed.Endpoints.Add(endpoint);
        seed.Auths.Add(StoreContractTests.Auth(endpoint));
        await Seeding.SeedAsync(database.CreateContext, seed);

        await using var context = database.CreateContext();
        context.Add(StoreContractTests.Auth(endpoint));
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        Assert.Contains("UNIQUE constraint failed: EndpointAuths.EndpointId", ex.InnerException?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Retention_query_on_execution_time_runs()
    {
        using var database = new SqliteDatabase();
        await using (var context = database.CreateContext())
        {
            context.AddRange(
                new ApiExecutionLog { Id = Guid.NewGuid(), CorrelationId = "a", HttpMethod = "GET", ExecutedAtUtc = DateTimeOffset.UtcNow.AddDays(-40) },
                new ApiExecutionLog { Id = Guid.NewGuid(), CorrelationId = "b", HttpMethod = "GET", ExecutedAtUtc = DateTimeOffset.UtcNow });
            await context.SaveChangesAsync();
        }

        await using var query = database.CreateContext();
        var cutoff = DateTimeOffset.UtcNow.AddDays(-30);
        Assert.Equal(["a"], await query.ExecutionLogs.Where(l => l.ExecutedAtUtc < cutoff).Select(l => l.CorrelationId).ToListAsync());

        var connection = query.Database.GetDbConnection();
        await using var explain = connection.CreateCommand();
        explain.CommandText = "EXPLAIN QUERY PLAN SELECT \"Id\" FROM \"ExecutionLogs\" WHERE \"ExecutedAtUtc\" < 0";
        await using var reader = await explain.ExecuteReaderAsync();
        var plan = new List<string>();
        while (await reader.ReadAsync())
        {
            plan.Add(reader.GetString(3));
        }

        Assert.Contains(plan, step => step.Contains("USING", StringComparison.Ordinal) && step.Contains("INDEX", StringComparison.Ordinal) && step.Contains("ExecutedAtUtc<", StringComparison.Ordinal));
    }
}
