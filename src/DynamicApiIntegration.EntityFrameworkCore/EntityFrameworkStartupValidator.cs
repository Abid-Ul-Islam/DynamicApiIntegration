using DynamicApiIntegration.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DynamicApiIntegration.EntityFrameworkCore;

/// <summary>Stops start-up when the EF context cannot serve the stores correctly.</summary>
/// <typeparam name="TContext">The context used by the stores.</typeparam>
internal sealed class EntityFrameworkStartupValidator<TContext>(IServiceProvider services) : IHostedService
    where TContext : DbContext
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var name = typeof(TContext).Name;
        var factory = services.GetService<IDbContextFactory<TContext>>()
            ?? throw new InvalidOperationException(
                $"DynamicApiIntegration is misconfigured: no IDbContextFactory<{name}> is registered. Register the context with services.AddDbContextFactory<{name}>(...).");

        var context = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            Validate(context, name);
        }
    }

    private static void Validate(TContext context, string name)
    {
        var errors = new List<string>();
        if (context.Model.FindEntityType(typeof(ApiEndpoint)) is null)
        {
            errors.Add($"{name} does not contain the DynamicApiIntegration tables. Call modelBuilder.ApplyDynamicApiIntegrationConfigurations(this) in its OnModelCreating.");
        }

        var interceptors = context.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.Interceptors;
        if (interceptors is null || !interceptors.Contains(DynamicApiConcurrencyStampInterceptor.Instance))
        {
            errors.Add($"{name} does not detect concurrent configuration edits. Call optionsBuilder.AddDynamicApiConcurrencyStamps() when configuring it.");
        }

        if (errors.Count > 0)
        {
            throw new InvalidOperationException("DynamicApiIntegration is misconfigured:" + Environment.NewLine + string.Join(Environment.NewLine, errors.Select(e => " - " + e)));
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
