using DynamicApiIntegration.Core.Abstractions;
using Microsoft.Extensions.Configuration;

namespace DynamicApiIntegration.Core.Auth;

/// <summary>
/// Resolves <c>env:NAME</c> from environment variables and <c>config:Section:Key</c> from <see cref="IConfiguration"/>
/// (so user secrets, Key Vault configuration providers and the like work). Other references are an error.
/// </summary>
public sealed class DefaultSecretResolver : ISecretResolver
{
    private readonly IConfiguration? _configuration;

    /// <summary>Creates the resolver.</summary>
    /// <param name="configuration">The configuration for <c>config:</c> references, if any.</param>
    public DefaultSecretResolver(IConfiguration? configuration = null)
    {
        _configuration = configuration;
    }

    /// <inheritdoc />
    public ValueTask<string?> ResolveAsync(SecretReference reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);
        cancellationToken.ThrowIfCancellationRequested();
        var value = reference.Reference;
        if (value.StartsWith("env:", StringComparison.Ordinal))
        {
            return ValueTask.FromResult(Environment.GetEnvironmentVariable(value[4..]));
        }

        if (value.StartsWith("config:", StringComparison.Ordinal))
        {
            if (_configuration is null)
            {
                throw new InvalidOperationException("A 'config:' secret reference needs an IConfiguration.");
            }

            return ValueTask.FromResult(_configuration[value[7..]]);
        }

        throw new NotSupportedException("Unsupported secret reference scheme. Use 'env:' or 'config:', or register a custom ISecretResolver.");
    }
}
