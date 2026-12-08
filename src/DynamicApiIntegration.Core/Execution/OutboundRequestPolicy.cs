using System.Net;
using System.Net.Sockets;
using DynamicApiIntegration.Core.Exceptions;

namespace DynamicApiIntegration.Core.Execution;

/// <summary>Applies <see cref="OutboundSafetyOptions"/>: scheme and host checks before sending, address checks at connect time.</summary>
public sealed class OutboundRequestPolicy
{
    private static readonly IPNetwork[] s_blocked =
    [
        IPNetwork.Parse("0.0.0.0/8"),
        IPNetwork.Parse("10.0.0.0/8"),
        IPNetwork.Parse("100.64.0.0/10"),
        IPNetwork.Parse("127.0.0.0/8"),
        IPNetwork.Parse("169.254.0.0/16"),
        IPNetwork.Parse("172.16.0.0/12"),
        IPNetwork.Parse("192.0.0.0/24"),
        IPNetwork.Parse("192.168.0.0/16"),
        IPNetwork.Parse("198.18.0.0/15"),
        IPNetwork.Parse("224.0.0.0/4"),
        IPNetwork.Parse("240.0.0.0/4"),
        IPNetwork.Parse("::/128"),
        IPNetwork.Parse("::1/128"),
        IPNetwork.Parse("fc00::/7"),
        IPNetwork.Parse("fe80::/10"),
        IPNetwork.Parse("fec0::/10"),
        IPNetwork.Parse("ff00::/8"),
    ];

    private readonly OutboundSafetyOptions _options;
    private readonly IPNetwork[] _allowed;

    /// <summary>Creates the policy.</summary>
    /// <param name="options">The options.</param>
    /// <exception cref="EndpointConfigurationException">An allowed internal range is not valid CIDR.</exception>
    public OutboundRequestPolicy(OutboundSafetyOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _allowed = options.AllowedInternalRanges.Select(ParseRange).ToArray();
    }

    /// <summary>The options.</summary>
    public OutboundSafetyOptions Options => _options;

    /// <summary>Checks the scheme and the host allow-list.</summary>
    /// <param name="uri">The request URL.</param>
    /// <exception cref="EndpointConfigurationException">The URL is not allowed.</exception>
    public void EnsureAllowed(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (uri.Scheme == Uri.UriSchemeHttp)
        {
            if (!_options.AllowInsecureHttp && !_options.InsecureHttpHosts.Any(p => HostMatches(p, uri.IdnHost)))
            {
                throw new EndpointConfigurationException($"Plain http to '{uri.IdnHost}' is not allowed; use https or allow insecure http for this host.");
            }
        }
        else if (uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new EndpointConfigurationException($"The URL scheme '{uri.Scheme}' is not allowed.");
        }

        if (_options.AllowedHosts.Count > 0 && !_options.AllowedHosts.Any(p => HostMatches(p, uri.IdnHost)))
        {
            throw new EndpointConfigurationException($"The host '{uri.IdnHost}' is not in the allowed host list.");
        }
    }

    /// <summary>Returns whether a connection to the address is allowed.</summary>
    /// <param name="address">The resolved address.</param>
    public bool IsAddressAllowed(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId != 0)
        {
            address = new IPAddress(address.GetAddressBytes());
        }

        foreach (var range in _allowed)
        {
            if (range.Contains(address))
            {
                return true;
            }
        }

        foreach (var range in s_blocked)
        {
            if (range.Contains(address))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Returns whether a host matches a pattern (<c>api.x.com</c> or <c>*.x.com</c>), ignoring case.</summary>
    /// <param name="pattern">The pattern.</param>
    /// <param name="host">The host.</param>
    public static bool HostMatches(string pattern, string host)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(host);
        host = host.TrimEnd('.');
        if (pattern.StartsWith("*.", StringComparison.Ordinal))
        {
            var suffix = pattern[1..];
            return host.Length > suffix.Length && host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(pattern.TrimEnd('.'), host, StringComparison.OrdinalIgnoreCase);
    }

    internal async ValueTask<IPAddress[]> ResolveAllowedAsync(string host, CancellationToken cancellationToken)
    {
        var literal = host.Trim('[', ']');
        var addresses = IPAddress.TryParse(literal, out var ip)
            ? [ip]
            : await _options.ResolveHost(host, cancellationToken).ConfigureAwait(false);

        var allowed = addresses.Where(IsAddressAllowed).ToArray();
        if (allowed.Length == 0)
        {
            throw new OutboundRequestBlockedException(
                $"The connection to '{host}' was refused: it resolves only to blocked addresses ({string.Join(", ", addresses.Select(a => a.ToString()))}).");
        }

        return allowed;
    }

    private static IPNetwork ParseRange(string cidr) =>
        IPNetwork.TryParse(cidr, out var network)
            ? network
            : throw new EndpointConfigurationException($"'{cidr}' is not a valid CIDR range.");
}
