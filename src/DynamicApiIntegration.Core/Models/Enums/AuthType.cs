namespace DynamicApiIntegration.Core.Models;

/// <summary>How requests to an endpoint are authenticated.</summary>
public enum AuthType
{
    /// <summary>No credentials are sent.</summary>
    None = 0,

    /// <summary><c>Authorization: Bearer &lt;token&gt;</c>.</summary>
    Bearer = 1,

    /// <summary><c>Authorization: Basic &lt;base64(username:password)&gt;</c>.</summary>
    Basic = 2,

    /// <summary>An API key sent in a named request header.</summary>
    ApiKeyHeader = 3,

    /// <summary>An API key sent as a named query string parameter.</summary>
    ApiKeyQuery = 4,
}
