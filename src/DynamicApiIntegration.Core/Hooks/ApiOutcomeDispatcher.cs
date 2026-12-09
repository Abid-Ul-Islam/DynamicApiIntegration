using DynamicApiIntegration.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DynamicApiIntegration.Core.Hooks;

/// <summary>An error raised by an outcome handler.</summary>
/// <param name="Key">The key the handler was registered under.</param>
/// <param name="Handler">The handler type name.</param>
/// <param name="Callback"><c>success</c> or <c>failure</c>.</param>
/// <param name="ExceptionType">The exception type name (<c>TimeoutException</c> when the time limit passed).</param>
/// <param name="Message">The exception message.</param>
public sealed record OutcomeHookError(string Key, string Handler, string Callback, string ExceptionType, string Message);

/// <summary>Runs outcome handlers.</summary>
public interface IApiOutcomeDispatcher
{
    /// <summary>
    /// Runs the handlers matching the subscription, one after another, each with a time limit. Handler failures are
    /// isolated, logged and returned; they never throw.
    /// </summary>
    /// <param name="context">The outcome (a success or failure context).</param>
    /// <param name="cancellationToken">The caller's token; cancellation stops the remaining handlers.</param>
    Task<IReadOnlyList<OutcomeHookError>> DispatchAsync(ApiOutcomeContext context, CancellationToken cancellationToken);
}

/// <summary>
/// The default dispatcher. The key is chosen by the first rule with a registered handler: the subscription's outcome
/// handler key, the subscription name, <c>Endpoint:Subscription</c>, then <c>*</c> if fallback is enabled. Handlers are
/// resolved from a new DI scope per dispatch.
/// </summary>
public sealed partial class ApiOutcomeDispatcher : IApiOutcomeDispatcher
{
    private readonly IServiceScopeFactory _scopes;
    private readonly List<OutcomeHandlerRegistration> _registrations;
    private readonly OutcomeHookOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    /// <summary>Creates the dispatcher.</summary>
    /// <param name="scopes">Creates the scope for each dispatch.</param>
    /// <param name="registrations">The handler registrations, in registration order.</param>
    /// <param name="options">The options.</param>
    /// <param name="timeProvider">The time provider for the handler timeout.</param>
    /// <param name="logger">The logger.</param>
    public ApiOutcomeDispatcher(
        IServiceScopeFactory scopes,
        IEnumerable<OutcomeHandlerRegistration> registrations,
        OutcomeHookOptions? options = null,
        TimeProvider? timeProvider = null,
        ILogger<ApiOutcomeDispatcher>? logger = null)
    {
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _registrations = (registrations ?? throw new ArgumentNullException(nameof(registrations))).ToList();
        _options = options ?? new OutcomeHookOptions();
        _time = timeProvider ?? TimeProvider.System;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    /// <summary>Returns the handlers that would run for a subscription, in order, with the key that matched.</summary>
    /// <param name="endpoint">The endpoint.</param>
    /// <param name="subscription">The subscription.</param>
    public IReadOnlyList<OutcomeHandlerRegistration> Resolve(ApiEndpoint endpoint, ApiSubscription subscription)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(subscription);
        var keys = new List<string?> { subscription.OutcomeHandlerKey, subscription.Name, endpoint.Name + ":" + subscription.Name };
        if (_options.EnableFallbackHandlers)
        {
            keys.Add("*");
        }

        foreach (var key in keys.Where(k => !string.IsNullOrWhiteSpace(k)))
        {
            var matches = _registrations
                .Select((registration, index) => (registration, index))
                .Where(r => string.Equals(r.registration.Key, key, StringComparison.OrdinalIgnoreCase))
                .OrderBy(r => r.registration.Order)
                .ThenBy(r => r.index)
                .Select(r => r.registration)
                .ToList();
            if (matches.Count > 0)
            {
                return matches;
            }
        }

        return [];
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<OutcomeHookError>> DispatchAsync(ApiOutcomeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var handlers = Resolve(context.Endpoint, context.Subscription);
        if (handlers.Count == 0)
        {
            return [];
        }

        var errors = new List<OutcomeHookError>();
        using var activity = Telemetry.DynamicApiTelemetry.Source.StartActivity("dynamic_api.hooks");
        activity?.SetTag(Telemetry.DynamicApiTelemetry.Tags.Endpoint, context.Endpoint.Name);
        activity?.SetTag(Telemetry.DynamicApiTelemetry.Tags.Subscription, context.Subscription.Name);
        activity?.SetTag(Telemetry.DynamicApiTelemetry.Tags.Callback, context is ApiSuccessContext ? "success" : "failure");
        var metricTags = Telemetry.DynamicApiTelemetry.Names(context.Endpoint.Name, context.Subscription.Name);
        metricTags.Add(Telemetry.DynamicApiTelemetry.Tags.Callback, context is ApiSuccessContext ? "success" : "failure");
        var callback = context is ApiSuccessContext ? "success" : "failure";
        var scope = _scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            foreach (var registration in handlers)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    errors.Add(Error(registration, callback, new OperationCanceledException("The caller cancelled before this handler ran.")));
                    continue;
                }

                var handlerStarted = _time.GetTimestamp();
                var errorsBefore = errors.Count;
                using var timeout = new CancellationTokenSource(_options.HandlerTimeout, _time);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, cancellationToken);
                try
                {
                    var handler = (IApiOutcomeHandler)scope.ServiceProvider.GetRequiredService(registration.HandlerType);
                    var task = context switch
                    {
                        ApiSuccessContext success => handler.OnSuccessAsync(success, linked.Token).AsTask(),
                        ApiFailureContext failure => handler.OnFailureAsync(failure, linked.Token).AsTask(),
                        _ => Task.CompletedTask,
                    };

                    // WaitAsync bounds handlers that ignore their token.
                    await task.WaitAsync(linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                {
                    errors.Add(Error(registration, callback, new TimeoutException($"The handler did not finish within {_options.HandlerTimeout.TotalSeconds:0.###} s.")));
                }
#pragma warning disable CA1031 // Handler failures must never change the execution result.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    errors.Add(Error(registration, callback, ex));
                }
                finally
                {
                    Telemetry.DynamicApiTelemetry.HookDuration.Record(_time.GetElapsedTime(handlerStarted).TotalSeconds, metricTags);
                    if (errors.Count > errorsBefore)
                    {
                        Telemetry.DynamicApiTelemetry.HookErrors.Add(1, metricTags);
                    }
                }
            }
        }

        if (errors.Count > 0)
        {
            activity?.SetStatus(System.Diagnostics.ActivityStatusCode.Error, $"{errors.Count} handler(s) failed");
        }

        return errors;
    }

    private OutcomeHookError Error(OutcomeHandlerRegistration registration, string callback, Exception exception)
    {
        HookLog.HandlerFailed(_logger, exception, registration.HandlerType.Name, registration.Key, callback);
        return new OutcomeHookError(registration.Key, registration.HandlerType.Name, callback, exception.GetType().Name, exception.Message);
    }

    private static partial class HookLog
    {
        [LoggerMessage(EventId = 3001, Level = LogLevel.Error, Message = "Outcome handler {Handler} (key {Key}, {Callback} callback) failed; the execution result is unaffected.")]
        public static partial void HandlerFailed(ILogger logger, Exception exception, string handler, string key, string callback);
    }
}
