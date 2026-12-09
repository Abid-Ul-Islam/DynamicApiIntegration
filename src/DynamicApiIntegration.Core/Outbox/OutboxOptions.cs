using DynamicApiIntegration.Core.Hooks;
using DynamicApiIntegration.Core.Resilience;

namespace DynamicApiIntegration.Core.Outbox;

/// <summary>Outbox delivery worker, retry and cleanup settings.</summary>
public sealed class OutboxOptions
{
    /// <summary>How often the worker polls while there is work. Default 1 s.</summary>
    public TimeSpan PollingInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>The longest poll interval the worker backs off to while idle. Default 10 s.</summary>
    public TimeSpan MaxIdlePollingInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The most messages expanded, and deliveries claimed, per poll. Default 50.</summary>
    public int BatchSize { get; set; } = 50;

    /// <summary>The most deliveries attempted at once by one worker. Default 4.</summary>
    public int MaxDegreeOfParallelism { get; set; } = 4;

    /// <summary>
    /// How long a claimed delivery stays leased before another worker may claim it. Default 10 minutes. It must be
    /// longer than one execution can take (the execution budget plus the outcome handler timeout plus 30 s), checked at
    /// start-up, so a slow delivery is never sent a second time by another worker. It is also the longest time before a
    /// delivery abandoned by a crashed worker is retried.
    /// </summary>
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>The delay before the second attempt; it doubles for each later attempt. Default 30 s.</summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The longest delay between attempts. Default 1 hour.</summary>
    public TimeSpan RetryMaxDelay { get; set; } = TimeSpan.FromHours(1);

    /// <summary>The attempts a delivery gets before it is dead-lettered. Default 10.</summary>
    public int MaxAttempts { get; set; } = 10;

    /// <summary>What a dead-letter does to later messages in its partition. Default <see cref="OutboxDeadLetterPolicy.Block"/>.</summary>
    public OutboxDeadLetterPolicy DeadLetterPolicy { get; set; } = OutboxDeadLetterPolicy.Block;

    /// <summary>How long completed messages are kept before cleanup deletes them. Default 7 days.</summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(7);

    /// <summary>How often cleanup runs. Default 1 hour.</summary>
    public TimeSpan CleanupInterval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>The most messages one cleanup delete removes; cleanup repeats until fewer are left. Default 500.</summary>
    public int CleanupBatchSize { get; set; } = 500;

    /// <summary>How often the delivery worker reads the backlog statistics behind the outbox gauges. Default 30 s.</summary>
    public TimeSpan StatisticsInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The margin the lease must leave beyond the longest execution.</summary>
    internal static readonly TimeSpan LeaseMargin = TimeSpan.FromSeconds(30);

    /// <summary>Returns the settings errors, given the execution limits the deliveries run under.</summary>
    /// <param name="resilience">The retry and budget settings.</param>
    /// <param name="hooks">The outcome handler settings.</param>
    public IReadOnlyList<string> Validate(ResilienceOptions resilience, OutcomeHookOptions hooks)
    {
        ArgumentNullException.ThrowIfNull(resilience);
        ArgumentNullException.ThrowIfNull(hooks);
        var errors = new List<string>();
        void Require(bool ok, string message)
        {
            if (!ok)
            {
                errors.Add("Outbox." + message);
            }
        }

        Require(PollingInterval > TimeSpan.Zero, "PollingInterval must be positive.");
        Require(MaxIdlePollingInterval >= PollingInterval, "MaxIdlePollingInterval must be at least PollingInterval.");
        Require(BatchSize >= 1, "BatchSize must be at least 1.");
        Require(MaxDegreeOfParallelism >= 1, "MaxDegreeOfParallelism must be at least 1.");
        Require(MaxAttempts >= 1, "MaxAttempts must be at least 1.");
        Require(RetryBaseDelay > TimeSpan.Zero, "RetryBaseDelay must be positive.");
        Require(RetryMaxDelay >= RetryBaseDelay, "RetryMaxDelay must be at least RetryBaseDelay.");
        Require(Retention >= TimeSpan.Zero, "Retention must not be negative.");
        Require(CleanupInterval > TimeSpan.Zero, "CleanupInterval must be positive.");
        Require(CleanupBatchSize >= 1, "CleanupBatchSize must be at least 1.");
        Require(StatisticsInterval > TimeSpan.Zero, "StatisticsInterval must be positive.");

        var longest = (resilience.ExecutionBudget ?? resilience.MaxExecutionBudget) + hooks.HandlerTimeout + LeaseMargin;
        Require(
            LeaseDuration > longest,
            $"LeaseDuration ({LeaseDuration}) must be longer than one execution can take ({longest}: the execution budget, " +
            "plus the outcome handler timeout, plus 30 s); otherwise another worker can send a delivery again while it is still running.");
        return errors;
    }
}
