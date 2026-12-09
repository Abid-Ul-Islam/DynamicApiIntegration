namespace DynamicApiIntegration.Core.Models;

/// <summary>Maps an application event to one subscription, optionally filtered by a condition.</summary>
public sealed class ApiTrigger
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The owning tenant, or null for a shared trigger.</summary>
    public string? TenantId { get; set; }

    /// <summary>The event that fires the trigger, for example <c>Order.Created</c>. Matched case-insensitively.</summary>
    public string EventName { get; set; } = string.Empty;

    /// <summary>A descriptive rule name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The subscription executed when the trigger fires.</summary>
    public Guid SubscriptionId { get; set; }

    /// <summary>Optional JSON condition evaluated against the event payload.</summary>
    public string? ConditionExpressionJson { get; set; }

    /// <summary>Optional JSON object mapping token names to paths in the event payload.</summary>
    public string? TokenMappingsJson { get; set; }

    /// <summary>Hint that triggers sharing an execution order may run in parallel.</summary>
    public bool RunInParallel { get; set; }

    /// <summary>Dispatch order among triggers for the same event; lower runs first.</summary>
    public int ExecutionOrder { get; set; }

    /// <summary>Whether the trigger fires.</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>Optional description.</summary>
    public string? Description { get; set; }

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
