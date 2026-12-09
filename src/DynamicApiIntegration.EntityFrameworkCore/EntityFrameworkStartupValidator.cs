using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Outbox;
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

        var outbox = services.GetService<OutboxOptions>() is not null;
        var context = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            Validate(context, name, outbox);
        }
    }

    private void Validate(TContext context, string name, bool outbox)
    {
        var errors = new List<string>();
        if (outbox && (context.Model.FindEntityType(typeof(OutboxMessage)) is null || context.Model.FindEntityType(typeof(OutboxDelivery)) is null))
        {
            errors.Add(context is DynamicApiDbContext
                ? $"The outbox is enabled but {name} does not contain the outbox tables. Call optionsBuilder.IncludeDynamicApiOutbox() when configuring it, and add a migration for the tables."
                : $"The outbox is enabled but {name} does not contain the outbox tables. Call modelBuilder.ApplyDynamicApiOutboxConfigurations(this) in its OnModelCreating, and add a migration for the tables.");
        }

        if (outbox)
        {
            using var scope = services.CreateScope();
            if (scope.ServiceProvider.GetService<TContext>() is null)
            {
                errors.Add($"The outbox is enabled but no scoped {name} is registered, so messages cannot join the application's transaction. Register it with services.AddDbContextFactory<{name}>(...) or services.AddDbContext<{name}>(...).");
            }
        }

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
