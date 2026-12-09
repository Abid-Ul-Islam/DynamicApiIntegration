using DynamicApiIntegration.Core.Execution;
using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.DependencyInjection;

/// <summary>
/// Gets outbound clients from <see cref="IHttpClientFactory"/> (named client <see cref="ClientName"/>), whose primary
/// handler is the safe handler from <see cref="OutboundHttpHandlerFactory"/>; handlers are rotated by the factory, so
/// DNS changes are picked up.
/// </summary>
public sealed class HttpClientFactoryOutboundClientProvider : IOutboundHttpClientProvider
{
    /// <summary>The named client the library registers.</summary>
    public const string ClientName = "DynamicApiIntegration.Outbound";

    private readonly IHttpClientFactory _factory;

    /// <summary>Creates the provider.</summary>
    /// <param name="factory">The client factory.</param>
    public HttpClientFactoryOutboundClientProvider(IHttpClientFactory factory) => _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    /// <inheritdoc />
    public HttpClient GetClient(ApiEndpoint endpoint) => _factory.CreateClient(ClientName);
}
