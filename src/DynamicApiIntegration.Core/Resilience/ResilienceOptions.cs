namespace DynamicApiIntegration.Core.Resilience;

/// <summary>Retry, budget, circuit breaker and concurrency settings.</summary>
public sealed class ResilienceOptions
{
    /// <summary>The status codes retried when a subscription does not list its own. Default <c>408,429,500,502,503,504</c>.</summary>
    public IReadOnlyList<int> DefaultRetryStatusCodes { get; set; } = [408, 429, 500, 502, 503, 504];

    /// <summary>The longest <c>Retry-After</c> honored; a longer one stops retrying. Default 60 s.</summary>
    public TimeSpan RetryAfterCap { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The total time budget for all attempts and delays of one execution. Null (the default) means the attempt timeout
    /// × (max retries + 1), capped at <see cref="MaxExecutionBudget"/>.
    /// </summary>
    public TimeSpan? ExecutionBudget { get; set; }

    /// <summary>The upper bound of the default budget. Default 5 minutes.</summary>
    public TimeSpan MaxExecutionBudget { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The circuit breaker settings.</summary>
    public CircuitBreakerSettings CircuitBreaker { get; set; } = new();

    /// <summary>The concurrency limit per endpoint and tenant. Null (the default) means no limit.</summary>
    public ConcurrencyLimitSettings? ConcurrencyLimit { get; set; }
}

/// <summary>Circuit breaker settings, applied per endpoint and tenant.</summary>
public sealed class CircuitBreakerSettings
{
    /// <summary>Whether the breaker is on. Default true.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The failure ratio that opens the circuit. Default 0.5.</summary>
    public double FailureRatio { get; set; } = 0.5;

    /// <summary>The sampling window. Default 30 s.</summary>
    public TimeSpan SamplingDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The minimum number of attempts in the window before the circuit can open. Default 10.</summary>
    public int MinimumThroughput { get; set; } = 10;

    /// <summary>How long the circuit stays open. Default 30 s.</summary>
    public TimeSpan BreakDuration { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>The maximum number of in-flight requests per endpoint and tenant.</summary>
public sealed class ConcurrencyLimitSettings
{
    /// <summary>The maximum in-flight requests.</summary>
    public int MaxConcurrentRequests { get; set; } = 10;

    /// <summary>How many requests may wait for a slot; beyond that they fail with <c>Throttled</c>. Default 0.</summary>
    public int QueueLimit { get; set; }
}
