using DynamicApiIntegration.Core.Abstractions;
using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Auth;

/// <summary>
/// Turns an endpoint's auth record into credential values: through the secret resolver when the record says so,
/// otherwise as literals (only when plain-text credentials are allowed). Only the fields the auth type needs are
/// resolved.
/// </summary>
public sealed class CredentialResolver
{
    private readonly ISecretResolver? _secretResolver;
    private readonly AuthenticationOptions _options;

    /// <summary>Creates the resolver.</summary>
    /// <param name="secretResolver">The registered secret resolver, if any.</param>
    /// <param name="options">Authentication options.</param>
    public CredentialResolver(ISecretResolver? secretResolver, AuthenticationOptions options)
    {
        _secretResolver = secretResolver;
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>Resolves the credentials of an endpoint.</summary>
    /// <param name="auth">The auth record, or null when the endpoint has none.</param>
    /// <param name="endpoint">The endpoint the record belongs to.</param>
    /// <param name="tenantId">The tenant the execution runs for, passed to the secret resolver.</param>
    /// <param name="cancellationToken">Cancels resolution.</param>
    /// <exception cref="EndpointConfigurationException">Auth is missing and required, plain text is refused, or no secret resolver is registered.</exception>
    /// <exception cref="ApiAuthenticationException">The secret resolver failed.</exception>
    public async Task<ResolvedCredentials> ResolveAsync(EndpointAuth? auth, ApiEndpoint endpoint, string? tenantId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var endpointName = endpoint.Name;
        if (auth is null)
        {
            return _options.TreatMissingAuthAsError
                ? throw new EndpointConfigurationException($"Endpoint '{endpointName}' has no authentication record.")
                : ResolvedCredentials.None;
        }

        var fields = FieldsFor(auth);
        if (!auth.ResolveSecretsViaResolver)
        {
            if (!_options.AllowPlainTextCredentials && fields.Any(f => !string.IsNullOrEmpty(f.Value)))
            {
                throw new EndpointConfigurationException(
                    $"Endpoint '{endpointName}' stores plain-text credentials. Store secret references and set ResolveSecretsViaResolver, or enable AllowPlainTextCredentials.");
            }

            return Build(auth, fields.ToDictionary(f => f.Name, f => f.Value));
        }

        var resolved = new Dictionary<string, string?>();
        foreach (var (name, reference) in fields)
        {
            resolved[name] = string.IsNullOrEmpty(reference)
                ? reference
                : await ResolveSecretAsync(new SecretReference(reference, tenantId, endpointName, name, endpoint.TenantId), cancellationToken).ConfigureAwait(false);
        }

        return Build(auth, resolved);
    }

    /// <summary>Resolves one secret through the registered resolver.</summary>
    /// <param name="reference">The reference.</param>
    /// <param name="cancellationToken">Cancels resolution.</param>
    /// <exception cref="EndpointConfigurationException">No secret resolver is registered.</exception>
    /// <exception cref="ApiAuthenticationException">The resolver failed.</exception>
    public async Task<string?> ResolveSecretAsync(SecretReference reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (_secretResolver is null)
        {
            throw new EndpointConfigurationException($"'{reference.Field}' must be resolved through a secret resolver, but none is registered.");
        }

        try
        {
            return await _secretResolver.ResolveAsync(reference, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not DynamicApiException)
        {
            throw new ApiAuthenticationException(
                $"The secret resolver failed for reference '{reference.Reference}' ({reference.Field}): {ex.GetType().Name}.", ex);
        }
    }

    private static List<(string Name, string? Value)> FieldsFor(EndpointAuth auth) => auth.AuthType switch
    {
        AuthType.Bearer => [(nameof(EndpointAuth.BearerToken), auth.BearerToken)],
        AuthType.Basic => [(nameof(EndpointAuth.Username), auth.Username), (nameof(EndpointAuth.Password), auth.Password)],
        AuthType.ApiKeyHeader or AuthType.ApiKeyQuery => [(nameof(EndpointAuth.ApiKeyValue), auth.ApiKeyValue)],
        _ => [],
    };

    private static ResolvedCredentials Build(EndpointAuth auth, Dictionary<string, string?> values) => new()
    {
        AuthType = auth.AuthType,
        ApiKeyName = auth.ApiKeyName,
        BearerToken = values.GetValueOrDefault(nameof(EndpointAuth.BearerToken)),
        Username = values.GetValueOrDefault(nameof(EndpointAuth.Username)),
        Password = values.GetValueOrDefault(nameof(EndpointAuth.Password)),
        ApiKeyValue = values.GetValueOrDefault(nameof(EndpointAuth.ApiKeyValue)),
    };
}
