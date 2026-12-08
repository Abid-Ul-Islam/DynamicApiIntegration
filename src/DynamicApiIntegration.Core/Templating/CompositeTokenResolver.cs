using DynamicApiIntegration.Core.Abstractions;
using DynamicApiIntegration.Core.Exceptions;

namespace DynamicApiIntegration.Core.Templating;

/// <summary>
/// Builds the <see cref="TokenSet"/> for one execution. Precedence, lowest to highest: registered resolvers (a later
/// one overrides an earlier one), tokens mapped from the event payload, caller tokens. A token marked sensitive by
/// any source stays sensitive.
/// </summary>
public sealed class CompositeTokenResolver
{
    private readonly IReadOnlyList<ITokenResolver> _resolvers;

    /// <summary>Creates the resolver.</summary>
    /// <param name="resolvers">The registered resolvers, in registration order.</param>
    public CompositeTokenResolver(IEnumerable<ITokenResolver> resolvers)
    {
        _resolvers = resolvers?.ToList() ?? throw new ArgumentNullException(nameof(resolvers));
    }

    /// <summary>Resolves the tokens for an execution.</summary>
    /// <param name="context">The context; <see cref="TokenEvaluationContext.RequestedTokens"/> lists every token the templates reference.</param>
    /// <param name="callerTokens">Caller-supplied tokens.</param>
    /// <param name="callerSensitiveTokens">Caller tokens to mark sensitive.</param>
    /// <param name="mappedTokens">Tokens mapped from the event payload.</param>
    /// <param name="cancellationToken">Cancels resolution.</param>
    /// <exception cref="TokenResolutionException">A resolver failed.</exception>
    public async Task<TokenSet> ResolveAsync(
        TokenEvaluationContext context,
        IReadOnlyDictionary<string, object?>? callerTokens,
        IEnumerable<string>? callerSensitiveTokens,
        IReadOnlyDictionary<string, object?>? mappedTokens,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var tokens = new TokenSet();
        if (mappedTokens is not null)
        {
            tokens.SetAll(mappedTokens, null, TokenSource.EventMapping);
        }

        if (callerTokens is not null)
        {
            tokens.SetAll(callerTokens, callerSensitiveTokens, TokenSource.Caller);
        }

        var missing = context.RequestedTokens.Where(name => !tokens.Contains(name)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count == 0 || _resolvers.Count == 0)
        {
            return tokens;
        }

        var resolverContext = new TokenEvaluationContext
        {
            TenantId = context.TenantId,
            EndpointName = context.EndpointName,
            SubscriptionName = context.SubscriptionName,
            EventName = context.EventName,
            TriggerId = context.TriggerId,
            CorrelationId = context.CorrelationId,
            Mode = context.Mode,
            RequestedTokens = missing,
        };

        foreach (var resolver in _resolvers)
        {
            IReadOnlyCollection<ResolvedToken> resolved;
            try
            {
                resolved = await resolver.ResolveAsync(resolverContext, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is not TokenResolutionException)
            {
                throw new TokenResolutionException($"Token resolver {resolver.GetType().Name} failed: {ex.GetType().Name}.", innerException: ex);
            }

            foreach (var token in resolved ?? [])
            {
                // Same source for all resolvers: Set lets a later resolver override an earlier one.
                tokens.Set(token.Name, token.Value, token.IsSensitive, TokenSource.Resolver);
            }
        }

        return tokens;
    }
}
