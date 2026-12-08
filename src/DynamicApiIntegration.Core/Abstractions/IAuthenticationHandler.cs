using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Abstractions;

/// <summary>Credential values after secret resolution. Never log these.</summary>
public sealed class ResolvedCredentials
{
    /// <summary>The auth type.</summary>
    public AuthType AuthType { get; init; }

    /// <summary>Bearer token.</summary>
    public string? BearerToken { get; init; }

    /// <summary>Basic user name.</summary>
    public string? Username { get; init; }

    /// <summary>Basic password.</summary>
    public string? Password { get; init; }

    /// <summary>API key header or query parameter name.</summary>
    public string? ApiKeyName { get; init; }

    /// <summary>API key value.</summary>
    public string? ApiKeyValue { get; init; }

    /// <summary>No credentials.</summary>
    public static ResolvedCredentials None { get; } = new() { AuthType = AuthType.None };

    /// <inheritdoc />
    public override string ToString() => $"ResolvedCredentials {{ AuthType = {AuthType} }}";
}

/// <summary>What an authentication handler is asked to authenticate.</summary>
public sealed class AuthenticationContext
{
    /// <summary>The resolved credentials.</summary>
    public required ResolvedCredentials Credentials { get; init; }

    /// <summary>The tenant, or null.</summary>
    public string? TenantId { get; init; }

    /// <summary>The endpoint name.</summary>
    public string? EndpointName { get; init; }
}

/// <summary>What authentication adds to a request. Every value is sensitive.</summary>
public sealed class AuthenticationResult
{
    /// <summary>Headers to set. They win over extra headers with the same name unless override is allowed.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; init; } = [];

    /// <summary>Query parameters to append to the final URL.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> QueryParameters { get; init; } = [];

    /// <summary>Adds nothing.</summary>
    public static AuthenticationResult Empty { get; } = new();
}

/// <summary>Applies one authentication scheme. Implement to add schemes such as OAuth2 or HMAC signing.</summary>
public interface IAuthenticationHandler
{
    /// <summary>The scheme this handler applies.</summary>
    AuthType AuthType { get; }

    /// <summary>Produces the headers and query parameters for a request.</summary>
    /// <param name="context">The resolved credentials and execution context.</param>
    /// <param name="cancellationToken">Cancels authentication.</param>
    /// <exception cref="Exceptions.ApiAuthenticationException">A required credential is missing or invalid.</exception>
    ValueTask<AuthenticationResult> AuthenticateAsync(AuthenticationContext context, CancellationToken cancellationToken);
}

/// <summary>Finds the handler for an auth type.</summary>
public interface IAuthHandlerFactory
{
    /// <summary>Gets the handler for an auth type.</summary>
    /// <param name="authType">The auth type.</param>
    /// <exception cref="Exceptions.EndpointConfigurationException">No handler is registered for the type.</exception>
    IAuthenticationHandler GetHandler(AuthType authType);
}
