using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.DependencyInjection;
using DynamicApiIntegration.Core.Triggers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DynamicApiIntegration.Core.Outbox;

/// <summary>
/// Delivers outbox messages in the background. Each poll opens a service scope, expands pending messages into
/// deliveries, and claims and attempts due deliveries under a lease, so several instances can run against one store.
/// It polls every <see cref="OutboxOptions.PollingInterval"/> while there is work and backs off to
/// <see cref="OutboxOptions.MaxIdlePollingInterval"/> while idle.
/// </summary>
/// <remarks>
/// On stop it claims nothing new and lets attempts in progress finish. If the host's shutdown timeout runs out first,
/// those attempts are cancelled without recording an outcome, so their leases expire and another worker retries them.
/// </remarks>
public sealed partial class OutboxDeliveryWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly OutboxOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _abort = new();
    private DateTimeOffset? _lastStatistics;

    /// <summary>Creates the worker.</summary>
    /// <param name="scopes">Creates a scope per poll, from which the outbox store, publisher and configuration stores are resolved.</param>
    /// <param name="options">The outbox settings.</param>
    /// <param name="timeProvider">The clock; defaults to the system clock.</param>
    /// <param name="logger">The logger.</param>
    public OutboxDeliveryWorker(IServiceScopeFactory scopes, OutboxOptions options, TimeProvider? timeProvider = null, ILogger<OutboxDeliveryWorker>? logger = null)
    {
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _time = timeProvider ?? TimeProvider.System;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
        Owner = $"{Environment.MachineName}/{Environment.ProcessId}/{Guid.NewGuid():N}";
    }

    /// <summary>The lease owner id of this worker instance.</summary>
    public string Owner { get; }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        // When the host stops waiting, abandon attempts in progress instead of leaving them running.
        using var registration = cancellationToken.Register(() => _abort.Cancel());
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        _abort.Dispose();
        base.Dispose();
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        var delay = _options.PollingInterval;
        while (!stoppingToken.IsCancellationRequested)
        {
            bool worked;
            try
            {
                worked = await RunCycleAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // A failed poll (for example, the database is down) must not stop the worker.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                Log.CycleFailed(_logger, ex);
                worked = false;
            }

            delay = NextPollDelay(delay, worked, _options);
            try
            {
                await Task.Delay(delay, _time, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task<bool> RunCycleAsync(CancellationToken stoppingToken)
    {
        var scope = _scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var services = scope.ServiceProvider;
            var integration = services.GetService<DynamicApiIntegrationOptions>();
            var processor = new OutboxDeliveryProcessor(
                new OutboxProcessorServices
                {
                    Store = services.GetRequiredService<IOutboxStore>(),
                    Publisher = services.GetRequiredService<IOutboxDeliveryPublisher>(),
                    Triggers = services.GetRequiredService<ITriggerStore>(),
                    Subscriptions = services.GetRequiredService<ISubscriptionStore>(),
                    Conditions = services.GetService<ITriggerConditionEvaluator>(),
                    Events = integration?.Events,
                    Validation = integration?.Execution.Validation,
                },
                _options,
                Owner,
                _time,
                services.GetService<ILogger<OutboxDeliveryWorker>>() ?? _logger);
            var worked = await processor.RunOnceAsync(stoppingToken, _abort.Token).ConfigureAwait(false);
            var now = _time.GetUtcNow();
            if (_lastStatistics is null || now - _lastStatistics >= _options.StatisticsInterval)
            {
                _lastStatistics = now;
                try
                {
                    await processor.RefreshStatisticsAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
#pragma warning disable CA1031 // Metrics must not stop delivery.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    Log.StatisticsFailed(_logger, ex);
                }
            }

            return worked;
        }
    }

    /// <summary>The poll interval after work, otherwise the previous delay doubled, up to the idle maximum.</summary>
    internal static TimeSpan NextPollDelay(TimeSpan previous, bool worked, OutboxOptions options)
    {
        if (worked)
        {
            return options.PollingInterval;
        }

        var doubled = previous * 2;
        return doubled < options.MaxIdlePollingInterval ? doubled : options.MaxIdlePollingInterval;
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = 6010, Level = LogLevel.Error, Message = "An outbox poll failed; the worker backs off and tries again.")]
        public static partial void CycleFailed(ILogger logger, Exception exception);

        [LoggerMessage(EventId = 6011, Level = LogLevel.Warning, Message = "The outbox statistics could not be read; the outbox gauges keep their last values.")]
        public static partial void StatisticsFailed(ILogger logger, Exception exception);
    }
}
