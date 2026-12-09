namespace DynamicApiIntegration.Core.Models;

/// <summary>
/// How requests to one endpoint are authenticated. Each endpoint has at most one record, and the record
/// belongs to the endpoint's tenant.
/// </summary>
public sealed class EndpointAuth
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The endpoint this record authenticates. Unique.</summary>
    public Guid EndpointId { get; set; }

    /// <summary>The authentication scheme.</summary>
    public AuthType AuthType { get; set; } = AuthType.None;

    /// <summary>Bearer token, or a secret reference to it.</summary>
    public string? BearerToken { get; set; }

    /// <summary>Basic auth user name, or a secret reference to it.</summary>
    public string? Username { get; set; }

    /// <summary>Basic auth password, or a secret reference to it.</summary>
    public string? Password { get; set; }

    /// <summary>Header name for <see cref="AuthType.ApiKeyHeader"/>, or query parameter name for <see cref="AuthType.ApiKeyQuery"/>.</summary>
    public string? ApiKeyName { get; set; }

    /// <summary>API key, or a secret reference to it.</summary>
    public string? ApiKeyValue { get; set; }

    /// <summary>When true, the credential fields hold references resolved through the secret resolver rather than literal values.</summary>
    public bool ResolveSecretsViaResolver { get; set; }

    /// <summary>Endpoint-level extra headers: a JSON array of <see cref="HeaderEntry"/> objects.</summary>
    public string? ExtraHeadersJson { get; set; }

    /// <summary>When the record was created.</summary>
    public DateTimeOffset CreatedAtUtc { get; set; }

    /// <summary>When the record was last updated.</summary>
    public DateTimeOffset? UpdatedAtUtc { get; set; }

    /// <summary>
    /// Concurrency token. The EF Core package changes it on every save and rejects a save whose value does not match
    /// the stored one, so concurrent edits fail instead of overwriting each other. Send back the value you loaded.
    /// </summary>
    public Guid ConcurrencyStamp { get; set; }
}
