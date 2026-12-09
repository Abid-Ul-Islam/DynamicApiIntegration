using DynamicApiIntegration.Core.Caching;
using DynamicApiIntegration.Core.Execution;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Validation;
using Microsoft.EntityFrameworkCore;

namespace DemoSite;

/// <summary>
/// What an application's admin screen does: reads and writes endpoints, auth records, subscriptions and triggers.
/// The library only reads these rows; every save here is checked with <see cref="IntegrationConfigurationValidator"/>
/// first, and the configuration cache is cleared afterwards so the change applies at once.
/// </summary>
public static class AdminApi
{
    public static void MapAdminApi(this WebApplication app)
    {
        var admin = app.MapGroup("/api/admin");

        // Enum names and a fresh record of each kind, so new forms start with the library's own defaults.
        admin.MapGet("/meta", () => new
        {
            executionModes = Enum.GetNames<ExecutionMode>(),
            authTypes = Enum.GetNames<AuthType>(),
            httpMethods = Enum.GetNames<HttpMethodType>(),
            backoffStrategies = Enum.GetNames<BackoffStrategy>(),
            defaults = new
            {
                endpoint = new EndpointWithAuth(new ApiEndpoint { IsActive = true }, new EndpointAuth { ResolveSecretsViaResolver = true }),
                subscription = new ApiSubscription { IsActive = true, LogRequestBody = true, LogResponseBody = true },
                trigger = new ApiTrigger { IsActive = true },
            },
        });

        admin.MapGet("/endpoints", async (ShopContext db, CancellationToken ct) =>
        {
            var endpoints = await db.Set<ApiEndpoint>().AsNoTracking().OrderBy(e => e.Name).ToListAsync(ct);
            var auths = await db.Set<EndpointAuth>().AsNoTracking().ToDictionaryAsync(a => a.EndpointId, ct);
            return endpoints.Select(e => new EndpointWithAuth(e, auths.GetValueOrDefault(e.Id)));
        });

        admin.MapGet("/subscriptions", async (ShopContext db, CancellationToken ct) =>
            await db.Set<ApiSubscription>().AsNoTracking().OrderBy(s => s.Name).ToListAsync(ct));

        admin.MapGet("/triggers", async (ShopContext db, CancellationToken ct) =>
            await db.Set<ApiTrigger>().AsNoTracking().OrderBy(t => t.EventName).ThenBy(t => t.ExecutionOrder).ToListAsync(ct));

        admin.MapPost("/endpoints", async (EndpointWithAuth input, ShopContext db, ExecutionOptions options, IDynamicApiConfigurationCache cache, CancellationToken ct) =>
        {
            var validator = new IntegrationConfigurationValidator(options.Validation);
            var endpoint = input.Endpoint;
            var auth = input.Auth ?? new EndpointAuth { AuthType = AuthType.None };
            auth.EndpointId = endpoint.Id;
            var issues = Check(validator.Validate(endpoint), validator.Validate(auth, endpoint));
            if (issues.Errors.Count > 0)
            {
                return Invalid(issues);
            }

            var isNew = Stamp(db, endpoint, endpoint.Id == Guid.Empty, () => endpoint.Id = Guid.NewGuid(), () => endpoint.CreatedAtUtc = DateTimeOffset.UtcNow, () => endpoint.UpdatedAtUtc = DateTimeOffset.UtcNow);
            auth.EndpointId = endpoint.Id;
            Stamp(db, auth, auth.Id == Guid.Empty, () => auth.Id = Guid.NewGuid(), () => auth.CreatedAtUtc = DateTimeOffset.UtcNow, () => auth.UpdatedAtUtc = DateTimeOffset.UtcNow);
            return await SaveAsync(db, cache, issues, isNew, endpoint.Id, ct);
        });

        admin.MapPost("/subscriptions", async (ApiSubscription subscription, ShopContext db, ExecutionOptions options, IDynamicApiConfigurationCache cache, CancellationToken ct) =>
        {
            var endpoint = await db.Set<ApiEndpoint>().AsNoTracking().SingleOrDefaultAsync(e => e.Id == subscription.EndpointId, ct);
            var issues = Check(new IntegrationConfigurationValidator(options.Validation).Validate(subscription, endpoint));
            if (endpoint is null)
            {
                issues.Errors.Add("Choose an endpoint.");
            }

            if (issues.Errors.Count > 0)
            {
                return Invalid(issues);
            }

            var isNew = Stamp(db, subscription, subscription.Id == Guid.Empty, () => subscription.Id = Guid.NewGuid(), () => subscription.CreatedAtUtc = DateTimeOffset.UtcNow, () => subscription.UpdatedAtUtc = DateTimeOffset.UtcNow);
            return await SaveAsync(db, cache, issues, isNew, subscription.Id, ct);
        });

        admin.MapPost("/triggers", async (ApiTrigger trigger, ShopContext db, ExecutionOptions options, IDynamicApiConfigurationCache cache, CancellationToken ct) =>
        {
            var subscription = await db.Set<ApiSubscription>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == trigger.SubscriptionId, ct);
            var issues = Check(new IntegrationConfigurationValidator(options.Validation).Validate(trigger, subscription));
            if (subscription is null)
            {
                issues.Errors.Add("Choose a subscription.");
            }

            if (issues.Errors.Count > 0)
            {
                return Invalid(issues);
            }

            var isNew = Stamp(db, trigger, trigger.Id == Guid.Empty, () => trigger.Id = Guid.NewGuid(), () => trigger.CreatedAtUtc = DateTimeOffset.UtcNow, () => trigger.UpdatedAtUtc = DateTimeOffset.UtcNow);
            return await SaveAsync(db, cache, issues, isNew, trigger.Id, ct);
        });

        admin.MapDelete("/{kind}/{id:guid}", async (string kind, Guid id, ShopContext db, IDynamicApiConfigurationCache cache, CancellationToken ct) =>
        {
            object? entity = kind switch
            {
                "endpoints" => await db.Set<ApiEndpoint>().FindAsync([id], ct),
                "subscriptions" => await db.Set<ApiSubscription>().FindAsync([id], ct),
                "triggers" => await db.Set<ApiTrigger>().FindAsync([id], ct),
                _ => null,
            };
            if (entity is null)
            {
                return Results.NotFound();
            }

            db.Remove(entity);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                return Results.Conflict(new { errors = new[] { kind == "endpoints"
                    ? "This endpoint still has subscriptions. Delete them first."
                    : "This subscription still has triggers. Delete them first." } });
            }

            cache.InvalidateAll();
            return Results.Ok();
        });
    }

    /// <summary>Adds a new record, or attaches an edited one whose concurrency stamp is the one the form loaded.</summary>
    private static bool Stamp(ShopContext db, object entity, bool isNew, Action assignId, Action created, Action updated)
    {
        if (isNew)
        {
            assignId();
            created();
            db.Add(entity);
        }
        else
        {
            updated();
            db.Update(entity);
        }

        return isNew;
    }

    private static async Task<IResult> SaveAsync(ShopContext db, IDynamicApiConfigurationCache cache, Issues issues, bool isNew, Guid id, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new { errors = new[] { "Someone else changed or deleted this record since you opened it. Reload and try again." } });
        }
        catch (DbUpdateException ex)
        {
            return Results.Conflict(new { errors = new[] { "The database refused the change (is the name already used?): " + (ex.InnerException?.Message ?? ex.Message) } });
        }

        cache.InvalidateAll(); // without this, running code sees the change after the cache's 30 s time-to-live
        return Results.Ok(new { id, created = isNew, warnings = issues.Warnings });
    }

    private static Issues Check(params ConfigurationValidationResult[] results) => new(
        results.SelectMany(r => r.Errors).Select(i => $"{i.Field}: {i.Message}").ToList(),
        results.SelectMany(r => r.Warnings).Select(i => $"{i.Field}: {i.Message}").ToList());

    private static IResult Invalid(Issues issues) => Results.BadRequest(new { errors = issues.Errors, warnings = issues.Warnings });

    private sealed record Issues(List<string> Errors, List<string> Warnings);
}

public sealed record EndpointWithAuth(ApiEndpoint Endpoint, EndpointAuth? Auth);
