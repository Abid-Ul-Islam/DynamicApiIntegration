namespace DynamicApiIntegration.Core.Models;

/// <summary>One operation on an endpoint: path, method, templates, headers and retry policy.</summary>
public sealed class ApiSubscription
{
    /// <summary>The default content type.</summary>
    public const string DefaultContentType = "application/json";

    /// <summary>The status codes retried when <see cref="RetryOnStatusCodes"/> is not set.</summary>
    public const string DefaultRetryStatusCodes = "408,429,500,502,503,504";

    /// <summary>The default idempotency header name.</summary>
    public const string DefaultIdempotencyHeaderName = "Idempotency-Key";

    /// <summary>The default retry count for methods other than POST and PATCH.</summary>
    public const int DefaultMaxRetryCount = 3;

    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The owning tenant. Always equal to the endpoint's tenant; denormalized for indexing.</summary>
    public string? TenantId { get; set; }

    /// <summary>The endpoint this operation is called on.</summary>
    public Guid EndpointId { get; set; }

    /// <summary>Name, unique within its endpoint (case-insensitive), for example <c>CreatePayment</c>.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Optional key that routes outcomes to an outcome handler.</summary>
    public string? OutcomeHandlerKey { get; set; }

    /// <summary>Path template relative to the endpoint's base URL, for example <c>/orders/{{OrderId}}/payments</c>.</summary>
    public string RelativePath { get; set; } = string.Empty;

    /// <summary>The HTTP method.</summary>
    public HttpMethodType HttpMethod { get; set; } = HttpMethodType.Get;

    /// <summary>Optional query string template, for example <c>expand=customer&amp;since={{LastSync}}</c>.</summary>
    public string? QueryTemplate { get; set; }

    /// <summary>Optional request body template.</summary>
    public string? PayloadTemplate { get; set; }

    /// <summary>The request content type.</summary>
    public string ContentType { get; set; } = DefaultContentType;

    /// <summary>Subscription-level extra headers: a JSON array of <see cref="HeaderEntry"/> objects.</summary>
    public string? ExtraHeadersJson { get; set; }

    /// <summary>Optional mode override; when null the endpoint's mode applies.</summary>
    public ExecutionMode? ExecutionMode { get; set; }

    /// <summary>When true, success hooks also run in <see cref="Models.ExecutionMode.Shadow"/> mode.</summary>
    public bool ExecuteOutcomeHooksInShadowMode { get; set; }

    /// <summary>Optional per-attempt timeout; when null the endpoint's default applies.</summary>
    public int? TimeoutSeconds { get; set; }

    /// <summary>
    /// Maximum retries after the first attempt. When null the default is 3, except POST and PATCH, which
    /// default to 0. See <see cref="GetEffectiveMaxRetryCount"/>.
    /// </summary>
    public int? MaxRetryCount { get; set; }

    /// <summary>Base delay between attempts, in milliseconds.</summary>
    public int RetryDelayMilliseconds { get; set; } = 500;

    /// <summary>How the delay grows between attempts.</summary>
    public BackoffStrategy BackoffStrategy { get; set; } = BackoffStrategy.Exponential;

    /// <summary>Whether random jitter is added to delays.</summary>
    public bool UseJitter { get; set; } = true;

    /// <summary>Comma-separated status codes that are retried. When null, <see cref="DefaultRetryStatusCodes"/>.</summary>
    public string? RetryOnStatusCodes { get; set; }

    /// <summary>Whether network exceptions are retried.</summary>
    public bool RetryOnHttpRequestException { get; set; } = true;

    /// <summary>Whether per-attempt timeouts are retried.</summary>
    public bool RetryOnTimeout { get; set; }

    /// <summary>When true, every attempt carries an idempotency header with one stable value per execution.</summary>
    public bool EnableIdempotencyKey { get; set; }

    /// <summary>The idempotency header name.</summary>
    public string IdempotencyHeaderName { get; set; } = DefaultIdempotencyHeaderName;

    /// <summary>Comma-separated status codes that count as success. When null, any 2xx status.</summary>
    public string? SuccessStatusCodes { get; set; }

    /// <summary>Optional JSON condition evaluated against the response body; it must hold for success.</summary>
    public string? SuccessConditionJson { get; set; }

    /// <summary>Whether the request body is written to the execution log.</summary>
    public bool LogRequestBody { get; set; } = true;

    /// <summary>Whether the response body is written to the execution log.</summary>
    public bool LogResponseBody { get; set; } = true;

    /// <summary>Whether bodies whose content type cannot be parsed for redaction may be logged as-is.</summary>
    public bool AllowRawBodyLogging { get; set; }

    /// <summary>Kill switch: an inactive subscription is never executed.</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>When the record was created.</summary>
    public DateTimeOffset CreatedAtUtc { get; set; }

    /// <summary>When the record was last updated.</summary>
    public DateTimeOffset? UpdatedAtUtc { get; set; }

    /// <summary>
    /// Concurrency token. The EF Core package changes it on every save and rejects a save whose value does not match
    /// the stored one, so concurrent edits fail instead of overwriting each other. Send back the value you loaded.
    /// </summary>
    public Guid ConcurrencyStamp { get; set; }

    /// <summary>
    /// The retry count actually applied. POST and PATCH are never retried without an idempotency key,
    /// whatever <see cref="MaxRetryCount"/> says.
    /// </summary>
    public int GetEffectiveMaxRetryCount()
    {
        var nonIdempotent = HttpMethod is HttpMethodType.Post or HttpMethodType.Patch;
        if (nonIdempotent)
        {
            return EnableIdempotencyKey ? Math.Max(0, MaxRetryCount ?? 0) : 0;
        }

        return Math.Max(0, MaxRetryCount ?? DefaultMaxRetryCount);
    }
}
