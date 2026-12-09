using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using DynamicApiIntegration.Core.Abstractions;
using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.Auth;
using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Hooks;
using DynamicApiIntegration.Core.Telemetry;
using DynamicApiIntegration.Core.Logging;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Resilience;
using DynamicApiIntegration.Core.Templating;
using DynamicApiIntegration.Core.Tenancy;
using DynamicApiIntegration.Core.Validation;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DynamicApiIntegration.Core.Execution;

/// <summary>The collaborators of <see cref="ApiExecutionEngine"/>.</summary>
public sealed class ApiExecutionEngineDependencies
{
    /// <summary>The endpoint store.</summary>
    public required IEndpointStore Endpoints { get; init; }

    /// <summary>The endpoint authentication store.</summary>
    public required IEndpointAuthStore Auth { get; init; }

    /// <summary>The subscription store.</summary>
    public required ISubscriptionStore Subscriptions { get; init; }

    /// <summary>The execution log store.</summary>
    public required IExecutionLogStore Logs { get; init; }

    /// <summary>The template engine.</summary>
    public required ITemplateEngine Templates { get; init; }

    /// <summary>The token resolvers.</summary>
    public required CompositeTokenResolver TokenResolver { get; init; }

    /// <summary>Resolves credentials and secrets.</summary>
    public required CredentialResolver Credentials { get; init; }

    /// <summary>The authentication handlers.</summary>
    public required IAuthHandlerFactory AuthHandlers { get; init; }

    /// <summary>Builds request headers.</summary>
    public required IHeaderCollectionBuilder Headers { get; init; }

    /// <summary>The outbound policy.</summary>
    public required OutboundRequestPolicy OutboundPolicy { get; init; }

    /// <summary>Runs attempts with retries, circuit breaker and concurrency limit.</summary>
    public required ResilientRequestExecutor Executor { get; init; }

    /// <summary>Supplies HTTP clients.</summary>
    public required IOutboundHttpClientProvider Clients { get; init; }

    /// <summary>Sanitizes log records.</summary>
    public required ILogSanitizer Sanitizer { get; init; }

    /// <summary>Execution options.</summary>
    public required ExecutionOptions Options { get; init; }

    /// <summary>Runs outcome handlers, if any are used.</summary>
    public IApiOutcomeDispatcher? OutcomeDispatcher { get; init; }

    /// <summary>The ambient tenant, if any.</summary>
    public ITenantContextAccessor? TenantAccessor { get; init; }

    /// <summary>The time provider.</summary>
    public TimeProvider? TimeProvider { get; init; }

    /// <summary>The application logger.</summary>
    public ILogger<ApiExecutionEngine>? Logger { get; init; }
}

/// <summary>
/// Executes subscriptions: looks up configuration within the tenant scope, resolves the mode, renders the request,
/// authenticates, sends it (Live) or only renders it (Shadow), and writes one sanitized log record. Failures other than
/// caller cancellation are returned as results.
/// </summary>
public sealed partial class ApiExecutionEngine : IApiExecutionEngine
{
    private readonly ApiExecutionEngineDependencies _d;
    private readonly IntegrationConfigurationValidator _validator;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    /// <summary>Creates the engine.</summary>
    /// <param name="dependencies">The collaborators.</param>
    public ApiExecutionEngine(ApiExecutionEngineDependencies dependencies)
    {
        _d = dependencies ?? throw new ArgumentNullException(nameof(dependencies));
        _validator = new IntegrationConfigurationValidator(dependencies.Options.Validation);
        _time = dependencies.TimeProvider ?? TimeProvider.System;
        _logger = (ILogger?)dependencies.Logger ?? NullLogger.Instance;
    }

    /// <inheritdoc />
    public async Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var state = new State(request, _time.GetTimestamp(), _time.GetUtcNow())
        {
            CorrelationId = string.IsNullOrWhiteSpace(request.CorrelationId) ? Guid.NewGuid().ToString("N") : request.CorrelationId,
            Mode = ExecutionModeResolver.Resolve(_d.Options, request.ModeOverride, null, null),
            Activity = DynamicApiTelemetry.Source.StartActivity("dynamic_api.execute"),
        };

        using var activity = state.Activity;

        var tenant = TenantIds.Resolve(request.TenantId, _d.TenantAccessor);
        if (!TenantIds.TryValidate(tenant, out var tenantError))
        {
            // Rejected before any lookup; the id itself is unusable, so nothing is logged under it.
            return Result(state, ErrorCategory.Configuration, tenantError);
        }

        state.TenantId = tenant;
        activity?.SetTag(DynamicApiTelemetry.Tags.Tenant, tenant);
        activity?.SetTag(DynamicApiTelemetry.Tags.Event, request.TriggerEventName);
        try
        {
            await RunAsync(state, cancellationToken).ConfigureAwait(false);
            if (state.Mode == ExecutionMode.Off)
            {
                return Result(state, null, null);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (DynamicApiException ex)
        {
            state.Fail(ex.Category, ex.Message, ex);
        }
        catch (Exception ex)
        {
            EngineLog.UnhandledException(_logger, ex, state.CorrelationId);
            state.Fail(ErrorCategory.UnhandledException, ex.GetType().Name + ": " + ex.Message, ex);
        }

        state.ErrorMessage = _d.Sanitizer.SanitizeText(state.ErrorMessage, state.Secrets, state.SensitiveQueryNames);
        if (state.Mode != ExecutionMode.Off)
        {
            await DispatchHooksAsync(state, cancellationToken).ConfigureAwait(false);
            await WriteLogAsync(state).ConfigureAwait(false);
        }

        return Result(state, state.ErrorCategory, state.ErrorMessage);
    }

    private async Task RunAsync(State state, CancellationToken cancellationToken)
    {
        var request = state.Request;
        var scope = TenantScope.For(state.TenantId, _d.Options.Validation.EnableSharedConfiguration);

        ApiEndpoint? endpoint;
        ApiSubscription? subscription;
        if (request.SubscriptionId is { } subscriptionId)
        {
            subscription = await _d.Subscriptions.GetByIdAsync(scope, subscriptionId, cancellationToken).ConfigureAwait(false);
            endpoint = subscription is null ? null : await _d.Endpoints.GetByIdAsync(scope, subscription.EndpointId, cancellationToken).ConfigureAwait(false);
            if (subscription is null || endpoint is null)
            {
                throw new EndpointConfigurationException($"Subscription '{subscriptionId}' was not found.");
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(request.EndpointName) || string.IsNullOrWhiteSpace(request.SubscriptionName))
            {
                throw new EndpointConfigurationException("The request must name an endpoint and a subscription, or give a subscription id.");
            }

            endpoint = await _d.Endpoints.GetByNameAsync(scope, request.EndpointName, cancellationToken).ConfigureAwait(false)
                ?? throw new EndpointConfigurationException($"Endpoint '{request.EndpointName}' was not found.");
            state.Endpoint = endpoint;
            subscription = await _d.Subscriptions.GetByEndpointIdAndNameAsync(scope, endpoint.Id, request.SubscriptionName, cancellationToken).ConfigureAwait(false)
                ?? throw new EndpointConfigurationException($"Subscription '{request.SubscriptionName}' was not found on endpoint '{endpoint.Name}'.");
        }

        state.Endpoint = endpoint;
        state.Subscription = subscription;
        state.Mode = ExecutionModeResolver.Resolve(_d.Options, request.ModeOverride, subscription.ExecutionMode, endpoint.ExecutionMode);
        if (state.Mode == ExecutionMode.Off)
        {
            return;
        }

        if (!endpoint.IsActive)
        {
            throw new EndpointConfigurationException($"Endpoint '{endpoint.Name}' is inactive.");
        }

        if (!subscription.IsActive)
        {
            throw new EndpointConfigurationException($"Subscription '{subscription.Name}' is inactive.");
        }

        var auth = await _d.Auth.GetByEndpointIdAsync(scope, endpoint.Id, cancellationToken).ConfigureAwait(false);
        state.Auth = auth;
        Validate(_validator.Validate(endpoint));
        Validate(_validator.Validate(subscription, endpoint));
        if (auth is not null)
        {
            Validate(_validator.Validate(auth, endpoint));
        }

        var outbound = await PrepareAsync(state, endpoint, subscription, auth, cancellationToken).ConfigureAwait(false);
        _d.OutboundPolicy.EnsureAllowed(outbound.Uri);
        if (state.Mode == ExecutionMode.Shadow)
        {
            state.IsSuccess = true;
            return;
        }

        var outcome = await _d.Executor.ExecuteAsync(_d.Clients.GetClient(endpoint), outbound, endpoint, subscription, state.TenantId, cancellationToken).ConfigureAwait(false);
        state.Outcome = outcome;
        state.IsSuccess = outcome.IsSuccess;
        if (!outcome.IsSuccess)
        {
            state.Fail(outcome.ErrorCategory ?? ErrorCategory.HttpError, outcome.ErrorMessage, outcome.LastAttempt?.Exception);
        }
    }

    private async Task<OutboundRequest> PrepareAsync(State state, ApiEndpoint endpoint, ApiSubscription subscription, EndpointAuth? auth, CancellationToken cancellationToken)
    {
        var request = state.Request;
        var endpointHeaders = HeaderEntryParser.Parse(auth?.ExtraHeadersJson);
        var subscriptionHeaders = HeaderEntryParser.Parse(subscription.ExtraHeadersJson);
        var templates = new List<string?> { subscription.RelativePath, subscription.QueryTemplate, subscription.PayloadTemplate };
        templates.AddRange(endpointHeaders.Concat(subscriptionHeaders).Concat(request.ExtraHeaders).Select(h => h.Value));

        var requested = templates.SelectMany(_d.Templates.GetReferencedTokens).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var builtIn = new Dictionary<string, object?>(request.MappedTokens ?? new Dictionary<string, object?>(), StringComparer.OrdinalIgnoreCase)
        {
            ["CorrelationId"] = state.CorrelationId,
        };
        if (state.TenantId is not null)
        {
            builtIn["TenantId"] = state.TenantId;
        }

        var context = new TokenEvaluationContext
        {
            TenantId = state.TenantId,
            EndpointName = endpoint.Name,
            SubscriptionName = subscription.Name,
            EventName = request.TriggerEventName,
            TriggerId = request.TriggerId,
            CorrelationId = state.CorrelationId,
            Mode = state.Mode,
            RequestedTokens = requested,
        };
        var tokens = await _d.TokenResolver.ResolveAsync(context, request.Tokens, request.SensitiveTokens, builtIn, cancellationToken).ConfigureAwait(false);
        state.Tokens = tokens;
        foreach (var name in tokens.Names)
        {
            if (tokens.TryGet(name, out var token) && token.IsSensitive && token.Value is not null)
            {
                state.Secrets.Add(Convert.ToString(token.Value, CultureInfo.InvariantCulture) ?? string.Empty);
            }
        }

        var credentials = await _d.Credentials.ResolveAsync(auth, endpoint, state.TenantId, cancellationToken).ConfigureAwait(false);
        state.Secrets.AddRange(new[] { credentials.BearerToken, credentials.Password, credentials.ApiKeyValue }.OfType<string>());
        if (credentials.AuthType == AuthType.ApiKeyQuery && credentials.ApiKeyName is not null)
        {
            state.SensitiveQueryNames.Add(credentials.ApiKeyName);
        }

        var authentication = await _d.AuthHandlers.GetHandler(credentials.AuthType)
            .AuthenticateAsync(new AuthenticationContext { Credentials = credentials, TenantId = state.TenantId, EndpointName = endpoint.Name }, cancellationToken)
            .ConfigureAwait(false);

        var options = _d.Options.RenderOptions;
        var path = _d.Templates.Render(subscription.RelativePath, TemplateContext.Path, tokens, options);
        var query = _d.Templates.Render(subscription.QueryTemplate, TemplateContext.Query, tokens, options);
        var payload = _d.Templates.Render(subscription.PayloadTemplate, TemplateContexts.ForContentType(subscription.ContentType), tokens, options);
        state.LoggedUrl = UriAndQueryBuilder.ComposeForLog(endpoint.BaseUrl, path.RedactedText, query.RedactedText, authentication.QueryParameters);
        var uri = UriAndQueryBuilder.Build(endpoint.BaseUrl, path.Text, query.Text, authentication.QueryParameters);

        var headers = await _d.Headers.BuildAsync(
            new HeaderBuildContext
            {
                Endpoint = endpoint,
                TenantId = state.TenantId,
                EndpointHeaders = endpointHeaders,
                SubscriptionHeaders = subscriptionHeaders,
                RuntimeHeaders = request.ExtraHeaders,
                IdempotencyHeader = IdempotencyKey.CreateHeader(subscription, request.IdempotencyKey),
                Authentication = authentication,
                Tokens = tokens,
                RenderOptions = options,
            },
            cancellationToken).ConfigureAwait(false);
        state.Secrets.AddRange(headers.Headers.Where(h => h.LoggedValue == Redaction.Marker && h.Value != Redaction.Marker).Select(h => h.Value));
        state.LoggedRequestHeaders = headers.Headers.Select(h => new KeyValuePair<string, string>(h.Name, h.LoggedValue)).ToList();

        var outbound = OutboundRequest.Create(subscription.HttpMethod, uri, payload.Text, subscription.ContentType, headers, _d.Options.Validation.AllowBodyForGetAndDelete);
        state.HttpMethod = outbound.Method.Method;
        state.LoggedRequestBody = outbound.Body is null ? null : payload.RedactedText;
        return outbound;
    }

    private static void Validate(ConfigurationValidationResult result)
    {
        if (!result.IsValid)
        {
            throw new EndpointConfigurationException(result.Errors);
        }
    }

    private async Task DispatchHooksAsync(State state, CancellationToken cancellationToken)
    {
        if (_d.OutcomeDispatcher is null || state.Endpoint is not { } endpoint || state.Subscription is not { } subscription
            || (state.Mode == ExecutionMode.Shadow && !subscription.ExecuteOutcomeHooksInShadowMode))
        {
            return;
        }

        var last = state.Outcome?.LastAttempt;
        var tokens = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in state.Tokens?.Names ?? [])
        {
            if (state.Tokens!.TryGet(name, out var token))
            {
                tokens[name] = token.IsSensitive ? Redaction.Marker : token.Value;
            }
        }

        ApiOutcomeContext context = state.ErrorCategory is { } category
            ? new ApiFailureContext
            {
                Endpoint = endpoint,
                Subscription = subscription,
                CorrelationId = state.CorrelationId,
                ErrorCategory = category,
                ErrorMessage = state.ErrorMessage,
                Exception = state.Exception,
                AttemptCount = state.Outcome?.AttemptCount ?? 0,
                IsTransient = IsTransient(category, last?.StatusCode),
                TenantId = state.TenantId,
                TriggerId = state.Request.TriggerId,
                EventName = state.Request.TriggerEventName,
                Mode = state.Mode,
                StatusCode = last?.StatusCode,
                ResponseHeaders = last?.ResponseHeaders ?? new Dictionary<string, IReadOnlyList<string>>(),
                ResponseBody = last?.Body,
                Tokens = tokens,
                Duration = _time.GetElapsedTime(state.Started),
                ExecutionLogId = state.PlannedLogId,
            }
            : new ApiSuccessContext
            {
                Endpoint = endpoint,
                Subscription = subscription,
                CorrelationId = state.CorrelationId,
                TenantId = state.TenantId,
                TriggerId = state.Request.TriggerId,
                EventName = state.Request.TriggerEventName,
                Mode = state.Mode,
                StatusCode = last?.StatusCode,
                ResponseHeaders = last?.ResponseHeaders ?? new Dictionary<string, IReadOnlyList<string>>(),
                ResponseBody = last?.Body,
                Tokens = tokens,
                Duration = _time.GetElapsedTime(state.Started),
                ExecutionLogId = state.PlannedLogId,
            };

        var errors = await _d.OutcomeDispatcher.DispatchAsync(context, cancellationToken).ConfigureAwait(false);
        if (errors.Count > 0)
        {
            state.HookErrorsJson = JsonSerializer.Serialize(errors.Select(e => new
            {
                key = e.Key,
                handler = e.Handler,
                callback = e.Callback,
                exception = e.ExceptionType,
                message = _d.Sanitizer.SanitizeText(e.Message, state.Secrets, state.SensitiveQueryNames),
            }));
        }
    }

    private static bool IsTransient(ErrorCategory category, int? statusCode) => category switch
    {
        ErrorCategory.Timeout or ErrorCategory.CircuitOpen or ErrorCategory.Throttled => true,
        ErrorCategory.HttpError => statusCode is null or 408 or 429 or >= 500,
        _ => false,
    };

    private async Task WriteLogAsync(State state)
    {
        var subscription = state.Subscription;
        var last = state.Outcome?.LastAttempt;
        var log = new ApiExecutionLog
        {
            Id = state.PlannedLogId,
            TenantId = state.TenantId,
            EndpointId = state.Endpoint?.Id,
            EndpointName = state.Endpoint?.Name ?? state.Request.EndpointName,
            SubscriptionId = subscription?.Id ?? state.Request.SubscriptionId,
            SubscriptionName = subscription?.Name ?? state.Request.SubscriptionName,
            TriggerId = state.Request.TriggerId,
            TriggerEventName = state.Request.TriggerEventName,
            ExecutionMode = state.Mode,
            CorrelationId = state.CorrelationId,
            TraceId = Activity.Current?.TraceId.ToString(),
            SpanId = Activity.Current?.SpanId.ToString(),
            HttpMethod = state.HttpMethod ?? subscription?.HttpMethod.ToString().ToUpperInvariant() ?? string.Empty,
            ResolvedUrl = _d.Sanitizer.SanitizeUrl(_d.Sanitizer.SanitizeText(state.LoggedUrl, state.Secrets), state.SensitiveQueryNames),
            RequestHeadersJson = state.LoggedRequestHeaders is null ? null : _d.Sanitizer.SanitizeHeaders(state.LoggedRequestHeaders),
            RequestBody = subscription is { LogRequestBody: true }
                ? _d.Sanitizer.SanitizeBody(_d.Sanitizer.SanitizeText(state.LoggedRequestBody, state.Secrets), subscription.ContentType, subscription.AllowRawBodyLogging)
                : null,
            ResponseStatusCode = last?.StatusCode,
            ResponseHeadersJson = last is null ? null : _d.Sanitizer.SanitizeHeaders(last.ResponseHeaders.SelectMany(h => h.Value.Select(v => new KeyValuePair<string, string>(h.Key, v)))),
            ResponseBody = last is not null && subscription is { LogResponseBody: true }
                ? _d.Sanitizer.SanitizeBody(last.Body, ContentType(last), subscription.AllowRawBodyLogging)
                : null,
            AttemptCount = state.Outcome?.AttemptCount ?? 0,
            AttemptsJson = state.Outcome is { Attempts.Count: > 0 } outcome ? JsonSerializer.Serialize(outcome.Attempts.Select(a => new
            {
                attempt = a.Number,
                status = a.StatusCode,
                error = a.ErrorCategory?.ToString(),
                exception = a.ExceptionType,
                durationMs = (long)a.Duration.TotalMilliseconds,
                delayBeforeMs = (long)a.DelayBefore.TotalMilliseconds,
            })) : null,
            DurationMs = (long)_time.GetElapsedTime(state.Started).TotalMilliseconds,
            IsSuccess = state.IsSuccess,
            ErrorCategory = state.ErrorCategory,
            ErrorMessage = state.ErrorMessage,
            OutcomeHookErrorsJson = state.HookErrorsJson,
            ConfigurationVersion = ConfigurationVersion(state),
            ExecutedAtUtc = state.ExecutedAt,
        };

        try
        {
            await _d.Logs.WriteAsync(log, CancellationToken.None).ConfigureAwait(false);
            state.LogId = log.Id;
        }
#pragma warning disable CA1031 // A failing log store must never change the execution result.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            EngineLog.LogWriteFailed(_logger, ex, state.CorrelationId);
            var tags = DynamicApiTelemetry.Names(state.Endpoint?.Name, state.Subscription?.Name);
            DynamicApiTelemetry.LogWriteFailures.Add(1, tags);
        }
    }

    private static string? ContentType(AttemptOutcome outcome) =>
        outcome.ResponseHeaders.TryGetValue("Content-Type", out var values) ? values.FirstOrDefault() : null;

    private static string? ConfigurationVersion(State state)
    {
        if (state.Endpoint is null)
        {
            return null;
        }

        static string Stamp(DateTimeOffset created, DateTimeOffset? updated) =>
            (updated ?? created).UtcDateTime.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);

        var parts = new List<string> { "e" + Stamp(state.Endpoint.CreatedAtUtc, state.Endpoint.UpdatedAtUtc) };
        if (state.Subscription is { } s)
        {
            parts.Add("s" + Stamp(s.CreatedAtUtc, s.UpdatedAtUtc));
        }

        if (state.Auth is { } a)
        {
            parts.Add("a" + Stamp(a.CreatedAtUtc, a.UpdatedAtUtc));
        }

        return string.Join('.', parts);
    }

    private ExecutionResult Result(State state, ErrorCategory? category, string? message)
    {
        var last = state.Outcome?.LastAttempt;
        Record(state, category, last?.StatusCode);
        return new ExecutionResult
        {
            IsSuccess = category is null && (state.Mode == ExecutionMode.Off || state.IsSuccess),
            Mode = state.Mode,
            StatusCode = last?.StatusCode,
            ResponseHeaders = last?.ResponseHeaders ?? new Dictionary<string, IReadOnlyList<string>>(),
            ResponseBody = last?.Body,
            IsResponseTruncated = last?.IsBodyTruncated ?? false,
            AttemptCount = state.Outcome?.AttemptCount ?? 0,
            Duration = _time.GetElapsedTime(state.Started),
            ErrorCategory = category,
            ErrorMessage = message,
            CorrelationId = state.CorrelationId,
            ExecutionLogId = state.LogId,
        };
    }

    private void Record(State state, ErrorCategory? category, int? statusCode)
    {
        // Only names resolved from stored configuration are used as tags; caller-supplied names are not (cardinality).
        var endpoint = state.Endpoint?.Name;
        var subscription = state.Subscription?.Name;
        var mode = state.Mode.ToString();
        if (state.Activity is { } activity)
        {
            activity.SetTag(DynamicApiTelemetry.Tags.Endpoint, endpoint);
            activity.SetTag(DynamicApiTelemetry.Tags.Subscription, subscription);
            activity.SetTag(DynamicApiTelemetry.Tags.Mode, mode);
            activity.SetTag(DynamicApiTelemetry.Tags.StatusCode, statusCode);
            DynamicApiTelemetry.SetError(activity, category);
        }

        var tags = DynamicApiTelemetry.Names(endpoint, subscription);
        tags.Add(DynamicApiTelemetry.Tags.Mode, mode);
        if (_d.Options.IncludeTenantInMetrics)
        {
            DynamicApiTelemetry.AddIfSet(ref tags, DynamicApiTelemetry.Tags.Tenant, state.TenantId);
        }

        var outcomeTags = tags;
        DynamicApiTelemetry.AddIfSet(ref outcomeTags, DynamicApiTelemetry.Tags.StatusClass, DynamicApiTelemetry.StatusClass(statusCode));
        DynamicApiTelemetry.AddIfSet(ref outcomeTags, DynamicApiTelemetry.Tags.ErrorType, category?.ToString());
        DynamicApiTelemetry.Executions.Add(1, outcomeTags);
        DynamicApiTelemetry.ExecutionDuration.Record(_time.GetElapsedTime(state.Started).TotalSeconds, outcomeTags);
        if (category is { } failed)
        {
            var failureTags = tags;
            failureTags.Add(DynamicApiTelemetry.Tags.ErrorType, failed.ToString());
            DynamicApiTelemetry.Failures.Add(1, failureTags);
        }

        if (state.Mode is ExecutionMode.Off or ExecutionMode.Shadow)
        {
            DynamicApiTelemetry.Skipped.Add(1, tags);
        }
    }

    private sealed class State(ExecutionRequest request, long started, DateTimeOffset executedAt)
    {
        public Activity? Activity { get; init; }

        public ExecutionRequest Request { get; } = request;

        public long Started { get; } = started;

        public DateTimeOffset ExecutedAt { get; } = executedAt;

        public required string CorrelationId { get; init; }

        public ExecutionMode Mode { get; set; }

        public string? TenantId { get; set; }

        public ApiEndpoint? Endpoint { get; set; }

        public ApiSubscription? Subscription { get; set; }

        public EndpointAuth? Auth { get; set; }

        public ResilientOutcome? Outcome { get; set; }

        public bool IsSuccess { get; set; }

        public ErrorCategory? ErrorCategory { get; private set; }

        public string? ErrorMessage { get; set; }

        public string? HttpMethod { get; set; }

        public string? LoggedUrl { get; set; }

        public IReadOnlyList<KeyValuePair<string, string>>? LoggedRequestHeaders { get; set; }

        public string? LoggedRequestBody { get; set; }

        public List<string> Secrets { get; } = [];

        public List<string> SensitiveQueryNames { get; } = [];

        public Guid? LogId { get; set; }

        public Guid PlannedLogId { get; } = Guid.NewGuid();

        public TokenSet? Tokens { get; set; }

        public Exception? Exception { get; private set; }

        public string? HookErrorsJson { get; set; }

        public void Fail(ErrorCategory category, string? message, Exception? exception = null)
        {
            IsSuccess = false;
            ErrorCategory = category;
            ErrorMessage = message;
            Exception = exception;
        }
    }

    private static partial class EngineLog
    {
        [LoggerMessage(EventId = 2001, Level = LogLevel.Error, Message = "Writing the execution log failed (correlation id {CorrelationId}); the execution result is unaffected.")]
        public static partial void LogWriteFailed(ILogger logger, Exception exception, string correlationId);

        [LoggerMessage(EventId = 2002, Level = LogLevel.Error, Message = "Unhandled exception during execution (correlation id {CorrelationId}).")]
        public static partial void UnhandledException(ILogger logger, Exception exception, string correlationId);
    }
}
