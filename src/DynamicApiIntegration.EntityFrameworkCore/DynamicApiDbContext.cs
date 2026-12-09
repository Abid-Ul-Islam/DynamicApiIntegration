using DynamicApiIntegration.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace DynamicApiIntegration.EntityFrameworkCore;

/// <summary>
/// A standalone context holding only the DynamicApiIntegration tables. To keep them in your own context instead, call
/// <see cref="DynamicApiModelBuilderExtensions.ApplyDynamicApiIntegrationConfigurations"/> from its <c>OnModelCreating</c>.
/// The outbox tables are included only when the options call
/// <see cref="DynamicApiDbContextOptionsExtensions.IncludeDynamicApiOutbox"/>.
/// </summary>
public class DynamicApiDbContext : DbContext
{
    /// <summary>Creates the context.</summary>
    /// <param name="options">The context options.</param>
    public DynamicApiDbContext(DbContextOptions<DynamicApiDbContext> options)
        : base(options)
    {
    }

    /// <summary>Creates a derived context.</summary>
    /// <param name="options">The derived context's options.</param>
    protected DynamicApiDbContext(DbContextOptions options)
        : base(options)
    {
    }

    /// <summary>Endpoints.</summary>
    public DbSet<ApiEndpoint> Endpoints => Set<ApiEndpoint>();

    /// <summary>Authentication records, one per endpoint.</summary>
    public DbSet<EndpointAuth> EndpointAuths => Set<EndpointAuth>();

    /// <summary>Subscriptions.</summary>
    public DbSet<ApiSubscription> Subscriptions => Set<ApiSubscription>();

    /// <summary>Event triggers.</summary>
    public DbSet<ApiTrigger> Triggers => Set<ApiTrigger>();

    /// <summary>Execution logs.</summary>
    public DbSet<ApiExecutionLog> ExecutionLogs => Set<ApiExecutionLog>();

    /// <inheritdoc />
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        var interceptors = optionsBuilder.Options.FindExtension<CoreOptionsExtension>()?.Interceptors;
        if (interceptors is null || !interceptors.Contains(DynamicApiConcurrencyStampInterceptor.Instance))
        {
            optionsBuilder.AddDynamicApiConcurrencyStamps();
        }
    }

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyDynamicApiIntegrationConfigurations(this);
        if (this.GetService<IDbContextOptions>().FindExtension<DynamicApiOutboxOptionsExtension>() is not null)
        {
            modelBuilder.ApplyDynamicApiOutboxConfigurations(this);
        }
    }
}
