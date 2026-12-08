namespace DynamicApiIntegration.Core.Caching;

/// <summary>Options for the configuration cache.</summary>
public sealed class ConfigurationCacheOptions
{
    /// <summary>
    /// How long a lookup result is reused. Also the longest time a deactivation (kill switch) can take to
    /// take effect without explicit invalidation. Default 30 seconds; <see cref="TimeSpan.Zero"/> disables caching.
    /// </summary>
    public TimeSpan TimeToLive { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The maximum number of cached lookups. When full, new results are not cached. Default 10,000.</summary>
    public int MaxEntries { get; set; } = 10_000;
}
