using System.Text.Json;
using System.Text.Json.Serialization;
using DemoSite;
using DynamicApiIntegration.Core.Abstractions;
using DynamicApiIntegration.Core.Caching;
using DynamicApiIntegration.Core.DependencyInjection;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Outbox;
using DynamicApiIntegration.Core.Triggers;
using DynamicApiIntegration.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
var partnerBaseUrl = (builder.Configuration["Urls"] ?? "http://localhost:5080").Split(';')[0].TrimEnd('/') + "/partner";
var dataFolder = builder.Environment.ContentRootPath;

builder.Services.AddDbContextFactory<ShopContext>(o => o
    .UseSqlite($"Data Source={Path.Combine(dataFolder, "demo.db")};Default Timeout=30")
    .AddDynamicApiConcurrencyStamps()
    .IncludeDynamicApiOutbox());

// Sensitive outbox tokens are encrypted with Data Protection; every worker must share these keys.
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataFolder, "keys")));

// Bad request bodies (for example text in a number field) throw, so the middleware below can say what was wrong.
builder.Services.Configure<Microsoft.AspNetCore.Routing.RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSingleton<PartnerSimulator>();
builder.Services.AddSingleton<ActivityFeed>();
builder.Services
    .AddDynamicApiIntegration(o =>
    {
        // The partner runs on localhost over http, which the secure defaults refuse.
        o.OutboundSafety.InsecureHttpHosts.Add("localhost");
        o.OutboundSafety.AllowedInternalRanges.Add("127.0.0.0/8");
        o.OutboundSafety.AllowedInternalRanges.Add("::1/128");

        // The outbox below retries within seconds, so the circuit must reopen faster than the 30 s default,
        // or every retry lands while it is still open and nothing reaches the partner.
        o.Resilience.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(5);
    })
    .AddDynamicApiEntityFrameworkStores<ShopContext>()
    .AddOutcomeHandler<DemoOutcomeHandler>(DemoData.HandlerKey)
    .AddDynamicApiOutbox(o =>
    {
        // Short delays so retries and dead letters show up within seconds.
        o.PollingInterval = TimeSpan.FromMilliseconds(250);
        o.MaxIdlePollingInterval = TimeSpan.FromSeconds(1);
        o.RetryBaseDelay = TimeSpan.FromSeconds(2);
        o.RetryMaxDelay = TimeSpan.FromSeconds(8);
        o.MaxAttempts = 4;
    });

var app = builder.Build();

if (!File.Exists(Path.Combine(dataFolder, "demo.db")))
{
    await DemoData.ResetAsync(app.Services.GetRequiredService<IDbContextFactory<ShopContext>>(), partnerBaseUrl);
}

app.Use(async (context, next) =>
{
    try
    {
        await next(context);
    }
    catch (BadHttpRequestException ex) when (!context.Response.HasStarted)
    {
        var detail = ex.InnerException is JsonException json ? $"{json.Message}" : ex.Message;
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new { errors = new[] { "The request could not be read: " + detail } });
    }
});

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapAdminApi();

// ----- Run: what application code does with the configuration ----------------------------------------------------------
app.MapPost("/api/run/execute", async (RunExecute input, IApiExecutionEngine engine, CancellationToken ct) =>
{
    var result = await engine.ExecuteAsync(new ExecutionRequest
    {
        EndpointName = input.EndpointName,
        SubscriptionName = input.SubscriptionName,
        TenantId = Blank(input.TenantId),
        Tokens = Tokens(input.Tokens),
        SensitiveTokens = input.SensitiveTokens ?? [],
        ModeOverride = input.ModeOverride,
        IdempotencyKey = Blank(input.IdempotencyKey),
    }, ct);
    return Results.Ok(Summarize(result));
});

app.MapPost("/api/run/publish", async (RunEvent input, IApiEventDispatcher events, CancellationToken ct) =>
{
    var dispatch = await events.PublishAsync(new EventPublishRequest
    {
        EventName = input.EventName,
        Payload = input.Payload,
        TenantId = Blank(input.TenantId),
        Tokens = Tokens(input.Tokens),
        SensitiveTokens = input.SensitiveTokens ?? [],
    }, ct);
    return Results.Ok(new
    {
        dispatch.CorrelationId,
        matched = dispatch.Matched.Select(m => m.Name),
        skipped = dispatch.Skipped.Select(s => $"{s.Name}: {s.Reason}"),
        executions = dispatch.Executions.Select(e => new { trigger = e.Name, result = Summarize(e.Result) }),
        errors = dispatch.Errors.Select(e => $"{e.Name}: {e.Category} {e.Message}"),
    });
});

app.MapPost("/api/run/enqueue", async (RunEvent input, ShopContext db, IApiEventOutbox outbox, CancellationToken ct) =>
{
    try
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var messageId = await outbox.EnqueueAsync(new OutboxEnqueueRequest
        {
            EventName = input.EventName,
            Payload = input.Payload,
            TenantId = Blank(input.TenantId),
            PartitionKey = Blank(input.PartitionKey),
            IdempotencyKey = Blank(input.IdempotencyKey),
            Tokens = Tokens(input.Tokens),
            SensitiveTokens = input.SensitiveTokens ?? [],
        }, ct);
        await db.SaveChangesAsync(ct);
        if (input.Rollback)
        {
            await transaction.RollbackAsync(ct);
            return Results.Ok(new { rolledBack = true, note = "The transaction rolled back, so the event was not saved and will never be sent." });
        }

        await transaction.CommitAsync(ct);
        return Results.Ok(new { messageId, note = "Committed. The outbox worker delivers it in the background: watch the Monitor tab." });
    }
    catch (OutboxValidationException ex)
    {
        return Results.BadRequest(new { errors = new[] { $"{ex.Category}: {ex.Message}" } });
    }
});

// ----- The fake partner ---------------------------------------------------------------------------------------------
app.Map("/partner/{**rest}", (HttpRequest request, PartnerSimulator partner, CancellationToken ct) => partner.HandleAsync(request, ct));

// ----- The shop: three ways to tell the partner about a new order ----------------------------------------------------
app.MapPost("/api/orders", async (NewOrder input, ShopContext db, IApiExecutionEngine engine, IApiEventDispatcher events, IApiEventOutbox outbox, CancellationToken ct) =>
{
    var order = new Order { Customer = input.Customer, Total = input.Total, Via = input.Via, CreatedAtUtc = DateTime.UtcNow };
    var cardToken = new Dictionary<string, object?> { ["CardToken"] = "tok_4242_" + Guid.NewGuid().ToString("N")[..8] };
    string[] sensitive = ["CardToken"];

    switch (input.Via)
    {
        case "direct":
        {
            db.Orders.Add(order);
            await db.SaveChangesAsync(ct);
            var result = await engine.ExecuteAsync(new ExecutionRequest
            {
                EndpointName = DemoData.EndpointName,
                SubscriptionName = "CreateOrder",
                Tokens = new Dictionary<string, object?>(cardToken) { ["OrderId"] = order.Id, ["Customer"] = order.Customer, ["Total"] = order.Total },
                SensitiveTokens = sensitive,
            }, ct);
            return Results.Ok(new { order.Id, result = Summarize(result) });
        }

        case "publish":
        {
            db.Orders.Add(order);
            await db.SaveChangesAsync(ct);
            var dispatch = await events.PublishAsync(new EventPublishRequest
            {
                EventName = "Order.Created",
                Payload = OrderPayload(order),
                Tokens = cardToken,
                SensitiveTokens = sensitive,
            }, ct);
            return Results.Ok(new
            {
                order.Id,
                matched = dispatch.Matched.Select(m => m.Name),
                skipped = dispatch.Skipped.Select(s => $"{s.Name}: {s.Reason}"),
                executions = dispatch.Executions.Select(e => new { e.Name, result = Summarize(e.Result) }),
                errors = dispatch.Errors.Select(e => $"{e.Name}: {e.Category} {e.Message}"),
            });
        }

        case "outbox":
        {
            // The order and the event commit (or roll back) together.
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            db.Orders.Add(order);
            await db.SaveChangesAsync(ct); // assigns the order id used in the payload
            var messageId = await outbox.EnqueueAsync(new OutboxEnqueueRequest
            {
                EventName = "Order.Created",
                Payload = OrderPayload(order),
                PartitionKey = $"customer-{order.Customer}",
                IdempotencyKey = $"order-{order.Id}-created",
                Tokens = cardToken,
                SensitiveTokens = sensitive,
            }, ct);
            await db.SaveChangesAsync(ct);
            if (input.Rollback)
            {
                await transaction.RollbackAsync(ct);
                return Results.Ok(new { rolledBack = true, note = "Neither the order nor the event was saved, so nothing will be sent." });
            }

            await transaction.CommitAsync(ct);
            return Results.Ok(new { order.Id, messageId, note = "Saved. The outbox worker delivers it in the background." });
        }

        default:
            return Results.BadRequest(new { error = "via must be direct, publish or outbox" });
    }
});

// ----- Controls --------------------------------------------------------------------------------------------------------
app.MapPost("/api/partner-mode", (ModeInput input, PartnerSimulator partner) =>
{
    if (!PartnerSimulator.Modes.Contains(input.Mode))
    {
        return Results.BadRequest(new { error = "unknown mode" });
    }

    partner.Mode = input.Mode;
    return Results.Ok();
});

app.MapPost("/api/endpoint-mode", async (ModeInput input, ShopContext db, IDynamicApiConfigurationCache cache, CancellationToken ct) =>
{
    if (!Enum.TryParse<ExecutionMode>(input.Mode, out var mode))
    {
        return Results.BadRequest(new { error = "mode must be Live, Shadow or Off" });
    }

    var endpoint = await db.Set<ApiEndpoint>().SingleAsync(e => e.Name == DemoData.EndpointName, ct);
    endpoint.ExecutionMode = mode;
    endpoint.UpdatedAtUtc = DateTimeOffset.UtcNow;
    await db.SaveChangesAsync(ct);
    cache.InvalidateAll(); // otherwise the change shows after the cache's 30 s time-to-live
    return Results.Ok();
});

app.MapPost("/api/outbox/{action}", async (string action, DeliveryInput input, IOutboxOperations operations, CancellationToken ct) =>
{
    var filter = input.DeliveryId is { } id ? OutboxRequeueFilter.ForIds(id) : new OutboxRequeueFilter();
    var count = action switch
    {
        "requeue" => await operations.RequeueAsync(filter, ct),
        "discard" => await operations.DiscardAsync(filter, ct),
        _ => -1,
    };
    return count < 0 ? Results.NotFound() : Results.Ok(new { count });
});

app.MapPost("/api/reset", async (IDbContextFactory<ShopContext> factory, PartnerSimulator partner, ActivityFeed feed, IDynamicApiConfigurationCache cache) =>
{
    await DemoData.ResetAsync(factory, partnerBaseUrl);
    cache.InvalidateAll();
    partner.Clear();
    partner.Mode = "ok";
    feed.Clear();
    return Results.Ok();
});

// ----- Everything the page shows ---------------------------------------------------------------------------------------
app.MapGet("/api/state", async (ShopContext db, PartnerSimulator partner, ActivityFeed feed, IOutboxOperations operations, CancellationToken ct) =>
{
    // SQLite cannot sort by DateTimeOffset, and the demo tables are small: sort in memory.
    var logs = (await db.Set<ApiExecutionLog>().AsNoTracking().ToListAsync(ct))
        .OrderByDescending(l => l.ExecutedAtUtc).Take(25)
        .Select(l => new
        {
            l.Id, l.ExecutedAtUtc, l.SubscriptionName, l.TriggerEventName, mode = l.ExecutionMode.ToString(), l.HttpMethod, l.ResolvedUrl,
            l.ResponseStatusCode, l.AttemptCount, l.DurationMs, l.IsSuccess, error = l.ErrorCategory?.ToString(), l.ErrorMessage,
            l.RequestHeadersJson, l.RequestBody, l.ResponseBody, l.CorrelationId,
        });
    var messages = (await db.Set<OutboxMessage>().AsNoTracking().ToListAsync(ct)).OrderByDescending(m => m.Sequence).Take(15).ToList();
    var ids = messages.Select(m => m.Id).ToList();
    var deliveries = await db.Set<OutboxDelivery>().AsNoTracking().Where(d => ids.Contains(d.MessageId)).ToListAsync(ct);
    var triggerNames = await db.Set<ApiTrigger>().AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name, ct);
    var endpoint = await db.Set<ApiEndpoint>().AsNoTracking().SingleOrDefaultAsync(e => e.Name == DemoData.EndpointName, ct);

    return Results.Ok(new
    {
        partnerMode = partner.Mode,
        endpointMode = endpoint?.ExecutionMode.ToString(),
        orders = (await db.Orders.AsNoTracking().OrderByDescending(o => o.Id).Take(10).ToListAsync(ct)),
        partnerRequests = partner.Requests,
        handlerEvents = feed.Events,
        logs,
        statistics = await operations.GetStatisticsAsync(ct),
        outbox = messages.Select(m => new
        {
            m.Id, m.Sequence, m.PartitionKey, status = m.Status.ToString(), m.EnqueuedAtUtc, m.TokensJson,
            deliveries = deliveries.Where(d => d.MessageId == m.Id).Select(d => new
            {
                d.Id, trigger = triggerNames.GetValueOrDefault(d.TriggerId, "?"), status = d.Status.ToString(), d.AttemptCount,
                d.NextAttemptAtUtc, d.LastError,
            }),
        }),
    });
});

app.Run();

static string OrderPayload(Order order) =>
    JsonSerializer.Serialize(new { order = new { id = order.Id, customer = order.Customer, total = order.Total } });

static object Summarize(ExecutionResult r) =>
    new { r.IsSuccess, mode = r.Mode.ToString(), r.StatusCode, r.AttemptCount, durationMs = (long)r.Duration.TotalMilliseconds, error = r.ErrorCategory?.ToString(), r.ErrorMessage, r.ResponseBody, r.CorrelationId };

static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

// Token values typed in the page arrive as JSON: strings, numbers and booleans become .NET values; objects and arrays stay JSON.
static Dictionary<string, object?> Tokens(Dictionary<string, JsonElement>? tokens) =>
    (tokens ?? []).ToDictionary(t => t.Key, t => t.Value.ValueKind switch
    {
        JsonValueKind.String => t.Value.GetString(),
        JsonValueKind.Number => t.Value.TryGetInt64(out var l) ? l : (object?)t.Value.GetDecimal(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => t.Value.Clone(),
    });

internal sealed record NewOrder(string Customer, decimal Total, string Via, bool Rollback);

internal sealed record ModeInput(string Mode);

internal sealed record DeliveryInput(Guid? DeliveryId);

internal sealed record RunExecute(string EndpointName, string SubscriptionName, string? TenantId, Dictionary<string, JsonElement>? Tokens, string[]? SensitiveTokens, ExecutionMode? ModeOverride, string? IdempotencyKey);

internal sealed record RunEvent(string EventName, string? Payload, string? TenantId, string? PartitionKey, string? IdempotencyKey, Dictionary<string, JsonElement>? Tokens, string[]? SensitiveTokens, bool Rollback);
