using System.Net;

namespace DynamicApiIntegration.Core.Execution;

/// <summary>Restricts where outbound requests may go. The defaults are the secure ones.</summary>
public sealed class OutboundSafetyOptions
{
    /// <summary>Allows plain <c>http</c> to every host. Default false.</summary>
    public bool AllowInsecureHttp { get; set; }

    /// <summary>Host patterns allowed to use plain <c>http</c> even when <see cref="AllowInsecureHttp"/> is off.</summary>
    public IList<string> InsecureHttpHosts { get; } = [];

    /// <summary>
    /// When not empty, only endpoints whose host matches one of these patterns run. A pattern is a host name
    /// (<c>api.stripe.com</c>) or a wildcard for subdomains (<c>*.stripe.com</c>, which does not match <c>stripe.com</c>).
    /// </summary>
    public IList<string> AllowedHosts { get; } = [];

    /// <summary>
    /// Internal address ranges (CIDR, for example <c>10.20.0.0/16</c>) that may be connected to although they are blocked
    /// by default. Blocked by default: loopback, private, link-local (including cloud metadata), unspecified, carrier-grade
    /// NAT, multicast and reserved addresses.
    /// </summary>
    public IList<string> AllowedInternalRanges { get; } = [];

    /// <summary>The maximum response body size read, in bytes. Larger bodies are truncated. Default 1 MB.</summary>
    public int MaxResponseBytes { get; set; } = 1024 * 1024;

    /// <summary>Resolves host names at connect time. Replaceable in tests.</summary>
    internal Func<string, CancellationToken, Task<IPAddress[]>> ResolveHost { get; set; } = Dns.GetHostAddressesAsync;
}
