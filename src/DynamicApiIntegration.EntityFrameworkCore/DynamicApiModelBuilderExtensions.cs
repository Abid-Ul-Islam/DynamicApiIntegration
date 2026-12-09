using DynamicApiIntegration.EntityFrameworkCore.Configurations;
using Microsoft.EntityFrameworkCore;

namespace DynamicApiIntegration.EntityFrameworkCore;

/// <summary>Adds the DynamicApiIntegration tables to any <see cref="DbContext"/>.</summary>
public static class DynamicApiModelBuilderExtensions
{
    /// <summary>
    /// Applies the mappings for endpoints, auth records, subscriptions, triggers and execution logs. Call it from your
    /// context's <c>OnModelCreating</c>, and add <see cref="DynamicApiDbContextOptionsExtensions.AddDynamicApiConcurrencyStamps"/>
    /// to the context's options.
    /// </summary>
    /// <param name="modelBuilder">The model builder.</param>
    /// <param name="context">
    /// The context being built (<c>this</c>). Its database provider decides the provider-specific parts: case-insensitive
    /// names on SQLite, case-sensitive tenant ids on SQL Server, and date columns SQLite can compare.
    /// </param>
    /// <param name="schema">Optional schema for the tables, such as <c>integrations</c>. Ignored by SQLite.</param>
    /// <param name="tablePrefix">Optional prefix for the table names, such as <c>dai_</c>.</param>
    /// <returns>The model builder.</returns>
    public static ModelBuilder ApplyDynamicApiIntegrationConfigurations(
        this ModelBuilder modelBuilder, DbContext context, string? schema = null, string? tablePrefix = null)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentNullException.ThrowIfNull(context);

        var settings = new ModelSettings(schema, tablePrefix ?? string.Empty, ModelSettings.ProviderOf(context.Database.ProviderName));
        modelBuilder.ApplyConfiguration(new ApiEndpointConfiguration(settings));
        modelBuilder.ApplyConfiguration(new EndpointAuthConfiguration(settings));
        modelBuilder.ApplyConfiguration(new ApiSubscriptionConfiguration(settings));
        modelBuilder.ApplyConfiguration(new ApiTriggerConfiguration(settings));
        modelBuilder.ApplyConfiguration(new ApiExecutionLogConfiguration(settings));
        return modelBuilder;
    }

    /// <summary>
    /// Applies the mappings for the transactional outbox (<c>OutboxMessages</c> and <c>OutboxDeliveries</c>). They are
    /// not part of <see cref="ApplyDynamicApiIntegrationConfigurations"/>, so contexts that never use the outbox get no
    /// outbox tables. Pass the same schema and prefix as there, and add a migration for the two tables.
    /// </summary>
    /// <param name="modelBuilder">The model builder.</param>
    /// <param name="context">The context being built (<c>this</c>); its provider decides the provider-specific parts.</param>
    /// <param name="schema">Optional schema for the tables. Ignored by SQLite.</param>
    /// <param name="tablePrefix">Optional prefix for the table names.</param>
    /// <returns>The model builder.</returns>
    public static ModelBuilder ApplyDynamicApiOutboxConfigurations(
        this ModelBuilder modelBuilder, DbContext context, string? schema = null, string? tablePrefix = null)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentNullException.ThrowIfNull(context);

        var settings = new ModelSettings(schema, tablePrefix ?? string.Empty, ModelSettings.ProviderOf(context.Database.ProviderName));
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration(settings));
        modelBuilder.ApplyConfiguration(new OutboxDeliveryConfiguration(settings));
        return modelBuilder;
    }
}
