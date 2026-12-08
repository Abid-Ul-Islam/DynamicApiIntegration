namespace DynamicApiIntegration.Core.Templating;

/// <summary>Where a token value came from, in increasing precedence.</summary>
public enum TokenSource
{
    /// <summary>A registered <see cref="Abstractions.ITokenResolver"/>.</summary>
    Resolver = 0,

    /// <summary>Mapped from a trigger's event payload.</summary>
    EventMapping = 1,

    /// <summary>Supplied by the caller of the execution.</summary>
    Caller = 2,
}

/// <summary>A resolved token value.</summary>
/// <param name="Value">The value; may be null, a scalar, a dictionary, a list, a <c>JsonElement</c> or an object.</param>
/// <param name="IsSensitive">Whether the value must be redacted in logs.</param>
/// <param name="Source">Where the value came from.</param>
public sealed record TokenValue(object? Value, bool IsSensitive, TokenSource Source);

/// <summary>Token values for one execution, by name (case-insensitive).</summary>
public sealed class TokenSet
{
    private readonly Dictionary<string, TokenValue> _values = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>An empty set.</summary>
    public static TokenSet Empty => new();

    /// <summary>The token names.</summary>
    public IEnumerable<string> Names => _values.Keys;

    /// <summary>The number of tokens.</summary>
    public int Count => _values.Count;

    /// <summary>Creates a set from plain values, optionally marking some as sensitive.</summary>
    /// <param name="values">The values.</param>
    /// <param name="sensitive">Names of sensitive tokens.</param>
    /// <param name="source">The source to record.</param>
    public static TokenSet From(IEnumerable<KeyValuePair<string, object?>> values, IEnumerable<string>? sensitive = null, TokenSource source = TokenSource.Caller)
    {
        var set = new TokenSet();
        set.SetAll(values, sensitive, source);
        return set;
    }

    /// <summary>
    /// Sets a token. A value from a lower-precedence source never replaces one from a higher source, and a token
    /// marked sensitive by any source stays sensitive.
    /// </summary>
    /// <param name="name">The token name.</param>
    /// <param name="value">The value.</param>
    /// <param name="isSensitive">Whether the value is sensitive.</param>
    /// <param name="source">The source.</param>
    public void Set(string name, object? value, bool isSensitive, TokenSource source)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (_values.TryGetValue(name, out var existing))
        {
            var sensitive = isSensitive || existing.IsSensitive;
            _values[name] = source >= existing.Source
                ? new TokenValue(value, sensitive, source)
                : existing with { IsSensitive = sensitive };
            return;
        }

        _values[name] = new TokenValue(value, isSensitive, source);
    }

    /// <summary>Sets many tokens from one source.</summary>
    /// <param name="values">The values.</param>
    /// <param name="sensitive">Names of sensitive tokens.</param>
    /// <param name="source">The source.</param>
    public void SetAll(IEnumerable<KeyValuePair<string, object?>> values, IEnumerable<string>? sensitive, TokenSource source)
    {
        ArgumentNullException.ThrowIfNull(values);
        var sensitiveNames = new HashSet<string>(sensitive ?? [], StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in values)
        {
            Set(name, value, sensitiveNames.Contains(name), source);
        }

        foreach (var name in sensitiveNames)
        {
            if (_values.TryGetValue(name, out var existing))
            {
                _values[name] = existing with { IsSensitive = true };
            }
        }
    }

    /// <summary>Marks a token as sensitive.</summary>
    /// <param name="name">The token name.</param>
    public void MarkSensitive(string name)
    {
        if (_values.TryGetValue(name, out var existing))
        {
            _values[name] = existing with { IsSensitive = true };
        }
    }

    /// <summary>Whether the set contains a token.</summary>
    /// <param name="name">The token name.</param>
    public bool Contains(string name) => _values.ContainsKey(name);

    /// <summary>Gets a token.</summary>
    /// <param name="name">The token name.</param>
    /// <param name="value">The token, when found.</param>
    public bool TryGet(string name, out TokenValue value) => _values.TryGetValue(name, out value!);
}
