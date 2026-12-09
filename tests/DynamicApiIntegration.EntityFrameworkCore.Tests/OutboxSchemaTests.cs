using DynamicApiIntegration.Core.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace DynamicApiIntegration.EntityFrameworkCore.Tests;

/// <summary>A consumer's own context that opts in to the outbox with a schema and prefix.</summary>
public sealed class ShopOutboxContext(DbContextOptions<ShopOutboxContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyDynamicApiIntegrationConfigurations(this, schema: "integrations", tablePrefix: "dai_");
        modelBuilder.ApplyDynamicApiOutboxConfigurations(this, schema: "integrations", tablePrefix: "dai_");
    }
}

public class OutboxSchemaTests
{
    private const string SqlServer = "Server=unused;Database=unused";

    /// <summary>The operations of an initial migration for the context's model, as <c>dotnet ef migrations add</c> diffs it.</summary>
    private static IReadOnlyList<MigrationOperation> InitialMigration(DbContext context) =>
        context.GetService<IMigrationsModelDiffer>().GetDifferences(null, context.GetService<IDesignTimeModel>().Model.GetRelationalModel());

    private static string[] Tables(IEnumerable<MigrationOperation> operations) =>
        operations.OfType<CreateTableOperation>().Select(t => t.Name).Order().ToArray();

    [Fact]
    public void Migration_without_the_opt_in_has_no_outbox_tables()
    {
        using var context = new DynamicApiDbContext(new DbContextOptionsBuilder<DynamicApiDbContext>().UseSqlServer(SqlServer).Options);

        var operations = InitialMigration(context);

        Assert.Equal(["EndpointAuths", "Endpoints", "ExecutionLogs", "Subscriptions", "Triggers"], Tables(operations));
        Assert.Null(context.Model.FindEntityType(typeof(OutboxMessage)));
        Assert.Null(context.Model.FindEntityType(typeof(OutboxDelivery)));
    }

    [Fact]
    public void Migration_with_the_opt_in_has_the_outbox_tables_and_indexes()
    {
        using var context = new DynamicApiDbContext(new DbContextOptionsBuilder<DynamicApiDbContext>().UseSqlServer(SqlServer).IncludeDynamicApiOutbox().Options);

        var operations = InitialMigration(context);

        Assert.Contains("OutboxMessages", Tables(operations));
        Assert.Contains("OutboxDeliveries", Tables(operations));
        var indexes = operations.OfType<CreateIndexOperation>().ToDictionary(i => i.Name, i => (i.Table, Columns: string.Join(',', i.Columns)));
        Assert.Equal(("OutboxDeliveries", "Status,NextAttemptAtUtc"), indexes["IX_OutboxDeliveries_Status_NextAttemptAtUtc"]);
        Assert.Equal(("OutboxMessages", "TenantId,PartitionKey,Sequence"), indexes["IX_OutboxMessages_TenantId_PartitionKey_Sequence"]);
        Assert.Equal(("OutboxDeliveries", "MessageId"), indexes["IX_OutboxDeliveries_MessageId"]);

        var sql = string.Join(' ', context.Database.GenerateCreateScript().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("[Sequence] bigint NOT NULL IDENTITY", sql, StringComparison.Ordinal);
        Assert.Contains("CONSTRAINT [AK_OutboxMessages_Id] UNIQUE ([Id])", sql, StringComparison.Ordinal);
        Assert.Contains("[PartitionKey] nvarchar(200) COLLATE Latin1_General_BIN2 NULL", sql, StringComparison.Ordinal);
        Assert.Contains("REFERENCES [OutboxMessages] ([Id]) ON DELETE CASCADE", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Contexts_with_and_without_the_opt_in_keep_separate_models()
    {
        using var with = new DynamicApiDbContext(new DbContextOptionsBuilder<DynamicApiDbContext>().UseSqlServer(SqlServer).IncludeDynamicApiOutbox().Options);
        using var without = new DynamicApiDbContext(new DbContextOptionsBuilder<DynamicApiDbContext>().UseSqlServer(SqlServer).Options);

        Assert.NotNull(with.Model.FindEntityType(typeof(OutboxMessage)));
        Assert.Null(without.Model.FindEntityType(typeof(OutboxMessage)));
    }

    [Fact]
    public void Own_context_gets_the_outbox_tables_with_its_schema_and_prefix()
    {
        using var context = new ShopOutboxContext(new DbContextOptionsBuilder<ShopOutboxContext>().UseSqlServer(SqlServer).Options);

        var tables = InitialMigration(context).OfType<CreateTableOperation>().Select(t => $"{t.Schema}.{t.Name}").ToArray();

        Assert.Contains("integrations.dai_OutboxMessages", tables);
        Assert.Contains("integrations.dai_OutboxDeliveries", tables);
        Assert.Contains(InitialMigration(context).OfType<CreateIndexOperation>(), i => i.Name == "IX_dai_OutboxDeliveries_Status_NextAttemptAtUtc");
    }

    [Fact]
    public void Sqlite_generates_the_sequence_and_compares_partition_keys_exactly()
    {
        using var database = new SqliteOutboxDatabase();
        using var context = database.CreateContext();

        var sql = string.Join(' ', context.Database.GenerateCreateScript().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains("\"Sequence\" INTEGER NOT NULL CONSTRAINT \"PK_OutboxMessages\" PRIMARY KEY AUTOINCREMENT", sql, StringComparison.Ordinal);
        Assert.Contains("\"EventName\" TEXT COLLATE NOCASE NOT NULL", sql, StringComparison.Ordinal);
        Assert.Contains("\"PartitionKey\" TEXT NULL", sql, StringComparison.Ordinal);
    }
}
