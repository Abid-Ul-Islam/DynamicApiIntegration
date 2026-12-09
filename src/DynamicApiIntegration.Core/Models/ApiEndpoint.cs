namespace DynamicApiIntegration.Core.Models;

/// <summary>A third-party service: its base URL and defaults shared by all of its subscriptions.</summary>
public sealed class ApiEndpoint
{
    /// <summary>The default for <see cref="DefaultTimeoutSeconds"/>.</summary>
    public const int DefaultTimeout = 30;

    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The owning tenant, or null for a shared record (and for single-tenant applications).</summary>
    public string? TenantId { get; set; }

    /// <summary>Logical name, unique within its tenant (case-insensitive), for example <c>Stripe</c>.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Absolute HTTP(S) base URL, for example <c>https://api.example.com/v1</c>.</summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>Per-attempt timeout used when a subscription has none. Must be greater than zero.</summary>
    public int DefaultTimeoutSeconds { get; set; } = DefaultTimeout;

    /// <summary>Default execution mode for the endpoint's subscriptions.</summary>
    public ExecutionMode ExecutionMode { get; set; } = ExecutionMode.Live;

    /// <summary>Kill switch: an inactive endpoint is never executed.</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>Optional description.</summary>
    public string? Description { get; set; }

    /// <summary>Optional consumer-defined JSON metadata.</summary>
    public string? MetadataJson { get; set; }

    /// <summary>When the record was created.</summary>
    public DateTimeOffset CreatedAtUtc { get; set; }

    /// <summary>When the record was last updated.</summary>
    public DateTimeOffset? UpdatedAtUtc { get; set; }

    /// <summary>
    /// Concurrency token. The EF Core package changes it on every save and rejects a save whose value does not match
    /// the stored one, so concurrent edits fail instead of overwriting each other. Send back the value you loaded.
    /// </summary>
    public Guid ConcurrencyStamp { get; set; }
}
