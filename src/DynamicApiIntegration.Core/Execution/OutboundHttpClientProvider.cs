using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Execution;

/// <summary>Supplies the HTTP client for an endpoint. Its primary handler must enforce the outbound policy.</summary>
public interface IOutboundHttpClientProvider
{
    /// <summary>Gets the client for an endpoint.</summary>
    /// <param name="endpoint">The endpoint.</param>
    HttpClient GetClient(ApiEndpoint endpoint);
}

/// <summary>One shared client built on <see cref="OutboundHttpHandlerFactory"/>; attempt timeouts are applied per request.</summary>
public sealed class SharedOutboundHttpClientProvider : IOutboundHttpClientProvider, IDisposable
{
    private readonly HttpClient _client;

    /// <summary>Creates the provider.</summary>
    /// <param name="policy">The outbound policy.</param>
    public SharedOutboundHttpClientProvider(OutboundRequestPolicy policy) =>
        _client = new HttpClient(OutboundHttpHandlerFactory.Create(policy)) { Timeout = Timeout.InfiniteTimeSpan };

    /// <inheritdoc />
    public HttpClient GetClient(ApiEndpoint endpoint) => _client;

    /// <inheritdoc />
    public void Dispose() => _client.Dispose();
}
