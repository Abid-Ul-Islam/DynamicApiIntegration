using System.Net;
using System.Net.Sockets;

namespace DynamicApiIntegration.Core.Execution;

/// <summary>
/// Creates the primary HTTP handler for outbound calls: no automatic redirects, no cookies, no proxy, and a connect
/// callback that checks every resolved address against the policy, so DNS rebinding cannot reach blocked ranges.
/// </summary>
public static class OutboundHttpHandlerFactory
{
    /// <summary>Creates the handler.</summary>
    /// <param name="policy">The outbound policy.</param>
    public static SocketsHttpHandler Create(OutboundRequestPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = (context, cancellationToken) => ConnectAsync(policy, context.DnsEndPoint, cancellationToken),
        };
    }

    private static async ValueTask<Stream> ConnectAsync(OutboundRequestPolicy policy, DnsEndPoint endPoint, CancellationToken cancellationToken)
    {
        var addresses = await policy.ResolveAllowedAsync(endPoint.Host, cancellationToken).ConfigureAwait(false);
        Exception? last = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, endPoint.Port), cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException ex)
            {
                socket.Dispose();
                last = ex;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw last!;
    }
}
