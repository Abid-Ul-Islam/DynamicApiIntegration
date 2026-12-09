using DynamicApiIntegration.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DynamicApiIntegration.EntityFrameworkCore.Configurations;

/// <summary>Maps <see cref="ApiEndpoint"/>.</summary>
internal sealed class ApiEndpointConfiguration(ModelSettings settings) : IEntityTypeConfiguration<ApiEndpoint>
{
    public void Configure(EntityTypeBuilder<ApiEndpoint> builder)
    {
        settings.Table(builder, "Endpoints");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        settings.TenantColumn(builder.Property(e => e.TenantId));
        settings.CaseInsensitive(builder.Property(e => e.Name).HasMaxLength(ModelSettings.NameLength).IsRequired());
        builder.Property(e => e.BaseUrl).HasMaxLength(2048).IsRequired();
        ModelSettings.Enum(builder, e => e.ExecutionMode);
        builder.Property(e => e.Description).HasMaxLength(1000);
        builder.Property(e => e.ConcurrencyStamp).IsConcurrencyToken();
        settings.UniquePerTenant(builder, "Endpoints", nameof(ApiEndpoint.Name));
    }
}

/// <summary>Maps <see cref="EndpointAuth"/>: one record per endpoint, deleted with it.</summary>
internal sealed class EndpointAuthConfiguration(ModelSettings settings) : IEntityTypeConfiguration<EndpointAuth>
{
    public void Configure(EntityTypeBuilder<EndpointAuth> builder)
    {
        settings.Table(builder, "EndpointAuths");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        ModelSettings.Enum(builder, a => a.AuthType);
        builder.Property(a => a.Username).HasMaxLength(512);
        builder.Property(a => a.ApiKeyName).HasMaxLength(256);
        builder.Property(a => a.ConcurrencyStamp).IsConcurrencyToken();
        builder.HasOne<ApiEndpoint>().WithOne().HasForeignKey<EndpointAuth>(a => a.EndpointId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(a => a.EndpointId).IsUnique().HasDatabaseName($"UX_{settings.TablePrefix}EndpointAuths_EndpointId");
    }
}

/// <summary>Maps <see cref="ApiSubscription"/>: names unique per endpoint.</summary>
internal sealed class ApiSubscriptionConfiguration(ModelSettings settings) : IEntityTypeConfiguration<ApiSubscription>
{
    public void Configure(EntityTypeBuilder<ApiSubscription> builder)
    {
        settings.Table(builder, "Subscriptions");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        settings.TenantColumn(builder.Property(s => s.TenantId));
        settings.CaseInsensitive(builder.Property(s => s.Name).HasMaxLength(ModelSettings.NameLength).IsRequired());
        builder.Property(s => s.OutcomeHandlerKey).HasMaxLength(ModelSettings.NameLength);
        builder.Property(s => s.RelativePath).HasMaxLength(2048).IsRequired();
        ModelSettings.Enum(builder, s => s.HttpMethod);
        builder.Property(s => s.ContentType).HasMaxLength(256).IsRequired();
        builder.Property(s => s.ExecutionMode).HasConversion<string>().HasMaxLength(ModelSettings.EnumLength);
        ModelSettings.Enum(builder, s => s.BackoffStrategy);
        builder.Property(s => s.RetryOnStatusCodes).HasMaxLength(256);
        builder.Property(s => s.IdempotencyHeaderName).HasMaxLength(128).IsRequired();
        builder.Property(s => s.SuccessStatusCodes).HasMaxLength(256);
        builder.Property(s => s.ConcurrencyStamp).IsConcurrencyToken();
        builder.HasOne<ApiEndpoint>().WithMany().HasForeignKey(s => s.EndpointId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(s => new { s.EndpointId, s.Name }).IsUnique().HasDatabaseName($"UX_{settings.TablePrefix}Subscriptions_EndpointId_Name");
        builder.HasIndex(s => new { s.TenantId, s.EndpointId }).HasDatabaseName($"IX_{settings.TablePrefix}Subscriptions_TenantId_EndpointId");
    }
}

/// <summary>Maps <see cref="ApiTrigger"/>, indexed for the per-event lookup.</summary>
internal sealed class ApiTriggerConfiguration(ModelSettings settings) : IEntityTypeConfiguration<ApiTrigger>
{
    public void Configure(EntityTypeBuilder<ApiTrigger> builder)
    {
        settings.Table(builder, "Triggers");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedNever();
        settings.TenantColumn(builder.Property(t => t.TenantId));
        settings.CaseInsensitive(builder.Property(t => t.EventName).HasMaxLength(ModelSettings.NameLength).IsRequired());
        builder.Property(t => t.Name).HasMaxLength(ModelSettings.NameLength).IsRequired();
        builder.Property(t => t.Description).HasMaxLength(1000);
        builder.Property(t => t.ConcurrencyStamp).IsConcurrencyToken();
        builder.HasOne<ApiSubscription>().WithMany().HasForeignKey(t => t.SubscriptionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(t => new { t.TenantId, t.EventName, t.IsActive, t.ExecutionOrder }).HasDatabaseName($"IX_{settings.TablePrefix}Triggers_TenantId_EventName_IsActive_ExecutionOrder");
        builder.HasIndex(t => t.SubscriptionId).HasDatabaseName($"IX_{settings.TablePrefix}Triggers_SubscriptionId");
    }
}

/// <summary>Maps <see cref="ApiExecutionLog"/>. No foreign keys: logs outlive the configuration they came from.</summary>
internal sealed class ApiExecutionLogConfiguration(ModelSettings settings) : IEntityTypeConfiguration<ApiExecutionLog>
{
    public void Configure(EntityTypeBuilder<ApiExecutionLog> builder)
    {
        settings.Table(builder, "ExecutionLogs");
        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id).ValueGeneratedNever();
        settings.TenantColumn(builder.Property(l => l.TenantId));
        builder.Property(l => l.TriggerEventName).HasMaxLength(ModelSettings.NameLength);
        builder.Property(l => l.EndpointName).HasMaxLength(ModelSettings.NameLength);
        builder.Property(l => l.SubscriptionName).HasMaxLength(ModelSettings.NameLength);
        ModelSettings.Enum(builder, l => l.ExecutionMode);
        builder.Property(l => l.CorrelationId).HasMaxLength(128).IsRequired();
        builder.Property(l => l.TraceId).HasMaxLength(32);
        builder.Property(l => l.SpanId).HasMaxLength(16);
        builder.Property(l => l.HttpMethod).HasMaxLength(16).IsRequired();
        builder.Property(l => l.ErrorCategory).HasConversion<string>().HasMaxLength(ModelSettings.EnumLength);
        builder.Property(l => l.ConfigurationVersion).HasMaxLength(64);
        var p = settings.TablePrefix;
        builder.HasIndex(l => l.ExecutedAtUtc).HasDatabaseName($"IX_{p}ExecutionLogs_ExecutedAtUtc");
        builder.HasIndex(l => l.CorrelationId).HasDatabaseName($"IX_{p}ExecutionLogs_CorrelationId");
        builder.HasIndex(l => new { l.SubscriptionId, l.ExecutedAtUtc }).HasDatabaseName($"IX_{p}ExecutionLogs_SubscriptionId_ExecutedAtUtc");
        builder.HasIndex(l => new { l.TenantId, l.ExecutedAtUtc }).HasDatabaseName($"IX_{p}ExecutionLogs_TenantId_ExecutedAtUtc");
    }
}
