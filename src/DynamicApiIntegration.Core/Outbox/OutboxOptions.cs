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

    /// <summary>How long a claimed delivery stays leased before another worker may claim it. Default 2 minutes.</summary>
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromMinutes(2);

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
}
