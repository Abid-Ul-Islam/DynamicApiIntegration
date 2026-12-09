using System.Collections.Concurrent;
using DynamicApiIntegration.Core.Tenancy;

namespace DynamicApiIntegration.Core.Caching;

/// <summary>
/// Time-limited cache of configuration lookups. Keys include the full <see cref="TenantScope"/>, so tenants never
/// share entries. "Not found" results are not cached. A lookup that was running while the cache was invalidated
/// does not store its (possibly stale) result.
/// </summary>
public sealed class DynamicApiConfigurationCache : IDynamicApiConfigurationCache
{
    private readonly ConcurrentDictionary<CacheKey, Entry> _entries = new();
    private readonly ConfigurationCacheOptions _options;
    private readonly TimeProvider _timeProvider;
    private long _generation;
    private long _nextSweepTicks; // no entry expires before this, so a full cache is not swept again until then

    /// <summary>Creates the cache.</summary>
    /// <param name="options">Cache options.</param>
    /// <param name="timeProvider">The clock; <see cref="TimeProvider.System"/> when null.</param>
    public DynamicApiConfigurationCache(ConfigurationCacheOptions? options = null, TimeProvider? timeProvider = null)
    {
        _options = options ?? new ConfigurationCacheOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Returns the cached value for the key, or runs <paramref name="load"/> and caches a non-null result.</summary>
    /// <typeparam name="T">The cached type.</typeparam>
    /// <param name="scope">The tenant scope of the lookup.</param>
    /// <param name="kind">The lookup kind, for example <c>endpoint-by-name</c>.</param>
    /// <param name="key">The lookup key within the kind (ids or case-normalized names).</param>
    /// <param name="load">Loads the value from the store.</param>
    /// <param name="cancellationToken">Cancels the load.</param>
    public async Task<T?> GetOrLoadAsync<T>(
        TenantScope scope,
        string kind,
        string key,
        Func<CancellationToken, Task<T?>> load,
        CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(load);
        if (_options.TimeToLive <= TimeSpan.Zero)
        {
            return await load(cancellationToken).ConfigureAwait(false);
        }

        var cacheKey = new CacheKey(scope.TenantId, scope.TenantId is not null && scope.IncludeShared, kind, key);
        var now = _timeProvider.GetUtcNow();
        if (_entries.TryGetValue(cacheKey, out var entry))
        {
            if (entry.ExpiresAt > now)
            {
                return (T)entry.Value;
            }

            _entries.TryRemove(new KeyValuePair<CacheKey, Entry>(cacheKey, entry));
        }

        var generation = Interlocked.Read(ref _generation);
        var value = await load(cancellationToken).ConfigureAwait(false);
        if (value is null || !HasRoom())
        {
            return value;
        }

        _entries[cacheKey] = new Entry(value, _timeProvider.GetUtcNow() + _options.TimeToLive);

        // An invalidation ran while loading: the value may predate the change, so do not keep it.
        if (Interlocked.Read(ref _generation) != generation)
        {
            _entries.TryRemove(cacheKey, out _);
        }

        return value;
    }

    /// <inheritdoc />
    public void InvalidateAll()
    {
        Interlocked.Increment(ref _generation);
        _entries.Clear();
    }

    /// <inheritdoc />
    public void InvalidateTenant(string? tenantId)
    {
        Interlocked.Increment(ref _generation);
        foreach (var key in _entries.Keys)
        {
            var affected = tenantId is null
                ? key.TenantId is null || key.IncludeShared
                : string.Equals(key.TenantId, tenantId, StringComparison.Ordinal);
            if (affected)
            {
                _entries.TryRemove(key, out _);
            }
        }
    }

    private bool HasRoom()
    {
        if (_entries.Count < _options.MaxEntries)
        {
            return true;
        }

        var now = _timeProvider.GetUtcNow();
        if (now.UtcTicks < Interlocked.Read(ref _nextSweepTicks))
        {
            return false;
        }

        var earliest = DateTimeOffset.MaxValue;
        foreach (var pair in _entries)
        {
            if (pair.Value.ExpiresAt <= now)
            {
                _entries.TryRemove(pair);
            }
            else if (pair.Value.ExpiresAt < earliest)
            {
                earliest = pair.Value.ExpiresAt;
            }
        }

        // Entries added later expire later (one time-to-live for all), so nothing can be freed before `earliest`.
        Interlocked.Exchange(ref _nextSweepTicks, earliest.UtcTicks);
        return _entries.Count < _options.MaxEntries;
    }

    private readonly record struct CacheKey(string? TenantId, bool IncludeShared, string Kind, string Key);

    private sealed record Entry(object Value, DateTimeOffset ExpiresAt);
}
