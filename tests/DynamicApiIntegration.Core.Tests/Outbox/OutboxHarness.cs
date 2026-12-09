using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Outbox;
using DynamicApiIntegration.Core.Tenancy;
using DynamicApiIntegration.Core.Tests.Engine;
using DynamicApiIntegration.Testing;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Time.Testing;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;

namespace DynamicApiIntegration.Core.Tests.Outbox;

/// <summary>A mutable ambient tenant, as a worker without an HTTP request sees it.</summary>
internal sealed class AmbientTenant : ITenantContextAccessor
{
    public string? TenantId { get; set; }
}

/// <summary>An engine against WireMock, an in-memory outbox and a fake clock.</summary>
internal sealed class OutboxHarness : IDisposable
{
    public const string Payload = """{"order":{"id":42,"total":150}}""";

    public static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public OutboxHarness(Action<EngineHarness>? configure = null)
    {
        H = new EngineHarness(h =>
        {
            h.TenantAccessor = Ambient;
            configure?.Invoke(h);
        });
        Publisher = new EngineOutboxDeliveryPublisher(H.Engine, DataProtection);
    }

    private readonly Dictionary<string, ApiEndpoint> _endpoints = [];

    public EngineHarness H { get; }

    /// <summary>The endpoint of a tenant (null for the shared one), once a route was added for it.</summary>
    public ApiEndpoint Endpoint(string? tenant = null) => _endpoints[tenant ?? string.Empty];

    public AmbientTenant Ambient { get; } = new();

    public InMemoryOutboxStore Outbox { get; } = new();

    public FakeTimeProvider Time { get; } = new(T0);

    public OutboxOptions Options { get; } = new();

    public IOutboxDeliveryPublisher Publisher { get; set; }

    /// <summary>The key ring the enqueuer encrypts sensitive tokens with, and the publisher decrypts them with.</summary>
    public IDataProtectionProvider DataProtection { get; } = new EphemeralDataProtectionProvider();

    public ApiEventOutbox Enqueuer => new(Outbox, tenantAccessor: Ambient, timeProvider: Time, dataProtection: DataProtection);

    public OutboxDeliveryProcessor Processor(string owner = "w1") => new(
        new OutboxProcessorServices
        {
            Store = Outbox,
            Publisher = Publisher,
            Triggers = H.Store,
            Subscriptions = H.Store,
            Validation = H.Options.Validation,
        },
        Options,
        owner,
        Time);

    /// <summary>Runs one cycle.</summary>
    public Task<bool> RunAsync(string owner = "w1", CancellationToken abort = default) => Processor(owner).RunOnceAsync(CancellationToken.None, abort);

    /// <summary>Adds a POST subscription to <c>/v1/{path}/{{OrderId}}</c> on the tenant's endpoint, and a trigger for it.</summary>
    public (ApiSubscription Subscription, ApiTrigger Trigger) AddRoute(
        string path,
        string eventName = "Order.Created",
        string? tenant = null,
        string? condition = null,
        string? mappings = """{"OrderId":"order.id"}""",
        Action<ApiSubscription>? configure = null)
    {
        if (!_endpoints.TryGetValue(tenant ?? string.Empty, out var endpoint))
        {
            endpoint = H.AddEndpoint("Partner", tenant);
            _endpoints[tenant ?? string.Empty] = endpoint;
        }

        var subscription = H.AddSubscription(endpoint, path + "-" + eventName, s =>
        {
            s.RelativePath = path + "/{{OrderId}}";
            configure?.Invoke(s);
        });
        var trigger = StoreContractTests.Trigger(subscription, eventName, path, tenant: tenant);
        trigger.ConditionExpressionJson = condition;
        trigger.TokenMappingsJson = mappings;
        H.Store.Save(trigger);
        return (subscription, trigger);
    }

    public Task<Guid> EnqueueAsync(string eventName = "Order.Created", string? partitionKey = null, string? tenant = null, string? idempotencyKey = null, string payload = Payload) =>
        Enqueuer.EnqueueAsync(new OutboxEnqueueRequest { EventName = eventName, Payload = payload, PartitionKey = partitionKey, TenantId = tenant, IdempotencyKey = idempotencyKey });

    /// <summary>Makes requests whose path starts with <c>/v1/{path}</c> answer <paramref name="status"/>; everything else answers 200.</summary>
    public void Respond(int status, string? path = null)
    {
        H.Server.ResetMappings();
        H.Server.Given(Request.Create().UsingAnyMethod()).AtPriority(100).RespondWith(Response.Create().WithStatusCode(200).WithBody("""{"ok":true}"""));
        H.Server.Given(Request.Create().WithPath(path is null ? "/*" : $"/v1/{path}/*").UsingAnyMethod()).AtPriority(1).RespondWith(Response.Create().WithStatusCode(status));
    }

    public IReadOnlyList<string> SentPaths => H.Sent.Select(e => e.RequestMessage!.Path).ToList();

    public OutboxDelivery Delivery(Guid triggerId) => Outbox.Deliveries.Single(d => d.TriggerId == triggerId);

    /// <summary>Moves the clock to the earliest scheduled attempt.</summary>
    public void AdvanceToNextAttempt()
    {
        var next = Outbox.Deliveries.Where(d => d.Status == OutboxDeliveryStatus.Scheduled).Min(d => d.NextAttemptAtUtc!.Value);
        if (next > Time.GetUtcNow())
        {
            Time.Advance(next - Time.GetUtcNow());
        }
    }

    public void Dispose() => H.Dispose();
}

/// <summary>Waits for a condition set by background work.</summary>
internal static class Eventually
{
    public static async Task TrueAsync(Func<bool> condition, int timeoutMs = 10_000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
            {
                throw new TimeoutException("The condition was not met in time.");
            }

            await Task.Delay(10);
        }
    }
}
