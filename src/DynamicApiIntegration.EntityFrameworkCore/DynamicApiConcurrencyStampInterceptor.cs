using DynamicApiIntegration.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace DynamicApiIntegration.EntityFrameworkCore;

/// <summary>
/// Gives added and changed configuration entities a new <c>ConcurrencyStamp</c> on every save. The stamp the entity was
/// loaded with stays the original value, so EF rejects the save when someone else changed the row in the meantime.
/// </summary>
public sealed class DynamicApiConcurrencyStampInterceptor : SaveChangesInterceptor
{
    /// <summary>The shared instance (the interceptor holds no state).</summary>
    public static DynamicApiConcurrencyStampInterceptor Instance { get; } = new();

    private DynamicApiConcurrencyStampInterceptor()
    {
    }

    /// <inheritdoc />
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Stamp(eventData.Context);
        return result;
    }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Stamp(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private static void Stamp(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        context.ChangeTracker.DetectChanges();
        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified)
                || entry.Entity is not (ApiEndpoint or EndpointAuth or ApiSubscription or ApiTrigger))
            {
                continue;
            }

            var stamp = entry.Property(nameof(ApiEndpoint.ConcurrencyStamp));
            if (entry.State == EntityState.Modified || (Guid)stamp.CurrentValue! == Guid.Empty)
            {
                stamp.CurrentValue = Guid.NewGuid();
            }
        }
    }
}

/// <summary>Options for contexts that contain the DynamicApiIntegration tables.</summary>
public static class DynamicApiDbContextOptionsExtensions
{
    /// <summary>
    /// Adds <see cref="DynamicApiConcurrencyStampInterceptor"/>, which concurrent-edit detection needs. Required for your
    /// own context when it applies the mappings; <see cref="DynamicApiDbContext"/> adds it itself.
    /// </summary>
    /// <param name="optionsBuilder">The context options.</param>
    /// <returns>The options builder.</returns>
    public static DbContextOptionsBuilder AddDynamicApiConcurrencyStamps(this DbContextOptionsBuilder optionsBuilder)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        return optionsBuilder.AddInterceptors(DynamicApiConcurrencyStampInterceptor.Instance);
    }

    /// <summary>
    /// Includes the transactional outbox tables in <see cref="DynamicApiDbContext"/> (the <c>IncludeOutbox</c> option; off
    /// by default). Your own context calls <see cref="DynamicApiModelBuilderExtensions.ApplyDynamicApiOutboxConfigurations"/>
    /// instead.
    /// </summary>
    /// <param name="optionsBuilder">The context options.</param>
    /// <returns>The options builder.</returns>
    public static DbContextOptionsBuilder IncludeDynamicApiOutbox(this DbContextOptionsBuilder optionsBuilder)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        ((IDbContextOptionsBuilderInfrastructure)optionsBuilder).AddOrUpdateExtension(
            optionsBuilder.Options.FindExtension<DynamicApiOutboxOptionsExtension>() ?? new DynamicApiOutboxOptionsExtension());
        return optionsBuilder;
    }

    /// <inheritdoc cref="IncludeDynamicApiOutbox(DbContextOptionsBuilder)"/>
    public static DbContextOptionsBuilder<TContext> IncludeDynamicApiOutbox<TContext>(this DbContextOptionsBuilder<TContext> optionsBuilder)
        where TContext : DbContext =>
        (DbContextOptionsBuilder<TContext>)IncludeDynamicApiOutbox((DbContextOptionsBuilder)optionsBuilder);
}
