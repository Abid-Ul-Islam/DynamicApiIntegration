using DynamicApiIntegration.Core.Abstractions;
using DynamicApiIntegration.Core.Auth;
using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Execution;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Templating;
using DynamicApiIntegration.Core.Tests.Auth;
using DynamicApiIntegration.Testing;

namespace DynamicApiIntegration.Core.Tests.Execution;

public class HeaderCollectionBuilderTests
{
    private readonly ListLogger<HeaderCollectionBuilder> _logger = new();
    private readonly ApiEndpoint _endpoint = StoreContractTests.Endpoint("Partner", "acme");

    private HeaderCollectionBuilder Builder(AuthenticationOptions? options = null, FakeSecretResolver? secrets = null)
    {
        options ??= new AuthenticationOptions();
        return new HeaderCollectionBuilder(new TokenTemplateEngine(), new CredentialResolver(secrets, options), options, _logger);
    }

    private static HeaderEntry H(string name, string value, HeaderMergeBehavior behavior = HeaderMergeBehavior.Replace, bool secret = false) =>
        new() { Name = name, Value = value, Behavior = behavior, IsSecret = secret };

    private static List<(string, string)> Pairs(HeaderBuildResult result) => result.Headers.Select(h => (h.Name, h.Value)).ToList();

    [Fact]
    public async Task Distinct_headers_from_all_levels()
    {
        var result = await Builder().BuildAsync(new HeaderBuildContext
        {
            Endpoint = _endpoint,
            EndpointHeaders = [H("X-Api-Version", "2")],
            SubscriptionHeaders = [H("Idempotency-Key", "{{RequestId}}")],
            RuntimeHeaders = [H("X-Trace", "t1")],
            Tokens = TokenSet.From([new("RequestId", "r-1")]),
        }, default);

        Assert.Equal([("X-Api-Version", "2"), ("Idempotency-Key", "r-1"), ("X-Trace", "t1")], Pairs(result));
    }

    [Fact]
    public async Task Subscription_replaces_endpoint_header_case_insensitively()
    {
        var result = await Builder().BuildAsync(new HeaderBuildContext
        {
            Endpoint = _endpoint,
            EndpointHeaders = [H("X-Region", "us")],
            SubscriptionHeaders = [H("x-region", "eu")],
        }, default);

        Assert.Equal([("x-region", "eu")], Pairs(result));
    }

    [Fact]
    public async Task Repeated_header_is_appended()
    {
        var result = await Builder().BuildAsync(new HeaderBuildContext
        {
            Endpoint = _endpoint,
            EndpointHeaders = [H("X-Custom-Tag", "a", HeaderMergeBehavior.Append)],
            RuntimeHeaders = [H("X-Custom-Tag", "b", HeaderMergeBehavior.Append)],
        }, default);

        using var request = new HttpRequestMessage(HttpMethod.Get, "https://x.test/");
        result.ApplyTo(request);
        Assert.Equal(["a", "b"], request.Headers.GetValues("X-Custom-Tag"));
    }

    [Fact]
    public async Task Extra_authorization_header_is_ignored_and_a_warning_is_logged()
    {
        var result = await Builder().BuildAsync(new HeaderBuildContext
        {
            Endpoint = _endpoint,
            RuntimeHeaders = [H("Authorization", "Bearer evil")],
            Authentication = new AuthenticationResult { Headers = [new("Authorization", "Bearer good")] },
        }, default);

        Assert.Equal([("Authorization", "Bearer good")], Pairs(result));
        Assert.Contains(_logger.Entries, e => e.Message.Contains("Authorization", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Auth_header_override_when_explicitly_allowed()
    {
        var result = await Builder(new AuthenticationOptions { AllowAuthHeaderOverride = true }).BuildAsync(new HeaderBuildContext
        {
            Endpoint = _endpoint,
            RuntimeHeaders = [H("Authorization", "Bearer custom")],
            Authentication = new AuthenticationResult { Headers = [new("Authorization", "Bearer good")] },
        }, default);

        Assert.Equal([("Authorization", "Bearer custom")], Pairs(result));
    }

    [Fact]
    public async Task Auth_headers_are_always_redacted_in_logs()
    {
        var result = await Builder().BuildAsync(new HeaderBuildContext
        {
            Endpoint = _endpoint,
            Authentication = new AuthenticationResult { Headers = [new("X-Api-Key", "k1")] },
        }, default);

        Assert.Equal(Redaction.Marker, Assert.Single(result.Headers).LoggedValue);
    }

    [Fact]
    public async Task Content_type_override_is_set_on_the_body()
    {
        var result = await Builder().BuildAsync(new HeaderBuildContext
        {
            Endpoint = _endpoint,
            SubscriptionHeaders = [H("Content-Type", "application/vnd.partner+json"), H("X-Other", "1")],
        }, default);

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://x.test/") { Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json") };
        result.ApplyTo(request);

        Assert.Equal("application/vnd.partner+json", request.Content.Headers.ContentType?.MediaType);
        Assert.True(request.Headers.Contains("X-Other"));
        Assert.False(request.Headers.NonValidated.Contains("Content-Type"));
    }

    [Fact]
    public async Task Content_header_without_body_is_dropped_with_a_warning()
    {
        var result = await Builder().BuildAsync(new HeaderBuildContext
        {
            Endpoint = _endpoint,
            SubscriptionHeaders = [H("Content-Language", "nl")],
        }, default);

        using var request = new HttpRequestMessage(HttpMethod.Get, "https://x.test/");
        result.ApplyTo(request);

        Assert.Null(request.Content);
        Assert.Contains(_logger.Entries, e => e.Message.Contains("Content-Language", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Host")]
    [InlineData("Content-Length")]
    [InlineData("Transfer-Encoding")]
    public async Task Headers_controlled_by_the_http_stack_are_dropped(string name)
    {
        var result = await Builder().BuildAsync(new HeaderBuildContext { Endpoint = _endpoint, RuntimeHeaders = [H(name, "evil.test")] }, default);

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://x.test/") { Content = new StringContent("{}") };
        result.ApplyTo(request);

        Assert.False(request.Headers.NonValidated.Contains(name));
        Assert.Null(request.Headers.Host);
    }

    [Fact]
    public async Task Token_value_with_crlf_fails_before_sending()
    {
        var ex = await Assert.ThrowsAsync<EndpointConfigurationException>(() => Builder().BuildAsync(new HeaderBuildContext
        {
            Endpoint = _endpoint,
            SubscriptionHeaders = [H("X-Name", "{{Name}}")],
            Tokens = TokenSet.From([new("Name", "x\r\nX-Admin: 1")]),
        }, default));

        Assert.Equal(ErrorCategory.Configuration, ex.Category);
    }

    [Theory]
    [InlineData("Bad Name")]
    [InlineData("X-A\r\nX-B")]
    [InlineData("")]
    public async Task Invalid_runtime_header_name_fails(string name)
    {
        await Assert.ThrowsAsync<EndpointConfigurationException>(() =>
            Builder().BuildAsync(new HeaderBuildContext { Endpoint = _endpoint, RuntimeHeaders = [H(name, "v")] }, default));
    }

    [Fact]
    public async Task Secret_partner_header_is_resolved_and_redacted()
    {
        var secrets = new FakeSecretResolver(new Dictionary<string, string> { ["kv://partner/secret"] = "s3cr3t" });
        var result = await Builder(secrets: secrets).BuildAsync(new HeaderBuildContext
        {
            Endpoint = _endpoint,
            TenantId = "acme",
            EndpointHeaders = [H("X-Partner-Secret", "kv://partner/secret", secret: true)],
        }, default);

        var header = Assert.Single(result.Headers);
        Assert.Equal("s3cr3t", header.Value);
        Assert.Equal(Redaction.Marker, header.LoggedValue);
        var call = Assert.Single(secrets.Calls);
        Assert.Equal("Header:X-Partner-Secret", call.Field);
        Assert.Equal("acme", call.OwnerTenantId);
    }

    [Fact]
    public async Task Secret_header_resolving_to_crlf_is_rejected()
    {
        var secrets = new FakeSecretResolver(_ => "a\r\nX-Admin: 1");
        await Assert.ThrowsAsync<EndpointConfigurationException>(() => Builder(secrets: secrets).BuildAsync(new HeaderBuildContext
        {
            Endpoint = _endpoint,
            EndpointHeaders = [H("X-Partner-Secret", "kv://x", secret: true)],
        }, default));
    }

    [Fact]
    public async Task Templated_header_with_sensitive_token_is_redacted_in_logs()
    {
        var result = await Builder().BuildAsync(new HeaderBuildContext
        {
            Endpoint = _endpoint,
            RuntimeHeaders = [H("X-Customer", "cust-{{Ssn}}")],
            Tokens = TokenSet.From([new("Ssn", "123-45-6789")], sensitive: ["Ssn"]),
        }, default);

        var header = Assert.Single(result.Headers);
        Assert.Equal("cust-123-45-6789", header.Value);
        Assert.Equal("cust-" + Redaction.Marker, header.LoggedValue);
    }
}
