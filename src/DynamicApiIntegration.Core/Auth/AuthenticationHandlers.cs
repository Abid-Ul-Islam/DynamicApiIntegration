using System.Text;
using DynamicApiIntegration.Core.Abstractions;
using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Validation;

namespace DynamicApiIntegration.Core.Auth;

/// <summary>Adds no credentials.</summary>
public sealed class NoAuthenticationHandler : IAuthenticationHandler
{
    /// <inheritdoc />
    public AuthType AuthType => AuthType.None;

    /// <inheritdoc />
    public ValueTask<AuthenticationResult> AuthenticateAsync(AuthenticationContext context, CancellationToken cancellationToken) =>
        ValueTask.FromResult(AuthenticationResult.Empty);
}

/// <summary><c>Authorization: Bearer &lt;token&gt;</c>.</summary>
public sealed class BearerAuthenticationHandler : IAuthenticationHandler
{
    /// <inheritdoc />
    public AuthType AuthType => AuthType.Bearer;

    /// <inheritdoc />
    public ValueTask<AuthenticationResult> AuthenticateAsync(AuthenticationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var token = Credential.Required(context.Credentials.BearerToken, nameof(EndpointAuth.BearerToken));
        return ValueTask.FromResult(new AuthenticationResult { Headers = [new("Authorization", "Bearer " + token)] });
    }
}

/// <summary><c>Authorization: Basic &lt;base64(utf8(username:password))&gt;</c>.</summary>
public sealed class BasicAuthenticationHandler : IAuthenticationHandler
{
    /// <inheritdoc />
    public AuthType AuthType => AuthType.Basic;

    /// <inheritdoc />
    public ValueTask<AuthenticationResult> AuthenticateAsync(AuthenticationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var username = Credential.Required(context.Credentials.Username, nameof(EndpointAuth.Username));
        if (username.Contains(':', StringComparison.Ordinal))
        {
            throw new ApiAuthenticationException("The Basic auth user name must not contain ':'.");
        }

        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(username + ":" + (context.Credentials.Password ?? string.Empty)));
        return ValueTask.FromResult(new AuthenticationResult { Headers = [new("Authorization", "Basic " + encoded)] });
    }
}

/// <summary>An API key in a named header.</summary>
public sealed class ApiKeyHeaderAuthenticationHandler : IAuthenticationHandler
{
    /// <inheritdoc />
    public AuthType AuthType => AuthType.ApiKeyHeader;

    /// <inheritdoc />
    public ValueTask<AuthenticationResult> AuthenticateAsync(AuthenticationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var name = context.Credentials.ApiKeyName;
        if (!HeaderEntryParser.IsValidName(name))
        {
            throw new EndpointConfigurationException("The API key header name is missing or not a valid header name.");
        }

        var value = Credential.Required(context.Credentials.ApiKeyValue, nameof(EndpointAuth.ApiKeyValue));
        return ValueTask.FromResult(new AuthenticationResult { Headers = [new(name!, value)] });
    }
}

/// <summary>An API key in a named query parameter, appended to the final URL.</summary>
public sealed class ApiKeyQueryAuthenticationHandler : IAuthenticationHandler
{
    /// <inheritdoc />
    public AuthType AuthType => AuthType.ApiKeyQuery;

    /// <inheritdoc />
    public ValueTask<AuthenticationResult> AuthenticateAsync(AuthenticationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var name = context.Credentials.ApiKeyName;
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new EndpointConfigurationException("The API key query parameter name is missing.");
        }

        var value = Credential.Required(context.Credentials.ApiKeyValue, nameof(EndpointAuth.ApiKeyValue));
        return ValueTask.FromResult(new AuthenticationResult { QueryParameters = [new(name, value)] });
    }
}

/// <summary>Finds handlers by auth type. A later handler for the same type replaces an earlier one.</summary>
public sealed class AuthHandlerFactory : IAuthHandlerFactory
{
    private readonly Dictionary<AuthType, IAuthenticationHandler> _handlers;

    /// <summary>Creates the factory with the built-in handlers, then <paramref name="handlers"/> (which may replace them).</summary>
    /// <param name="handlers">Additional or replacement handlers.</param>
    public AuthHandlerFactory(IEnumerable<IAuthenticationHandler>? handlers = null)
    {
        _handlers = new IAuthenticationHandler[]
        {
            new NoAuthenticationHandler(),
            new BearerAuthenticationHandler(),
            new BasicAuthenticationHandler(),
            new ApiKeyHeaderAuthenticationHandler(),
            new ApiKeyQueryAuthenticationHandler(),
        }.ToDictionary(h => h.AuthType);

        foreach (var handler in handlers ?? [])
        {
            _handlers[handler.AuthType] = handler;
        }
    }

    /// <inheritdoc />
    public IAuthenticationHandler GetHandler(AuthType authType) =>
        _handlers.TryGetValue(authType, out var handler)
            ? handler
            : throw new EndpointConfigurationException($"No authentication handler is registered for auth type '{authType}'.");
}

internal static class Credential
{
    public static string Required(string? value, string field) =>
        string.IsNullOrEmpty(value)
            ? throw new ApiAuthenticationException($"The credential '{field}' is empty after resolution.")
            : value;
}
