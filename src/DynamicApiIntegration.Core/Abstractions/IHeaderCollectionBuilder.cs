using DynamicApiIntegration.Core.Execution;

namespace DynamicApiIntegration.Core.Abstractions;

/// <summary>Merges endpoint, subscription, runtime and authentication headers into the headers of one request.</summary>
public interface IHeaderCollectionBuilder
{
    /// <summary>Renders, resolves, validates and merges the headers.</summary>
    /// <param name="context">The header sources and tokens.</param>
    /// <param name="cancellationToken">Cancels secret resolution.</param>
    /// <exception cref="Exceptions.EndpointConfigurationException">A header name or value is invalid (including control characters after substitution).</exception>
    /// <exception cref="Exceptions.ApiAuthenticationException">A secret header could not be resolved.</exception>
    Task<HeaderBuildResult> BuildAsync(HeaderBuildContext context, CancellationToken cancellationToken);
}
