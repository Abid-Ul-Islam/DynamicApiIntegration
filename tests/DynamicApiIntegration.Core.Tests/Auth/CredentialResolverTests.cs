using DynamicApiIntegration.Core.Auth;
using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Testing;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DynamicApiIntegration.Core.Tests.Auth;

public class CredentialResolverTests
{
    private static readonly ApiEndpoint Endpoint = StoreContractTests.Endpoint("Stripe", "acme");

    private static EndpointAuth BearerAuth(string token, bool viaResolver) => new()
    {
        EndpointId = Endpoint.Id,
        AuthType = AuthType.Bearer,
        BearerToken = token,
        ResolveSecretsViaResolver = viaResolver,
    };

    [Fact]
    public async Task Secret_reference_is_resolved_with_tenant_and_field()
    {
        var resolver = new FakeSecretResolver(new Dictionary<string, string> { ["kv://payments/stripe-token"] = "tok" });
        var credentials = new CredentialResolver(resolver, new AuthenticationOptions());

        var result = await credentials.ResolveAsync(BearerAuth("kv://payments/stripe-token", true), Endpoint, "acme", default);

        Assert.Equal("tok", result.BearerToken);
        var call = Assert.Single(resolver.Calls);
        Assert.Equal("kv://payments/stripe-token", call.Reference);
        Assert.Equal("acme", call.TenantId);
        Assert.Equal("acme", call.OwnerTenantId);
        Assert.Equal("Stripe", call.EndpointName);
        Assert.Equal(nameof(EndpointAuth.BearerToken), call.Field);
    }

    [Fact]
    public async Task Rotated_secret_is_picked_up_on_the_next_execution()
    {
        var version = 1;
        var resolver = new FakeSecretResolver(_ => "token-v" + version);
        var credentials = new CredentialResolver(resolver, new AuthenticationOptions());
        var auth = BearerAuth("kv://t", true);

        Assert.Equal("token-v1", (await credentials.ResolveAsync(auth, Endpoint, "acme", default)).BearerToken);
        version = 2;
        Assert.Equal("token-v2", (await credentials.ResolveAsync(auth, Endpoint, "acme", default)).BearerToken);
    }

    [Fact]
    public async Task Resolver_failure_is_an_authentication_error_naming_the_reference_not_a_value()
    {
        var resolver = new FakeSecretResolver(_ => throw new InvalidOperationException("vault said: the secret is hunter2"));
        var credentials = new CredentialResolver(resolver, new AuthenticationOptions());

        var ex = await Assert.ThrowsAsync<ApiAuthenticationException>(() => credentials.ResolveAsync(BearerAuth("kv://payments/stripe-token", true), Endpoint, "acme", default));

        Assert.Equal(ErrorCategory.Authentication, ex.Category);
        Assert.Contains("kv://payments/stripe-token", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Literal_token_without_opt_in_is_a_configuration_error()
    {
        var credentials = new CredentialResolver(null, new AuthenticationOptions());

        var ex = await Assert.ThrowsAsync<EndpointConfigurationException>(() => credentials.ResolveAsync(BearerAuth("abc", false), Endpoint, null, default));

        Assert.Equal(ErrorCategory.Configuration, ex.Category);
        Assert.DoesNotContain("abc", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Literal_token_with_opt_in_is_used_and_startup_warning_is_logged()
    {
        var options = new AuthenticationOptions { AllowPlainTextCredentials = true };
        var credentials = new CredentialResolver(null, options);
        var logger = new ListLogger();

        options.LogStartupWarnings(logger);
        var result = await credentials.ResolveAsync(BearerAuth("abc", false), Endpoint, null, default);

        Assert.Equal("abc", result.BearerToken);
        var warning = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("AllowPlainTextCredentials", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void No_startup_warning_by_default()
    {
        var logger = new ListLogger();
        new AuthenticationOptions().LogStartupWarnings(logger);
        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task Missing_auth_defaults_to_none_or_is_an_error_when_configured()
    {
        Assert.Equal(AuthType.None, (await new CredentialResolver(null, new AuthenticationOptions()).ResolveAsync(null, Endpoint, null, default)).AuthType);

        var strict = new CredentialResolver(null, new AuthenticationOptions { TreatMissingAuthAsError = true });
        var ex = await Assert.ThrowsAsync<EndpointConfigurationException>(() => strict.ResolveAsync(null, Endpoint, null, default));
        Assert.Equal(ErrorCategory.Configuration, ex.Category);
    }

    [Fact]
    public async Task Auth_none_with_no_credentials_needs_no_opt_in()
    {
        var auth = new EndpointAuth { EndpointId = Endpoint.Id, AuthType = AuthType.None };
        Assert.Equal(AuthType.None, (await new CredentialResolver(null, new AuthenticationOptions()).ResolveAsync(auth, Endpoint, null, default)).AuthType);
    }

    [Fact]
    public async Task Only_fields_needed_by_the_auth_type_are_resolved()
    {
        var resolver = new FakeSecretResolver(r => "v:" + r.Reference);
        var auth = new EndpointAuth
        {
            EndpointId = Endpoint.Id,
            AuthType = AuthType.Basic,
            Username = "ref-user",
            Password = "ref-pass",
            BearerToken = "ref-unused",
            ResolveSecretsViaResolver = true,
        };

        var result = await new CredentialResolver(resolver, new AuthenticationOptions()).ResolveAsync(auth, Endpoint, "acme", default);

        Assert.Equal("v:ref-user", result.Username);
        Assert.Equal("v:ref-pass", result.Password);
        Assert.Equal(["ref-user", "ref-pass"], resolver.Calls.Select(c => c.Reference));
    }

    [Fact]
    public async Task Secret_resolution_without_a_registered_resolver_is_a_configuration_error()
    {
        await Assert.ThrowsAsync<EndpointConfigurationException>(() =>
            new CredentialResolver(null, new AuthenticationOptions()).ResolveAsync(BearerAuth("kv://x", true), Endpoint, null, default));
    }

    [Fact]
    public async Task Default_resolver_reads_environment_and_configuration()
    {
        var name = "DYNAPI_TEST_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(name, "from-env");
        try
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("Partners:Stripe:Token", "from-config")]).Build();
            var resolver = new DefaultSecretResolver(configuration);

            Assert.Equal("from-env", await resolver.ResolveAsync(new("env:" + name, null, null, "f", null), default));
            Assert.Equal("from-config", await resolver.ResolveAsync(new("config:Partners:Stripe:Token", null, null, "f", null), default));
            await Assert.ThrowsAsync<NotSupportedException>(async () => await resolver.ResolveAsync(new("kv://x", null, null, "f", null), default));
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Fact]
    public async Task Data_protection_round_trip_is_bound_to_the_owning_tenant()
    {
        var resolver = new DataProtectionSecretResolver(new EphemeralDataProtectionProvider());
        var acmeCipher = resolver.Protect("acme-token", "acme");
        var sharedCipher = resolver.Protect("shared-token", null);

        Assert.Equal("acme-token", await resolver.ResolveAsync(new(acmeCipher, "acme", "Stripe", "BearerToken", "acme"), default));
        Assert.Equal("shared-token", await resolver.ResolveAsync(new(sharedCipher, "acme", "Analytics", "BearerToken", null), default));
        Assert.NotEqual("acme-token", acmeCipher);

        // Acme's ciphertext pasted into a Globex record cannot be decrypted.
        var credentials = new CredentialResolver(resolver, new AuthenticationOptions());
        var globexEndpoint = StoreContractTests.Endpoint("Stripe", "globex");
        var stolen = new EndpointAuth { EndpointId = globexEndpoint.Id, AuthType = AuthType.Bearer, BearerToken = acmeCipher, ResolveSecretsViaResolver = true };
        await Assert.ThrowsAsync<ApiAuthenticationException>(() => credentials.ResolveAsync(stolen, globexEndpoint, "globex", default));
    }
}

internal sealed class ListLogger : ILogger
{
    public List<(LogLevel Level, string Message)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entries.Add((logLevel, formatter(state, exception)));
}

internal sealed class ListLogger<T> : ILogger<T>
{
    private readonly ListLogger _inner = new();

    public List<(LogLevel Level, string Message)> Entries => _inner.Entries;

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        _inner.Log(logLevel, eventId, state, exception, formatter);
}
