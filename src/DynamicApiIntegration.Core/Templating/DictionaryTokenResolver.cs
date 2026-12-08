using DynamicApiIntegration.Core.Abstractions;

namespace DynamicApiIntegration.Core.Templating;

/// <summary>Supplies fixed token values, for example configuration constants.</summary>
public sealed class DictionaryTokenResolver : ITokenResolver
{
    private readonly Dictionary<string, object?> _values;
    private readonly HashSet<string> _sensitive;

    /// <summary>Creates the resolver.</summary>
    /// <param name="values">The values.</param>
    /// <param name="sensitiveTokens">Names of values to mark sensitive.</param>
    public DictionaryTokenResolver(IEnumerable<KeyValuePair<string, object?>> values, IEnumerable<string>? sensitiveTokens = null)
    {
        _values = new Dictionary<string, object?>(values, StringComparer.OrdinalIgnoreCase);
        _sensitive = new HashSet<string>(sensitiveTokens ?? [], StringComparer.OrdinalIgnoreCase);
    }

    /// <inheritdoc />
    public Task<IReadOnlyCollection<ResolvedToken>> ResolveAsync(TokenEvaluationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyCollection<ResolvedToken> result = context.RequestedTokens
            .Where(_values.ContainsKey)
            .Select(name => new ResolvedToken(name, _values[name], _sensitive.Contains(name)))
            .ToList();
        return Task.FromResult(result);
    }
}
