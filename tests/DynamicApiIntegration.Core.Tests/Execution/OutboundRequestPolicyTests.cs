using System.Net;
using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Execution;

namespace DynamicApiIntegration.Core.Tests.Execution;

public class OutboundRequestPolicyTests
{
    private static OutboundRequestPolicy Policy(Action<OutboundSafetyOptions>? configure = null)
    {
        var options = new OutboundSafetyOptions();
        configure?.Invoke(options);
        return new OutboundRequestPolicy(options);
    }

    [Fact]
    public void Http_base_url_rejected_by_default()
    {
        var ex = Assert.Throws<EndpointConfigurationException>(() => Policy().EnsureAllowed(new Uri("http://api.x.com/")));
        Assert.Equal(Core.Models.ErrorCategory.Configuration, ex.Category);
    }

    [Fact]
    public void Http_allowed_globally_or_per_host()
    {
        Policy(o => o.AllowInsecureHttp = true).EnsureAllowed(new Uri("http://api.x.com/"));

        var perHost = Policy(o => o.InsecureHttpHosts.Add("*.internal.test"));
        perHost.EnsureAllowed(new Uri("http://svc.internal.test/"));
        Assert.Throws<EndpointConfigurationException>(() => perHost.EnsureAllowed(new Uri("http://api.x.com/")));
    }

    [Fact]
    public void Host_allow_list()
    {
        var policy = Policy(o => o.AllowedHosts.Add("*.stripe.com"));
        policy.EnsureAllowed(new Uri("https://api.stripe.com/v1"));
        Assert.Throws<EndpointConfigurationException>(() => policy.EnsureAllowed(new Uri("https://evil.example.com/")));
        Assert.Throws<EndpointConfigurationException>(() => policy.EnsureAllowed(new Uri("https://stripe.com/")));
        Assert.Throws<EndpointConfigurationException>(() => policy.EnsureAllowed(new Uri("https://evilstripe.com/")));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.8.8.8")]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.5.4")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.1.1")]
    [InlineData("169.254.169.254")]
    [InlineData("0.0.0.0")]
    [InlineData("100.64.0.1")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("::1")]
    [InlineData("::")]
    [InlineData("fd00::1")]
    [InlineData("fe80::1%3")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("64:ff9b::a9fe:a9fe")] // NAT64 of 169.254.169.254
    [InlineData("64:ff9b::7f00:1")] // NAT64 of 127.0.0.1
    [InlineData("2002:a00:1::1")] // 6to4 of 10.0.0.1
    [InlineData("::a9fe:a9fe")] // IPv4-compatible 169.254.169.254
    [InlineData("64:ff9b:1::808:808")] // local-use NAT64
    [InlineData("2001:0:4136:e378::1")] // Teredo
    public void Internal_addresses_blocked_by_default(string address) =>
        Assert.False(Policy().IsAddressAllowed(IPAddress.Parse(address)));

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("64:ff9b::808:808")] // NAT64 of public 8.8.8.8
    [InlineData("2002:808:808::1")] // 6to4 of public 8.8.8.8
    public void Public_addresses_allowed(string address) =>
        Assert.True(Policy().IsAddressAllowed(IPAddress.Parse(address)));

    [Fact]
    public void Allowed_internal_range()
    {
        var policy = Policy(o => o.AllowedInternalRanges.Add("10.20.0.0/16"));
        Assert.True(policy.IsAddressAllowed(IPAddress.Parse("10.20.1.5")));
        Assert.False(policy.IsAddressAllowed(IPAddress.Parse("10.21.0.1")));
        Assert.False(policy.IsAddressAllowed(IPAddress.Parse("169.254.169.254")));
    }

    [Fact]
    public void Invalid_cidr_is_a_configuration_error() =>
        Assert.Throws<EndpointConfigurationException>(() => Policy(o => o.AllowedInternalRanges.Add("10.20.0.0/99")));
}
