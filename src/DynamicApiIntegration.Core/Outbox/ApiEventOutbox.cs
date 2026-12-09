using System.Diagnostics;
using System.Text;
using System.Text.Json;
using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Tenancy;
using DynamicApiIntegration.Core.Triggers;

namespace DynamicApiIntegration.Core.Outbox;

/// <summary>
/// The default <see cref="IApiEventOutbox"/>. It validates the event, captures the tenant, cascade depth and trace context
/// of the calling flow, and adds the message to the store's unit of work. It does no network I/O and does not save.
/// </summary>
public sealed class ApiEventOutbox : IApiEventOutbox
{
    /// <summary>The longest event name, partition key or idempotency key, in characters.</summary>
    public const int MaxKeyLength = 200;

    /// <summary>The longest correlation id, in characters.</summary>
    public const int MaxCorrelationIdLength = 128;

    private readonly IOutboxStore _store;
    private readonly EventDispatchOptions _options;
    private readonly ITenantContextAccessor? _tenantAccessor;
    private readonly TimeProvider _time;

    /// <summary>Creates the outbox.</summary>
    /// <param name="store">The outbox store.</param>
    /// <param name="options">Event limits shared with direct dispatch (payload size, cascade depth, name normalization).</param>
    /// <param name="tenantAccessor">The ambient tenant, if any.</param>
    /// <param name="timeProvider">The clock; defaults to the system clock.</param>
    public ApiEventOutbox(
        IOutboxStore store,
        EventDispatchOptions? options = null,
        ITenantContextAccessor? tenantAccessor = null,
        TimeProvider? timeProvider = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _options = options ?? new EventDispatchOptions();
        _tenantAccessor = tenantAccessor;
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    /// <exception cref="OutboxValidationException">The event is invalid; nothing was written.</exception>
    public Task<Guid> EnqueueAsync(OutboxEnqueueRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        var message = CreateMessage(request);
        return EnqueueCoreAsync(message, cancellationToken);
    }

    private async Task<Guid> EnqueueCoreAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        await _store.EnqueueAsync(message, cancellationToken).ConfigureAwait(false);
        return message.Id;
    }

    private OutboxMessage CreateMessage(OutboxEnqueueRequest request)
    {
        var eventName = string.IsNullOrWhiteSpace(request.EventName) ? string.Empty : _options.NormalizeEventName(request.EventName);
        if (eventName.Length == 0)
        {
            throw new OutboxValidationException("The event name is required.");
        }

        CheckKey("event name", eventName, MaxKeyLength);
        CheckKey("partition key", request.PartitionKey, MaxKeyLength);
        CheckKey("idempotency key", request.IdempotencyKey, MaxKeyLength);
        var correlationId = string.IsNullOrWhiteSpace(request.CorrelationId) ? Guid.NewGuid().ToString("N") : request.CorrelationId;
        CheckKey("correlation id", correlationId, MaxCorrelationIdLength);

        var depth = EventCascade.CurrentDepth is { } running ? running + 1 : 0;
        if (depth > _options.MaxCascadeDepth)
        {
            throw new OutboxValidationException($"Cascade depth {depth} exceeds the limit of {_options.MaxCascadeDepth}; the event was not enqueued.");
        }

        var payloadBytes = request.Payload is null ? 0 : Encoding.UTF8.GetByteCount(request.Payload);
        if (payloadBytes > _options.MaxPayloadBytes)
        {
            throw new OutboxValidationException($"The payload is {payloadBytes} bytes, over the limit of {_options.MaxPayloadBytes}; the event was not enqueued.");
        }

        if (!string.IsNullOrWhiteSpace(request.Payload))
        {
            try
            {
                using var _ = JsonDocument.Parse(request.Payload);
            }
            catch (JsonException ex)
            {
                throw new OutboxValidationException("The payload is not valid JSON: " + ex.Message, innerException: ex);
            }
        }

        var tenant = TenantIds.Resolve(request.TenantId, _tenantAccessor);
        if (!TenantIds.TryValidate(tenant, out var tenantError))
        {
            throw new OutboxValidationException(tenantError!, ErrorCategory.Configuration);
        }

        var now = _time.GetUtcNow();
        var activity = Activity.Current;
        return new OutboxMessage
        {
            Id = Uuid7.Create(now),
            TenantId = tenant,
            EventName = eventName,
            Payload = request.Payload,
            PartitionKey = request.PartitionKey,
            TokensJson = SerializeTokens(request.Tokens),
            SensitiveTokensJson = request.SensitiveTokens is { Count: > 0 } sensitive ? JsonSerializer.Serialize(sensitive) : null,
            IdempotencyKey = request.IdempotencyKey,
            ModeOverride = request.ModeOverride,
            CascadeDepth = depth,
            CorrelationId = correlationId,
            TraceParent = activity is { IdFormat: ActivityIdFormat.W3C } ? activity.Id : null,
            TraceState = activity is { IdFormat: ActivityIdFormat.W3C } ? activity.TraceStateString : null,
            Status = OutboxMessageStatus.Pending,
            EnqueuedAtUtc = now,
        };
    }

    private static void CheckKey(string what, string? value, int maxLength)
    {
        if (value is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(value) || value.Length > maxLength)
        {
            throw new OutboxValidationException($"The {what} must be 1 to {maxLength} characters.");
        }

        if (value.Any(char.IsControl))
        {
            throw new OutboxValidationException($"The {what} must not contain control characters.");
        }
    }

    private static string? SerializeTokens(IReadOnlyDictionary<string, object?>? tokens)
    {
        if (tokens is not { Count: > 0 })
        {
            return null;
        }

        try
        {
            return JsonSerializer.Serialize(tokens);
        }
        catch (Exception ex) when (ex is NotSupportedException or JsonException or InvalidOperationException)
        {
            throw new OutboxValidationException("The tokens cannot be serialized to JSON: " + ex.Message, ErrorCategory.TokenResolution, ex);
        }
    }
}
