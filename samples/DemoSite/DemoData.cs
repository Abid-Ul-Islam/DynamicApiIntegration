using DynamicApiIntegration.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace DemoSite;

/// <summary>
/// The integration configuration the demo starts with. In a real app these rows come from an admin screen; here they
/// are written once when the database is created.
/// </summary>
public static class DemoData
{
    public const string EndpointName = "Partner";
    public const string HandlerKey = "Demo";

    public static async Task ResetAsync(IDbContextFactory<ShopContext> factory, string partnerBaseUrl)
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.EnsureDeletedAsync();
        await db.Database.EnsureCreatedAsync();
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");

        var now = DateTimeOffset.UtcNow;
        var endpoint = new ApiEndpoint
        {
            Id = Guid.NewGuid(),
            Name = EndpointName,
            BaseUrl = partnerBaseUrl,
            DefaultTimeoutSeconds = 3,
            ExecutionMode = ExecutionMode.Live,
            IsActive = true,
            Description = "The fake partner API served by this app under /partner.",
            CreatedAtUtc = now,
        };
        var auth = new EndpointAuth
        {
            Id = Guid.NewGuid(),
            EndpointId = endpoint.Id,
            AuthType = AuthType.Bearer,
            BearerToken = "config:Demo:PartnerToken", // a reference, resolved from appsettings.json on every call
            ResolveSecretsViaResolver = true,
            CreatedAtUtc = now,
        };
        var createOrder = new ApiSubscription
        {
            Id = Guid.NewGuid(),
            EndpointId = endpoint.Id,
            Name = "CreateOrder",
            OutcomeHandlerKey = HandlerKey,
            HttpMethod = HttpMethodType.Post,
            RelativePath = "/orders/{{OrderId}}",
            PayloadTemplate = """{"id":{{OrderId}},"customer":"{{Customer}}","total":{{Total}},"cardToken":"{{CardToken}}"}""",
            MaxRetryCount = 2,
            RetryDelayMilliseconds = 300,
            BackoffStrategy = BackoffStrategy.Exponential,
            EnableIdempotencyKey = true,
            LogRequestBody = true,
            LogResponseBody = true,
            IsActive = true,
            CreatedAtUtc = now,
        };
        var notify = new ApiSubscription
        {
            Id = Guid.NewGuid(),
            EndpointId = endpoint.Id,
            Name = "NotifyLargeOrder",
            OutcomeHandlerKey = HandlerKey,
            HttpMethod = HttpMethodType.Post,
            RelativePath = "/notifications",
            QueryTemplate = "order={{OrderId}}",
            PayloadTemplate = """{"message":"Large order from {{Customer}}","total":{{Total}}}""",
            MaxRetryCount = 0,
            EnableIdempotencyKey = true,
            LogRequestBody = true,
            LogResponseBody = true,
            IsActive = true,
            CreatedAtUtc = now,
        };
        const string mappings = """{"OrderId":"order.id","Customer":"order.customer","Total":"order.total"}""";
        var triggers = new[]
        {
            new ApiTrigger
            {
                Id = Guid.NewGuid(), EventName = "Order.Created", Name = "Send every order", SubscriptionId = createOrder.Id,
                TokenMappingsJson = mappings, ExecutionOrder = 0, IsActive = true, CreatedAtUtc = now,
            },
            new ApiTrigger
            {
                Id = Guid.NewGuid(), EventName = "Order.Created", Name = "Notify when total > 100", SubscriptionId = notify.Id,
                ConditionExpressionJson = """{"path":"order.total","op":"gt","value":100}""",
                TokenMappingsJson = mappings, ExecutionOrder = 1, IsActive = true, CreatedAtUtc = now,
            },
        };

        db.Add(endpoint);
        await db.SaveChangesAsync();
        db.Add(auth);
        db.AddRange(createOrder, notify);
        await db.SaveChangesAsync();
        db.AddRange(triggers);
        await db.SaveChangesAsync();
    }
}
