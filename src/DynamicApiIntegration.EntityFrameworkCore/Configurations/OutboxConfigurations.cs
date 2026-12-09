using DynamicApiIntegration.Core.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DynamicApiIntegration.EntityFrameworkCore.Configurations;

/// <summary>
/// Maps <see cref="OutboxMessage"/>. <see cref="OutboxMessage.Sequence"/> is the identity primary key, because SQLite
/// only generates values for an integer primary key; <see cref="OutboxMessage.Id"/> is a unique alternate key.
/// </summary>
internal sealed class OutboxMessageConfiguration(ModelSettings settings) : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        settings.Table(builder, "OutboxMessages");
        var p = settings.TablePrefix;
        builder.HasKey(m => m.Sequence).HasName($"PK_{p}OutboxMessages");
        builder.Property(m => m.Sequence).ValueGeneratedOnAdd();
        builder.HasAlternateKey(m => m.Id).HasName($"AK_{p}OutboxMessages_Id");
        builder.Property(m => m.Id).ValueGeneratedNever();
        settings.TenantColumn(builder.Property(m => m.TenantId));
        settings.CaseInsensitive(builder.Property(m => m.EventName).HasMaxLength(ModelSettings.NameLength).IsRequired());
        settings.ExactText(builder.Property(m => m.PartitionKey), ModelSettings.NameLength);
        builder.Property(m => m.IdempotencyKey).HasMaxLength(ModelSettings.NameLength);
        builder.Property(m => m.ModeOverride).HasConversion<string>().HasMaxLength(ModelSettings.EnumLength);
        builder.Property(m => m.CorrelationId).HasMaxLength(128);
        builder.Property(m => m.TraceParent).HasMaxLength(64);
        builder.Property(m => m.TraceState).HasMaxLength(512);
        ModelSettings.Enum(builder, m => m.Status);

        // Expansion is conditional on the status the message was read with.
        builder.Property(m => m.Status).IsConcurrencyToken();
        builder.Property(m => m.ExpansionLeaseExpiresAtUtc).IsConcurrencyToken();
        builder.HasIndex(m => new { m.Status, m.Sequence }).HasDatabaseName($"IX_{p}OutboxMessages_Status_Sequence");
        builder.HasIndex(m => new { m.TenantId, m.PartitionKey, m.Sequence }).HasDatabaseName($"IX_{p}OutboxMessages_TenantId_PartitionKey_Sequence");
    }
}

/// <summary>Maps <see cref="OutboxDelivery"/>: one row per message and trigger, deleted with its message.</summary>
internal sealed class OutboxDeliveryConfiguration(ModelSettings settings) : IEntityTypeConfiguration<OutboxDelivery>
{
    public void Configure(EntityTypeBuilder<OutboxDelivery> builder)
    {
        settings.Table(builder, "OutboxDeliveries");
        var p = settings.TablePrefix;
        builder.HasKey(d => d.Id).HasName($"PK_{p}OutboxDeliveries");
        builder.Property(d => d.Id).ValueGeneratedNever();
        ModelSettings.Enum(builder, d => d.Status);
        builder.Property(d => d.LeaseOwner).HasMaxLength(256);
        builder.Property(d => d.LastError).HasMaxLength(2000);

        // Every state change is a conditional update on the state it was read with: a claim, an outcome or a requeue
        // that lost a race affects no row. The attempt count changes on every claim, so two claims never both win.
        builder.Property(d => d.Status).IsConcurrencyToken();
        builder.Property(d => d.AttemptCount).IsConcurrencyToken();
        builder.Property(d => d.LeaseOwner).IsConcurrencyToken();

        builder.HasOne<OutboxMessage>().WithMany().HasForeignKey(d => d.MessageId).HasPrincipalKey(m => m.Id)
            .OnDelete(DeleteBehavior.Cascade).HasConstraintName($"FK_{p}OutboxDeliveries_OutboxMessages_MessageId");
        builder.HasIndex(d => d.MessageId).HasDatabaseName($"IX_{p}OutboxDeliveries_MessageId");
        builder.HasIndex(d => new { d.Status, d.NextAttemptAtUtc }).HasDatabaseName($"IX_{p}OutboxDeliveries_Status_NextAttemptAtUtc");
    }
}
