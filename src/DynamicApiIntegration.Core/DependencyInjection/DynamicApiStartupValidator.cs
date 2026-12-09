using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DynamicApiIntegration.Core.DependencyInjection;

/// <summary>
/// Runs when the host starts: fails start-up on invalid settings or missing stores, with messages naming what to
/// change, and logs warnings for relaxed security settings.
/// </summary>
public sealed partial class DynamicApiStartupValidator : IHostedService
{
    private static readonly Type[] s_stores =
        [typeof(IEndpointStore), typeof(IEndpointAuthStore), typeof(ISubscriptionStore), typeof(ITriggerStore), typeof(IExecutionLogStore)];

    private readonly DynamicApiIntegrationOptions _options;
    private readonly IServiceProviderIsService _services;
    private readonly ILogger _logger;
    private readonly OutboxOptions? _outbox;

    /// <summary>Creates the validator.</summary>
    /// <param name="options">The settings.</param>
    /// <param name="services">Checks which services are registered.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="outbox">The outbox settings, when the outbox is enabled.</param>
    public DynamicApiStartupValidator(DynamicApiIntegrationOptions options, IServiceProviderIsService services, ILogger<DynamicApiStartupValidator>? logger = null, OutboxOptions? outbox = null)
    {
        _outbox = outbox;
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    /// <summary>Validates; throws <see cref="InvalidOperationException"/> listing every problem.</summary>
    public void Validate()
    {
        var errors = _options.Validate().ToList();
        if (_outbox is not null)
        {
            errors.AddRange(_outbox.Validate(_options.Resilience, _options.Hooks));
        }

        errors.AddRange(s_stores
            .Where(t => !_services.IsService(t))
            .Select(t => $"No {t.Name} is registered. Call UseStore<T>() on the builder (or add the EF Core package's AddDynamicApiEntityFrameworkStores()).") );
        if (errors.Count > 0)
        {
            throw new InvalidOperationException("DynamicApiIntegration is misconfigured:" + Environment.NewLine + string.Join(Environment.NewLine, errors.Select(e => " - " + e)));
        }

        _options.Authentication.LogStartupWarnings(_logger);
        if (_options.OutboundSafety.AllowInsecureHttp)
        {
            StartupLog.InsecureHttpAllowed(_logger);
        }

        if (_options.Execution.AllowRuntimeModeOverride)
        {
            StartupLog.RuntimeOverrideAllowed(_logger, _options.Execution.MaxAllowedExecutionMode.ToString());
        }
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        Validate();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static partial class StartupLog
    {
        [LoggerMessage(EventId = 5001, Level = LogLevel.Warning, Message = "OutboundSafety.AllowInsecureHttp is on: credentials and payloads may be sent over plain http. Use InsecureHttpHosts for specific hosts instead.")]
        public static partial void InsecureHttpAllowed(ILogger logger);

        [LoggerMessage(EventId = 5002, Level = LogLevel.Warning, Message = "Execution.AllowRuntimeModeOverride is on: callers can change the stored execution mode (still capped at {Cap}).")]
        public static partial void RuntimeOverrideAllowed(ILogger logger, string cap);
    }
}
