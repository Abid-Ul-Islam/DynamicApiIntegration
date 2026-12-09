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
}
