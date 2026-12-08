using DynamicApiIntegration.Core.Templating;

namespace DynamicApiIntegration.Core.Abstractions;

/// <summary>A token computed or fetched at call time (timestamps, sequences, tenant settings, external lookups).</summary>
/// <param name="Name">The token name.</param>
/// <param name="Value">The value.</param>
/// <param name="IsSensitive">Whether the value must be redacted in logs.</param>
public sealed record ResolvedToken(string Name, object? Value, bool IsSensitive = false);

/// <summary>
/// Supplies dynamic token values. Resolvers have the lowest precedence: event-mapped and caller tokens override
/// them. Among resolvers, a later registration overrides an earlier one. Resolvers are called only when a
/// template needs a token no caller or event value supplies.
/// </summary>
public interface ITokenResolver
{
    /// <summary>Resolves tokens. Return only the tokens this resolver knows; unknown names are left to others.</summary>
    /// <param name="context">The execution context, including the requested token names.</param>
    /// <param name="cancellationToken">Cancels resolution.</param>
    Task<IReadOnlyCollection<ResolvedToken>> ResolveAsync(TokenEvaluationContext context, CancellationToken cancellationToken);
}
