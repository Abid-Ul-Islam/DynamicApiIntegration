using System.Diagnostics;
using System.Text.Json;
using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Outbox;
using DynamicApiIntegration.Core.Tenancy;
using DynamicApiIntegration.Core.Triggers;
using DynamicApiIntegration.Testing;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Time.Testing;

namespace DynamicApiIntegration.Core.Tests.Outbox;

public class OutboxEnqueueTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly InMemoryOutboxStore _store = new();
    private readonly FakeTimeProvider _time = new(Now);

    private readonly EphemeralDataProtectionProvider _dataProtection = new();

    private ApiEventOutbox Outbox(EventDispatchOptions? options = null, string? ambientTenant = null, bool withDataProtection = true) =>
        new(_store, options, ambientTenant is null ? null : new FixedTenant(ambientTenant), _time, withDataProtection ? _dataProtection : null);

    private sealed class FixedTenant(string tenant) : ITenantContextAccessor
    {
        public string? TenantId => tenant;
    }

    private static OutboxEnqueueRequest Event(string name = "Order.Created", string? payload = """{"id":42}""") =>
        new() { EventName = name, Payload = payload };

    /// <summary>Asserts that enqueue throws before returning a task, and that nothing was written.</summary>
    private OutboxValidationException AssertRejected(ApiEventOutbox outbox, OutboxEnqueueRequest request)
    {
        var ex = Assert.Throws<OutboxValidationException>(() => { _ = outbox.EnqueueAsync(request); });
        Assert.Empty(_store.Messages);
        return ex;
    }

    [Fact]
    public void Oversized_payload_is_rejected_synchronously_and_nothing_is_written()
    {
        var outbox = Outbox(new EventDispatchOptions { MaxPayloadBytes = 16 });

        var ex = AssertRejected(outbox, Event(payload: """{"name":"ééééééé"}"""));

        Assert.Contains("over the limit of 16", ex.Message, StringComparison.Ordinal);
        Assert.Equal(ErrorCategory.TriggerEvaluation, ex.Category);
    }

    [Fact]
    public async Task Payload_at_the_limit_is_accepted()
    {
        var payload = """{"a":"1234567"}""";
        var outbox = Outbox(new EventDispatchOptions { MaxPayloadBytes = payload.Length });

        await outbox.EnqueueAsync(Event(payload: payload));

        Assert.Single(_store.Messages);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_event_name_is_rejected(string name)
    {
        var ex = AssertRejected(Outbox(), Event(name));
        Assert.Equal("The event name is required.", ex.Message);
    }

    [Fact]
    public void Payload_that_is_not_json_is_rejected() =>
        AssertRejected(Outbox(), Event(payload: "{not json"));

    [Fact]
    public void Invalid_tenant_is_a_configuration_error()
    {
        var ex = AssertRejected(Outbox(), new OutboxEnqueueRequest { EventName = "Order.Created", TenantId = new string('t', TenantIds.MaxLength + 1) });
        Assert.Equal(ErrorCategory.Configuration, ex.Category);
    }

    [Theory]
    [InlineData("order\n42", null, null)]
    [InlineData("  ", null, null)]
    [InlineData(null, "key\u0001", null)]
    [InlineData(null, null, "corr\tid")]
    public void Keys_with_control_characters_or_blank_are_rejected(string? partitionKey, string? idempotencyKey, string? correlationId) =>
        AssertRejected(Outbox(), new OutboxEnqueueRequest
        {
            EventName = "Order.Created",
            PartitionKey = partitionKey,
            IdempotencyKey = idempotencyKey,
            CorrelationId = correlationId,
        });

    [Fact]
    public void Keys_over_their_length_limit_are_rejected()
    {
        AssertRejected(Outbox(), Event(new string('e', ApiEventOutbox.MaxKeyLength + 1)));
        AssertRejected(Outbox(), new OutboxEnqueueRequest { EventName = "Order.Created", PartitionKey = new string('p', ApiEventOutbox.MaxKeyLength + 1) });
        AssertRejected(Outbox(), new OutboxEnqueueRequest { EventName = "Order.Created", IdempotencyKey = new string('k', ApiEventOutbox.MaxKeyLength + 1) });
        AssertRejected(Outbox(), new OutboxEnqueueRequest { EventName = "Order.Created", CorrelationId = new string('c', ApiEventOutbox.MaxCorrelationIdLength + 1) });
    }

    [Fact]
    public void Tokens_that_cannot_be_serialized_are_rejected()
    {
        var ex = AssertRejected(Outbox(), new OutboxEnqueueRequest
        {
            EventName = "Order.Created",
            Tokens = new Dictionary<string, object?> { ["callback"] = new Action(() => { }) },
        });
        Assert.Equal(ErrorCategory.TokenResolution, ex.Category);
    }

    [Fact]
    public async Task Enqueue_records_the_event_as_a_pending_message()
    {
        var request = new OutboxEnqueueRequest
        {
            EventName = "  Order.Created ",
            Payload = """{"id":42}""",
            PartitionKey = "order-42",
            TenantId = "acme",
            Tokens = new Dictionary<string, object?> { ["OrderId"] = 42, ["Note"] = "rush" },
            SensitiveTokens = ["Note"],
            IdempotencyKey = "order-42-created",
            ModeOverride = ExecutionMode.Shadow,
            CorrelationId = "corr-1",
        };

        var id = await Outbox(ambientTenant: "globex").EnqueueAsync(request);

        var message = Assert.Single(_store.Messages);
        Assert.Equal(id, message.Id);
        Assert.Equal("Order.Created", message.EventName);
        Assert.Equal(request.Payload, message.Payload);
        Assert.Equal("order-42", message.PartitionKey);
        Assert.Equal("acme", message.TenantId);
        using (var tokens = JsonDocument.Parse(message.TokensJson!))
        {
            Assert.Equal(42, tokens.RootElement.GetProperty("OrderId").GetInt32());
            var stored = tokens.RootElement.GetProperty("Note").GetString()!;
            Assert.NotEqual("rush", stored);
            Assert.Equal("\"rush\"", _dataProtection.CreateProtector("DynamicApiIntegration.Outbox.Tokens.v1", "tenant", "acme").Unprotect(stored));
        }

        Assert.DoesNotContain("rush", message.TokensJson, StringComparison.Ordinal);
        Assert.Equal("""["Note"]""", message.SensitiveTokensJson);
        Assert.Equal("order-42-created", message.IdempotencyKey);
        Assert.Equal(ExecutionMode.Shadow, message.ModeOverride);
        Assert.Equal("corr-1", message.CorrelationId);
        Assert.Equal(0, message.CascadeDepth);
        Assert.Equal(OutboxMessageStatus.Pending, message.Status);
        Assert.Equal(Now, message.EnqueuedAtUtc);
        Assert.Equal(1, message.Sequence);
    }

    [Fact]
    public void Sensitive_tokens_without_data_protection_are_rejected()
    {
        var request = new OutboxEnqueueRequest
        {
            EventName = "Order.Created",
            Tokens = new Dictionary<string, object?> { ["Card"] = "4111" },
            SensitiveTokens = ["card"],
        };

        var ex = AssertRejected(Outbox(withDataProtection: false), request);

        Assert.Equal(ErrorCategory.Configuration, ex.Category);
        Assert.Contains("AddDataProtection", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tokens_that_are_not_sensitive_need_no_data_protection()
    {
        await Outbox(withDataProtection: false).EnqueueAsync(new OutboxEnqueueRequest
        {
            EventName = "Order.Created",
            Tokens = new Dictionary<string, object?> { ["OrderId"] = 42, ["Note"] = null },
            SensitiveTokens = ["Note"],
        });

        Assert.Equal("""{"OrderId":42,"Note":null}""", Assert.Single(_store.Messages).TokensJson);
    }

    [Fact]
    public async Task Defaults_come_from_the_ambient_tenant_and_a_generated_correlation_id()
    {
        await Outbox(ambientTenant: "globex").EnqueueAsync(Event(payload: null));

        var message = Assert.Single(_store.Messages);
        Assert.Equal("globex", message.TenantId);
        Assert.Equal(32, message.CorrelationId!.Length);
        Assert.Null(message.Payload);
        Assert.Null(message.TokensJson);
        Assert.Null(message.SensitiveTokensJson);
        Assert.Null(message.PartitionKey);
        Assert.Null(message.TraceParent);
    }

    [Fact]
    public async Task Message_ids_are_version_7_and_ordered_by_enqueue_time()
    {
        var outbox = Outbox();
        var first = await outbox.EnqueueAsync(Event());
        _time.Advance(TimeSpan.FromMilliseconds(5));
        var second = await outbox.EnqueueAsync(Event());

        Assert.Equal('7', first.ToString()[14]);
        Assert.Equal(Now.ToUnixTimeMilliseconds().ToString("x12"), first.ToString("N")[..12]);
        Assert.True(string.CompareOrdinal(first.ToString(), second.ToString()) < 0);
    }

    [Fact]
    public async Task Trace_context_of_the_caller_is_captured()
    {
        using var activity = new Activity("request").SetIdFormat(ActivityIdFormat.W3C).Start();
        activity.TraceStateString = "vendor=1";

        await Outbox().EnqueueAsync(Event());

        var message = Assert.Single(_store.Messages);
        Assert.Equal(activity.Id, message.TraceParent);
        Assert.Equal("vendor=1", message.TraceState);
        Assert.Contains(activity.TraceId.ToHexString(), message.TraceParent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Enqueue_inside_a_dispatch_records_the_next_cascade_depth()
    {
        EventCascade.CurrentDepth = 2;
        try
        {
            await Outbox().EnqueueAsync(Event());
            Assert.Equal(3, Assert.Single(_store.Messages).CascadeDepth);

            EventCascade.CurrentDepth = 5;
            var ex = AssertRejectedAfter(1);
            Assert.Contains("Cascade depth 6", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            EventCascade.CurrentDepth = null;
        }

        OutboxValidationException AssertRejectedAfter(int existing)
        {
            var ex = Assert.Throws<OutboxValidationException>(() => { _ = Outbox().EnqueueAsync(Event()); });
            Assert.Equal(existing, _store.Messages.Count);
            return ex;
        }
    }

    [Fact]
    public async Task Tokens_round_trip_as_json()
    {
        await Outbox().EnqueueAsync(new OutboxEnqueueRequest
        {
            EventName = "Order.Created",
            Tokens = new Dictionary<string, object?> { ["Amount"] = 12.5m, ["When"] = Now, ["Missing"] = null },
        });

        using var tokens = JsonDocument.Parse(Assert.Single(_store.Messages).TokensJson!);
        Assert.Equal(12.5m, tokens.RootElement.GetProperty("Amount").GetDecimal());
        Assert.Equal(Now, tokens.RootElement.GetProperty("When").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, tokens.RootElement.GetProperty("Missing").ValueKind);
    }
}
