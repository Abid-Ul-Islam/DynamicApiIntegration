using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Execution;
using DynamicApiIntegration.Core.Templating;

namespace DynamicApiIntegration.Core.Tests.Execution;

public class UriAndQueryBuilderTests
{
    [Theory]
    [InlineData("https://api.x.com/v1/", "/orders", "https://api.x.com/v1/orders")]
    [InlineData("https://api.x.com/v1", "orders", "https://api.x.com/v1/orders")]
    [InlineData("https://api.x.com/v1/", "orders", "https://api.x.com/v1/orders")]
    [InlineData("https://api.x.com/v1", "/orders", "https://api.x.com/v1/orders")]
    [InlineData("https://api.x.com", "/orders", "https://api.x.com/orders")]
    [InlineData("https://api.x.com/", "", "https://api.x.com/")]
    [InlineData("https://api.x.com:8443/v1", "orders/42", "https://api.x.com:8443/v1/orders/42")]
    public void Slash_normalization(string baseUrl, string path, string expected) =>
        Assert.Equal(expected, UriAndQueryBuilder.Build(baseUrl, path, null).AbsoluteUri);

    [Fact]
    public void Query_merge()
    {
        Assert.Equal("?a=1&b=2", UriAndQueryBuilder.Build("https://api.x.com/v1?a=1", "/orders", "b=2").Query);
        Assert.Equal("?a=1&c=3&b=2", UriAndQueryBuilder.Build("https://api.x.com/?a=1", "orders?c=3", "?b=2").Query);
        Assert.Equal("?b=2", UriAndQueryBuilder.Build("https://api.x.com/", "orders?", "&&b=2&").Query);
        Assert.Equal(string.Empty, UriAndQueryBuilder.Build("https://api.x.com/", "orders", "").Query);
    }

    [Fact]
    public void Api_key_parameter_appended_last_and_encoded()
    {
        var uri = UriAndQueryBuilder.Build("https://api.x.com/?page=2", "items", null, [new("api_key", "a&b")]);
        Assert.Equal("?page=2&api_key=a%26b", uri.Query);
    }

    [Theory]
    [InlineData("a/../../admin")]
    [InlineData("../admin")]
    [InlineData("orders#frag")]
    public void Path_leaving_the_base_or_with_fragment_fails(string path) =>
        Assert.Throws<EndpointConfigurationException>(() => UriAndQueryBuilder.Build("https://api.x.com/v1/", path, null));

    [Theory]
    [InlineData("ftp://api.x.com/")]
    [InlineData("https://user:pw@api.x.com/")]
    [InlineData("/relative")]
    [InlineData("not a url")]
    public void Invalid_base_url_fails(string baseUrl) =>
        Assert.Throws<EndpointConfigurationException>(() => UriAndQueryBuilder.Build(baseUrl, "x", null));

    [Theory]
    [InlineData("@evil.com")]
    [InlineData("//evil.com/x")]
    [InlineData("evil.com:80@")]
    [InlineData("\\\\evil.com")]
    [InlineData("%2e%2e/%2e%2e/admin")]
    [InlineData("x?y#z")]
    [InlineData("https://evil.com/")]
    public void Token_cannot_change_host_or_leave_base_path(string tokenValue)
    {
        var engine = new TokenTemplateEngine();
        var tokens = TokenSet.From([new("Id", tokenValue)]);
        var path = engine.Render("orders/{{Id}}", TemplateContext.Path, tokens).Text;
        var query = engine.Render("q={{Id}}", TemplateContext.Query, tokens).Text;

        var uri = UriAndQueryBuilder.Build("https://api.x.com/v1/", path, query);

        Assert.Equal("api.x.com", uri.Host);
        Assert.StartsWith("/v1/orders/", uri.AbsolutePath, StringComparison.Ordinal);
        Assert.Empty(uri.Fragment);
    }

    [Theory]
    [InlineData("@evil.com/x")]
    [InlineData("/\\evil.com")]
    public void Literal_template_tricks_still_stay_on_host(string path) =>
        Assert.Equal("api.x.com", UriAndQueryBuilder.Build("https://api.x.com", path, null).Host);
}
