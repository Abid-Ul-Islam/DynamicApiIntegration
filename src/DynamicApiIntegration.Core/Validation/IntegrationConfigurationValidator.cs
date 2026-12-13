using System.Text.Json;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Templating;
using DynamicApiIntegration.Core.Tenancy;

namespace DynamicApiIntegration.Core.Validation;

/// <summary>
/// Checks configuration records before they are saved, and again before they are executed. Pass the parent
/// record (endpoint for a subscription, subscription for a trigger) to also check tenant consistency.
/// </summary>
public sealed class IntegrationConfigurationValidator
{
    private readonly ConfigurationValidationOptions _options;

    /// <summary>Creates a validator.</summary>
    /// <param name="options">Validation options; defaults when null.</param>
    public IntegrationConfigurationValidator(ConfigurationValidationOptions? options = null)
    {
        _options = options ?? new ConfigurationValidationOptions();
    }

    /// <summary>Validates an endpoint.</summary>
    /// <param name="endpoint">The endpoint.</param>
    public ConfigurationValidationResult Validate(ApiEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var issues = new Issues($"Endpoint '{endpoint.Name}'");

        Required(issues, nameof(ApiEndpoint.Name), endpoint.Name);
        TenantId(issues, endpoint.TenantId);

        if (!Uri.TryCreate(endpoint.BaseUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            issues.Error(nameof(ApiEndpoint.BaseUrl), "Must be an absolute http or https URL.");
        }
        else
        {
            if (uri.UserInfo.Length > 0)
            {
                issues.Error(nameof(ApiEndpoint.BaseUrl), "Must not contain user information.");
            }

            if (uri.Fragment.Length > 0)
            {
                issues.Error(nameof(ApiEndpoint.BaseUrl), "Must not contain a fragment.");
            }
        }

        if (endpoint.DefaultTimeoutSeconds <= 0)
        {
            issues.Error(nameof(ApiEndpoint.DefaultTimeoutSeconds), "Must be greater than 0.");
        }

        Json(issues, nameof(ApiEndpoint.MetadataJson), endpoint.MetadataJson);
        return issues.ToResult();
    }

    /// <summary>Validates an authentication record.</summary>
    /// <param name="auth">The authentication record.</param>
    /// <param name="endpoint">Its endpoint, when available, to check the link.</param>
    public ConfigurationValidationResult Validate(EndpointAuth auth, ApiEndpoint? endpoint = null)
    {
        ArgumentNullException.ThrowIfNull(auth);
        var issues = new Issues($"EndpointAuth for '{endpoint?.Name ?? auth.EndpointId.ToString()}'");

        if (endpoint is not null && endpoint.Id != auth.EndpointId)
        {
            issues.Error(nameof(EndpointAuth.EndpointId), "Does not match the endpoint.");
        }

        switch (auth.AuthType)
        {
            case AuthType.Bearer:
                Required(issues, nameof(EndpointAuth.BearerToken), auth.BearerToken);
                break;
            case AuthType.Basic:
                Required(issues, nameof(EndpointAuth.Username), auth.Username);
                if (auth.Username?.Contains(':', StringComparison.Ordinal) == true && !auth.ResolveSecretsViaResolver)
                {
                    issues.Error(nameof(EndpointAuth.Username), "Must not contain ':'.");
                }

                break;
            case AuthType.ApiKeyHeader:
                if (!HeaderEntryParser.IsValidName(auth.ApiKeyName))
                {
                    issues.Error(nameof(EndpointAuth.ApiKeyName), "Must be a valid header name.");
                }

                Required(issues, nameof(EndpointAuth.ApiKeyValue), auth.ApiKeyValue);
                break;
            case AuthType.ApiKeyQuery:
                Required(issues, nameof(EndpointAuth.ApiKeyName), auth.ApiKeyName);
                Required(issues, nameof(EndpointAuth.ApiKeyValue), auth.ApiKeyValue);
                break;
            case AuthType.None:
                break;
            default:
                issues.Error(nameof(EndpointAuth.AuthType), $"Unknown auth type '{auth.AuthType}'.");
                break;
        }

        foreach (var (field, value) in new[]
        {
            (nameof(EndpointAuth.BearerToken), auth.BearerToken),
            (nameof(EndpointAuth.Username), auth.Username),
            (nameof(EndpointAuth.Password), auth.Password),
            (nameof(EndpointAuth.ApiKeyValue), auth.ApiKeyValue),
        })
        {
            if (HeaderEntryParser.ContainsControlCharacter(value))
            {
                issues.Error(field, "Must not contain control characters.");
            }
        }

        Headers(issues, nameof(EndpointAuth.ExtraHeadersJson), auth.ExtraHeadersJson);
        return issues.ToResult();
    }

    /// <summary>Validates a subscription.</summary>
    /// <param name="subscription">The subscription.</param>
    /// <param name="endpoint">Its endpoint, when available, to check the link and tenant.</param>
    public ConfigurationValidationResult Validate(ApiSubscription subscription, ApiEndpoint? endpoint = null)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        var issues = new Issues($"Subscription '{subscription.Name}'");

        Required(issues, nameof(ApiSubscription.Name), subscription.Name);
        TenantId(issues, subscription.TenantId);

        if (endpoint is not null)
        {
            if (endpoint.Id != subscription.EndpointId)
            {
                issues.Error(nameof(ApiSubscription.EndpointId), "Does not match the endpoint.");
            }

            if (!string.Equals(endpoint.TenantId, subscription.TenantId, StringComparison.Ordinal))
            {
                issues.Error(nameof(ApiSubscription.TenantId), "Must equal the endpoint's tenant.");
            }
        }

        if (subscription.RelativePath is null)
        {
            issues.Error(nameof(ApiSubscription.RelativePath), "Is required (use an empty string for the base URL itself).");
        }

        if (!Enum.IsDefined(subscription.HttpMethod))
        {
            issues.Error(nameof(ApiSubscription.HttpMethod), $"Unknown HTTP method '{subscription.HttpMethod}'.");
        }

        if (subscription.HttpMethod is HttpMethodType.Get or HttpMethodType.Delete
            && !string.IsNullOrEmpty(subscription.PayloadTemplate)
            && !_options.AllowBodyForGetAndDelete)
        {
            issues.Error(
                nameof(ApiSubscription.PayloadTemplate),
                $"A {subscription.HttpMethod.ToString().ToUpperInvariant()} request must not have a body unless bodies are allowed for GET and DELETE.");
        }

        Required(issues, nameof(ApiSubscription.ContentType), subscription.ContentType);
        if (HeaderEntryParser.ContainsControlCharacter(subscription.ContentType))
        {
            issues.Error(nameof(ApiSubscription.ContentType), "Must not contain control characters.");
        }

        if (subscription.TimeoutSeconds is <= 0)
        {
            issues.Error(nameof(ApiSubscription.TimeoutSeconds), "Must be greater than 0 when set.");
        }

        if (subscription.MaxRetryCount is < 0)
        {
            issues.Error(nameof(ApiSubscription.MaxRetryCount), "Must not be negative.");
        }

        if (subscription.RetryDelayMilliseconds < 0)
        {
            issues.Error(nameof(ApiSubscription.RetryDelayMilliseconds), "Must not be negative.");
        }

        if (!Enum.IsDefined(subscription.BackoffStrategy))
        {
            issues.Error(nameof(ApiSubscription.BackoffStrategy), $"Unknown backoff strategy '{subscription.BackoffStrategy}'.");
        }

        Template(issues, nameof(ApiSubscription.RelativePath), subscription.RelativePath);
        Template(issues, nameof(ApiSubscription.QueryTemplate), subscription.QueryTemplate);
        Template(issues, nameof(ApiSubscription.PayloadTemplate), subscription.PayloadTemplate);
        StatusCodes(issues, nameof(ApiSubscription.RetryOnStatusCodes), subscription.RetryOnStatusCodes);
        StatusCodes(issues, nameof(ApiSubscription.SuccessStatusCodes), subscription.SuccessStatusCodes);
        Json(issues, nameof(ApiSubscription.SuccessConditionJson), subscription.SuccessConditionJson);
        Headers(issues, nameof(ApiSubscription.ExtraHeadersJson), subscription.ExtraHeadersJson);

        if (subscription.EnableIdempotencyKey && !HeaderEntryParser.IsValidName(subscription.IdempotencyHeaderName))
        {
            issues.Error(nameof(ApiSubscription.IdempotencyHeaderName), "Must be a valid header name.");
        }

        if (subscription.HttpMethod is HttpMethodType.Post or HttpMethodType.Patch
            && subscription.MaxRetryCount > 0
            && !subscription.EnableIdempotencyKey)
        {
            issues.Warning(
                nameof(ApiSubscription.MaxRetryCount),
                $"{subscription.HttpMethod.ToString().ToUpperInvariant()} is not retried without an idempotency key; enable {nameof(ApiSubscription.EnableIdempotencyKey)} or set retries to 0.");
        }

        return issues.ToResult();
    }

    /// <summary>Validates a trigger.</summary>
    /// <param name="trigger">The trigger.</param>
    /// <param name="subscription">Its target subscription, when available, to check the link and tenant.</param>
    public ConfigurationValidationResult Validate(ApiTrigger trigger, ApiSubscription? subscription = null)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        var issues = new Issues($"Trigger '{trigger.Name}'");

        Required(issues, nameof(ApiTrigger.Name), trigger.Name);
        Required(issues, nameof(ApiTrigger.EventName), trigger.EventName);
        TenantId(issues, trigger.TenantId);

        if (subscription is not null)
        {
            if (subscription.Id != trigger.SubscriptionId)
            {
                issues.Error(nameof(ApiTrigger.SubscriptionId), "Does not match the subscription.");
            }

            var sameTenant = string.Equals(subscription.TenantId, trigger.TenantId, StringComparison.Ordinal);
            var sharedTarget = subscription.TenantId is null && _options.EnableSharedConfiguration;
            if (!sameTenant && !sharedTarget)
            {
                issues.Error(nameof(ApiTrigger.TenantId), "Must equal the subscription's tenant (or target a shared subscription with shared configuration enabled).");
            }
        }

        Json(issues, nameof(ApiTrigger.ConditionExpressionJson), trigger.ConditionExpressionJson, JsonValueKind.Object);
        TokenMappings(issues, trigger.TokenMappingsJson);
        return issues.ToResult();
    }

    private static void Required(Issues issues, string field, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            issues.Error(field, "Is required.");
        }
    }

    private static void TenantId(Issues issues, string? tenantId)
    {
        if (!TenantIds.TryValidate(tenantId, out var error))
        {
            issues.Error("TenantId", error!);
        }
    }

    private static void Template(Issues issues, string field, string? template)
    {
        if (!TemplateParser.TryParse(template, out _, out var error))
        {
            issues.Error(field, error!);
        }
    }

    private static void StatusCodes(Issues issues, string field, string? value)
    {
        if (value is not null && !StatusCodeList.TryParse(value, out _, out var invalid))
        {
            issues.Error(field, $"Invalid status code '{invalid}'. Expected comma-separated codes from 100 to 599.");
        }
    }

    private static void Json(Issues issues, string field, string? json, JsonValueKind? expectedKind = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (expectedKind is { } kind && document.RootElement.ValueKind != kind)
            {
                issues.Error(field, $"Must be a JSON {kind.ToString().ToLowerInvariant()}.");
            }
        }
        catch (JsonException ex)
        {
            issues.Error(field, $"Malformed JSON: {ex.Message}");
        }
    }

    private static void Headers(Issues issues, string field, string? json)
    {
        IReadOnlyList<HeaderEntry> headers;
        try
        {
            headers = HeaderEntryParser.Parse(json);
        }
        catch (JsonException ex)
        {
            issues.Error(field, $"Malformed header JSON: {ex.Message}");
            return;
        }

        for (var i = 0; i < headers.Count; i++)
        {
            var header = headers[i];
            if (!HeaderEntryParser.IsValidName(header.Name))
            {
                issues.Error(field, $"Header {i}: name '{header.Name}' is not a valid header name.");
            }

            if (HeaderEntryParser.ContainsControlCharacter(header.Value))
            {
                issues.Error(field, $"Header {i} ('{header.Name}'): value must not contain control characters.");
            }

            if (!TemplateParser.TryParse(header.Value, out _, out var templateError))
            {
                issues.Error(field, $"Header {i} ('{header.Name}'): {templateError}");
            }

            if (!Enum.IsDefined(header.Behavior))
            {
                issues.Error(field, $"Header {i} ('{header.Name}'): unknown behavior '{header.Behavior}'.");
            }
        }
    }

    private static void TokenMappings(Issues issues, string? json)
    {
        const string field = nameof(ApiTrigger.TokenMappingsJson);
        if (string.IsNullOrWhiteSpace(json))
        {
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                issues.Error(field, "Must be a JSON object mapping token names to payload paths.");
                return;
            }

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (string.IsNullOrWhiteSpace(property.Name))
                {
                    issues.Error(field, "Token names must not be empty.");
                }

                if (property.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(property.Value.GetString()))
                {
                    issues.Error(field, $"Token '{property.Name}': the path must be a non-empty string.");
                }
            }
        }
        catch (JsonException ex)
        {
            issues.Error(field, $"Malformed JSON: {ex.Message}");
        }
    }

    private sealed class Issues(string target)
    {
        private readonly List<ConfigurationValidationIssue> _items = [];

        public void Error(string field, string message) => _items.Add(new(target, field, message));

        public void Warning(string field, string message) => _items.Add(new(target, field, message, ValidationSeverity.Warning));

        public ConfigurationValidationResult ToResult() => new(_items);
    }
}
