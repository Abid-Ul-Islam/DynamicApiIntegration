using System.Text;
using DynamicApiIntegration.Core.Abstractions;
using DynamicApiIntegration.Core.Auth;
using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Execution;
using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Tests.Auth;

public class AuthenticationHandlerTests
{
    private readonly AuthHandlerFactory _factory = new();

    private ValueTask<AuthenticationResult> Authenticate(ResolvedCredentials credentials) =>
        _factory.GetHandler(credentials.AuthType).AuthenticateAsync(new AuthenticationContext { Credentials = credentials }, default);

    [Fact]
    public async Task Bearer_header_set()
    {
        var result = await Authenticate(new ResolvedCredentials { AuthType = AuthType.Bearer, BearerToken = "abc" });
        Assert.Equal([new("Authorization", "Bearer abc")], result.Headers);
        Assert.Empty(result.QueryParameters);
    }

    [Fact]
    public async Task Basic_with_non_ascii_credentials_uses_utf8()
    {
        var result = await Authenticate(new ResolvedCredentials { AuthType = AuthType.Basic, Username = "jürgen", Password = "p:ss" });
        var expected = Convert.ToBase64String(Encoding.UTF8.GetBytes("jürgen:p:ss"));
        Assert.Equal([new("Authorization", "Basic " + expected)], result.Headers);
    }

    [Fact]
    public async Task Basic_user_name_with_colon_is_an_authentication_error()
    {
        await Assert.ThrowsAsync<ApiAuthenticationException>(async () =>
            await Authenticate(new ResolvedCredentials { AuthType = AuthType.Basic, Username = "a:b", Password = "x" }));
    }

    [Fact]
    public async Task Custom_api_key_header()
    {
        var result = await Authenticate(new ResolvedCredentials { AuthType = AuthType.ApiKeyHeader, ApiKeyName = "X-Api-Key", ApiKeyValue = "k1" });
        Assert.Equal([new("X-Api-Key", "k1")], result.Headers);
    }

    [Fact]
    public async Task Api_key_query_keeps_existing_parameters_and_encodes_value()
    {
        var result = await Authenticate(new ResolvedCredentials { AuthType = AuthType.ApiKeyQuery, ApiKeyName = "api_key", ApiKeyValue = "a&b" });

        Assert.Empty(result.Headers);
        Assert.Equal("page=2&api_key=a%26b", QueryStringBuilder.Append("?page=2", result.QueryParameters));
        Assert.Equal("api_key=a%26b", QueryStringBuilder.Append(null, result.QueryParameters));
    }

    [Fact]
    public async Task None_adds_nothing()
    {
        var result = await Authenticate(ResolvedCredentials.None);
        Assert.Empty(result.Headers);
        Assert.Empty(result.QueryParameters);
    }

    [Theory]
    [InlineData(AuthType.Bearer)]
    [InlineData(AuthType.Basic)]
    [InlineData(AuthType.ApiKeyHeader)]
    [InlineData(AuthType.ApiKeyQuery)]
    public async Task Empty_credential_after_resolution_is_an_authentication_error(AuthType type)
    {
        var ex = await Assert.ThrowsAsync<ApiAuthenticationException>(async () =>
            await Authenticate(new ResolvedCredentials { AuthType = type, ApiKeyName = "X-Key", BearerToken = "", ApiKeyValue = "", Username = "" }));
        Assert.Equal(ErrorCategory.Authentication, ex.Category);
    }

    [Fact]
    public void Custom_handler_replaces_built_in()
    {
        var custom = new BearerLikeHandler();
        Assert.Same(custom, new AuthHandlerFactory([custom]).GetHandler(AuthType.Bearer));
    }

    [Fact]
    public void Resolved_credentials_never_print_values()
    {
        var text = new ResolvedCredentials { AuthType = AuthType.Bearer, BearerToken = "abc123" }.ToString();
        Assert.DoesNotContain("abc123", text, StringComparison.Ordinal);
    }

    private sealed class BearerLikeHandler : IAuthenticationHandler
    {
        public AuthType AuthType => AuthType.Bearer;

        public ValueTask<AuthenticationResult> AuthenticateAsync(AuthenticationContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult(AuthenticationResult.Empty);
    }
}
