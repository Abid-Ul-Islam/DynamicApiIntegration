using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DynamicApiIntegration.EntityFrameworkCore;

/// <summary>Registers the EF Core stores.</summary>
public static class DynamicApiEntityFrameworkBuilderExtensions
{
    /// <summary>
    /// Uses the EF Core stores with <see cref="DynamicApiDbContext"/>. Register the context with
    /// <c>services.AddDbContextFactory&lt;DynamicApiDbContext&gt;(...)</c>.
    /// </summary>
    /// <param name="builder">The DynamicApiIntegration builder.</param>
    /// <returns>The builder.</returns>
    public static DynamicApiBuilder AddDynamicApiEntityFrameworkStores(this DynamicApiBuilder builder) =>
        builder.AddDynamicApiEntityFrameworkStores<DynamicApiDbContext>();

    /// <summary>
    /// Uses the EF Core stores with your own context, which must apply
    /// <see cref="DynamicApiModelBuilderExtensions.ApplyDynamicApiIntegrationConfigurations"/>, add
    /// <see cref="DynamicApiDbContextOptionsExtensions.AddDynamicApiConcurrencyStamps"/> to its options, and be registered
    /// with <c>services.AddDbContextFactory&lt;TContext&gt;(...)</c>. Start-up fails if any of these is missing. With the
    /// outbox enabled (<c>AddDynamicApiOutbox()</c>), the context must also apply
    /// <see cref="DynamicApiModelBuilderExtensions.ApplyDynamicApiOutboxConfigurations"/>, and start-up checks that too.
    /// </summary>
    /// <typeparam name="TContext">The context holding the DynamicApiIntegration tables.</typeparam>
    /// <param name="builder">The DynamicApiIntegration builder.</param>
    /// <returns>The builder.</returns>
    public static DynamicApiBuilder AddDynamicApiEntityFrameworkStores<TContext>(this DynamicApiBuilder builder)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.UseStore<EntityFrameworkIntegrationStore<TContext>>();
        builder.Services.TryAddScoped<IOutboxStore>(sp => new EntityFrameworkOutboxStore<TContext>(
            sp.GetRequiredService<IDbContextFactory<TContext>>(), sp.GetService<TContext>()));
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Hosting.IHostedService, EntityFrameworkStartupValidator<TContext>>());
        return builder;
    }
}
