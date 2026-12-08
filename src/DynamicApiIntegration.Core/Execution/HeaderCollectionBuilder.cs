using DynamicApiIntegration.Core.Abstractions;
using DynamicApiIntegration.Core.Auth;
using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Templating;
using DynamicApiIntegration.Core.Validation;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DynamicApiIntegration.Core.Execution;

/// <summary>The header sources for one request.</summary>
public sealed class HeaderBuildContext
{
    /// <summary>The endpoint; its tenant owns endpoint and subscription headers.</summary>
    public required ApiEndpoint Endpoint { get; init; }

    /// <summary>The tenant the execution runs for.</summary>
    public string? TenantId { get; init; }

    /// <summary>Endpoint-level extra headers (from the auth record).</summary>
    public IReadOnlyList<HeaderEntry> EndpointHeaders { get; init; } = [];

    /// <summary>Subscription-level extra headers.</summary>
    public IReadOnlyList<HeaderEntry> SubscriptionHeaders { get; init; } = [];

    /// <summary>Runtime extra headers from the execution request.</summary>
    public IReadOnlyList<HeaderEntry> RuntimeHeaders { get; init; } = [];

    /// <summary>The idempotency header, applied after runtime headers and sent as is (not rendered as a template).</summary>
    public HeaderEntry? IdempotencyHeader { get; init; }

    /// <summary>What authentication adds; applied last.</summary>
    public AuthenticationResult Authentication { get; init; } = AuthenticationResult.Empty;

    /// <summary>Token values for header templates.</summary>
    public TokenSet Tokens { get; init; } = TokenSet.Empty;

    /// <summary>Template rendering options.</summary>
    public TemplateRenderOptions? RenderOptions { get; init; }
}

/// <summary>One outbound header value.</summary>
/// <param name="Name">The header name.</param>
/// <param name="Value">The value to send.</param>
/// <param name="LoggedValue">The value to log: redacted for authentication, secret headers and sensitive tokens.</param>
public sealed record BuiltHeader(string Name, string Value, string LoggedValue);

/// <summary>The merged headers of one request, in application order.</summary>
public sealed class HeaderBuildResult
{
    private static readonly HashSet<string> s_restricted = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Content-Length", "Transfer-Encoding", "Connection", "Keep-Alive", "Upgrade", "TE", "Trailer", "Proxy-Connection",
    };

    private static readonly HashSet<string> s_contentHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Allow", "Content-Disposition", "Content-Encoding", "Content-Language", "Content-Location", "Content-MD5", "Content-Range",
        "Content-Type", "Expires", "Last-Modified",
    };

    private readonly ILogger _logger;

    internal HeaderBuildResult(IReadOnlyList<BuiltHeader> headers, ILogger logger)
    {
        Headers = headers;
        _logger = logger;
    }

    /// <summary>The headers, in order. Several entries may share a name (appended values).</summary>
    public IReadOnlyList<BuiltHeader> Headers { get; }

    /// <summary>
    /// Sets the headers on a request: content headers on the body (dropped with a warning when there is no body),
    /// headers controlled by the HTTP stack (<c>Host</c>, <c>Content-Length</c>, ...) dropped with a warning, the rest
    /// on the request. Call once per attempt on a freshly built request.
    /// </summary>
    /// <param name="request">The request.</param>
    public void ApplyTo(HttpRequestMessage request)
    {
        ArgumentNullException.ThrowIfNull(request);
        foreach (var group in Headers.GroupBy(h => h.Name, StringComparer.OrdinalIgnoreCase))
        {
            var values = group.Select(h => h.Value).ToList();
            if (s_restricted.Contains(group.Key))
            {
                AuthLog.RestrictedHeaderDropped(_logger, group.Key);
            }
            else if (s_contentHeaders.Contains(group.Key))
            {
                if (request.Content is null)
                {
                    AuthLog.ContentHeaderDropped(_logger, group.Key);
                    continue;
                }

                request.Content.Headers.Remove(group.Key);
                request.Content.Headers.TryAddWithoutValidation(group.Key, values);
            }
            else
            {
                request.Headers.Remove(group.Key);
                request.Headers.TryAddWithoutValidation(group.Key, values);
            }
        }
    }
}

/// <summary>
/// Merges headers in a fixed order (endpoint, subscription, runtime, then authentication). <c>Replace</c> removes earlier
/// values of the same name; <c>Append</c> adds alongside them. Authentication headers win over extra headers unless
/// override is allowed. Values are rendered as templates, secret values are resolved through the secret resolver, and
/// any control character after substitution fails the execution.
/// </summary>
public sealed class HeaderCollectionBuilder : IHeaderCollectionBuilder
{
    private readonly ITemplateEngine _templates;
    private readonly CredentialResolver _credentials;
    private readonly AuthenticationOptions _options;
    private readonly ILogger _logger;

    /// <summary>Creates the builder.</summary>
    /// <param name="templates">The template engine.</param>
    /// <param name="credentials">Resolves secret header values.</param>
    /// <param name="options">Authentication options.</param>
    /// <param name="logger">The logger.</param>
    public HeaderCollectionBuilder(ITemplateEngine templates, CredentialResolver credentials, AuthenticationOptions options, ILogger<HeaderCollectionBuilder>? logger = null)
    {
        _templates = templates ?? throw new ArgumentNullException(nameof(templates));
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    /// <inheritdoc />
    public async Task<HeaderBuildResult> BuildAsync(HeaderBuildContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var headers = new List<BuiltHeader>();
        var levels = new[]
        {
            (context.EndpointHeaders, context.Endpoint.TenantId),
            (context.SubscriptionHeaders, context.Endpoint.TenantId),
            (context.RuntimeHeaders, context.TenantId),
        };

        foreach (var (entries, ownerTenant) in levels)
        {
            foreach (var entry in entries)
            {
                var header = await BuildAsync(entry, ownerTenant, context, cancellationToken).ConfigureAwait(false);
                if (entry.Behavior == HeaderMergeBehavior.Replace)
                {
                    headers.RemoveAll(h => h.Name.Equals(header.Name, StringComparison.OrdinalIgnoreCase));
                }

                headers.Add(header);
            }
        }

        if (context.IdempotencyHeader is { } idempotency)
        {
            CheckName(idempotency.Name);
            CheckValue(idempotency.Name, idempotency.Value);
            headers.RemoveAll(h => h.Name.Equals(idempotency.Name, StringComparison.OrdinalIgnoreCase));
            headers.Add(new BuiltHeader(idempotency.Name, idempotency.Value, idempotency.Value));
        }

        foreach (var (name, value) in context.Authentication.Headers)
        {
            CheckName(name);
            CheckValue(name, value);
            var overridden = headers.Any(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (overridden && _options.AllowAuthHeaderOverride)
            {
                continue;
            }

            if (overridden)
            {
                AuthLog.ExtraHeaderOverridden(_logger, name);
                headers.RemoveAll(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            }

            headers.Add(new BuiltHeader(name, value, Redaction.Marker));
        }

        return new HeaderBuildResult(headers, _logger);
    }

    private async Task<BuiltHeader> BuildAsync(HeaderEntry entry, string? ownerTenant, HeaderBuildContext context, CancellationToken cancellationToken)
    {
        CheckName(entry.Name);
        var rendered = _templates.Render(entry.Value, TemplateContext.Header, context.Tokens, context.RenderOptions);
        if (!entry.IsSecret)
        {
            return new BuiltHeader(entry.Name, rendered.Text, rendered.RedactedText);
        }

        var reference = new SecretReference(rendered.Text, context.TenantId, context.Endpoint.Name, "Header:" + entry.Name, ownerTenant);
        var secret = await _credentials.ResolveSecretAsync(reference, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(secret))
        {
            throw new ApiAuthenticationException($"The secret header '{entry.Name}' resolved to an empty value (reference '{rendered.Text}').");
        }

        CheckValue(entry.Name, secret);
        return new BuiltHeader(entry.Name, secret, Redaction.Marker);
    }

    private static void CheckName(string name)
    {
        if (!HeaderEntryParser.IsValidName(name))
        {
            throw new EndpointConfigurationException($"'{name}' is not a valid header name.");
        }
    }

    private static void CheckValue(string name, string value)
    {
        if (HeaderEntryParser.ContainsControlCharacter(value))
        {
            throw new EndpointConfigurationException($"The value of header '{name}' contains a control character.");
        }
    }
}
