using DynamicApiIntegration.Core.Exceptions;

namespace DynamicApiIntegration.Core.Execution;

/// <summary>
/// Composes the final request URL from the base URL, the rendered relative path, the rendered query template and
/// parameters added by authentication, and checks that the result still points at the endpoint.
/// </summary>
public static class UriAndQueryBuilder
{
    /// <summary>Builds the URL.</summary>
    /// <param name="baseUrl">The endpoint base URL.</param>
    /// <param name="relativePath">The rendered relative path; may carry its own query after '?'.</param>
    /// <param name="query">The rendered query template, with or without a leading '?'.</param>
    /// <param name="extraParameters">Parameters to append (for example an API key), URL-encoded here.</param>
    /// <exception cref="EndpointConfigurationException">
    /// The base URL is invalid, or the result has a different scheme, host or port, user info, a fragment,
    /// or a path outside the base path.
    /// </exception>
    public static Uri Build(string baseUrl, string? relativePath, string? query, IEnumerable<KeyValuePair<string, string>>? extraParameters = null)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri)
            || (baseUri.Scheme != Uri.UriSchemeHttps && baseUri.Scheme != Uri.UriSchemeHttp)
            || baseUri.UserInfo.Length > 0
            || baseUri.Fragment.Length > 0)
        {
            throw new EndpointConfigurationException("The endpoint base URL must be an absolute http(s) URL without user info or fragment.");
        }

        var path = relativePath ?? string.Empty;
        if (path.Contains('#', StringComparison.Ordinal))
        {
            throw new EndpointConfigurationException("The rendered path must not contain a fragment ('#').");
        }

        var pathQuery = string.Empty;
        var q = path.IndexOf('?', StringComparison.Ordinal);
        if (q >= 0)
        {
            pathQuery = path[(q + 1)..];
            path = path[..q];
        }

        var basePath = baseUri.AbsolutePath;
        var finalPath = path.Length == 0 ? basePath : basePath.TrimEnd('/') + "/" + path.TrimStart('/');

        var queryText = MergeQuery(baseUri.Query, pathQuery, query);
        if (extraParameters is not null)
        {
            queryText = QueryStringBuilder.Append(queryText, extraParameters);
        }

        if (queryText.Contains('#', StringComparison.Ordinal))
        {
            throw new EndpointConfigurationException("The rendered query must not contain a fragment ('#').");
        }

        var text = baseUri.GetLeftPart(UriPartial.Authority) + finalPath + (queryText.Length > 0 ? "?" + queryText : string.Empty);
        if (!Uri.TryCreate(text, UriKind.Absolute, out var result))
        {
            throw new EndpointConfigurationException("The rendered URL is not a valid absolute URL.");
        }

        if (!string.Equals(result.Scheme, baseUri.Scheme, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(result.IdnHost, baseUri.IdnHost, StringComparison.OrdinalIgnoreCase)
            || result.Port != baseUri.Port
            || result.UserInfo.Length > 0)
        {
            throw new EndpointConfigurationException("The rendered URL does not point at the endpoint's host.");
        }

        var baseDirectory = basePath.TrimEnd('/');
        if (!(result.AbsolutePath.Equals(basePath, StringComparison.Ordinal)
            || result.AbsolutePath.Equals(baseDirectory, StringComparison.Ordinal)
            || result.AbsolutePath.StartsWith(baseDirectory + "/", StringComparison.Ordinal)))
        {
            throw new EndpointConfigurationException("The rendered path leaves the endpoint's base path.");
        }

        return result;
    }

    /// <summary>
    /// Composes a URL the same way as <see cref="Build"/> but without validating it, for logging (for example from
    /// redacted path and query text). Returns null when the base URL is not absolute.
    /// </summary>
    internal static string? ComposeForLog(string baseUrl, string? relativePath, string? query, IEnumerable<KeyValuePair<string, string>>? extraParameters)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri))
        {
            return null;
        }

        var path = relativePath ?? string.Empty;
        var pathQuery = string.Empty;
        var q = path.IndexOf('?', StringComparison.Ordinal);
        if (q >= 0)
        {
            pathQuery = path[(q + 1)..];
            path = path[..q];
        }

        var finalPath = path.Length == 0 ? baseUri.AbsolutePath : baseUri.AbsolutePath.TrimEnd('/') + "/" + path.TrimStart('/');
        var queryText = MergeQuery(baseUri.Query, pathQuery, query);
        if (extraParameters is not null)
        {
            queryText = QueryStringBuilder.Append(queryText, extraParameters);
        }

        return baseUri.GetLeftPart(UriPartial.Authority) + finalPath + (queryText.Length > 0 ? "?" + queryText : string.Empty);
    }

    private static string MergeQuery(params string?[] parts) =>
        string.Join('&', parts
            .Where(p => !string.IsNullOrEmpty(p))
            .SelectMany(p => p!.TrimStart('?').Split('&'))
            .Where(p => p.Length > 0));
}
