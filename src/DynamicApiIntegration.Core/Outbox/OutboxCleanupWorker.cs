using DynamicApiIntegration.Core.Abstractions.Stores;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DynamicApiIntegration.Core.Outbox;

/// <summary>
/// Deletes completed outbox messages older than <see cref="OutboxOptions.Retention"/>: once at start, then every
/// <see cref="OutboxOptions.CleanupInterval"/>. Dead-lettered messages are kept. Safe to run on several instances.
/// </summary>
public sealed partial class OutboxCleanupWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly OutboxOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<OutboxCleanupWorker>? _logger;

    /// <summary>Creates the worker.</summary>
    /// <param name="scopes">Creates a scope per run, from which the outbox store is resolved.</param>
    /// <param name="options">The outbox settings.</param>
    /// <param name="timeProvider">The clock; defaults to the system clock.</param>
    /// <param name="logger">The logger.</param>
    public OutboxCleanupWorker(IServiceScopeFactory scopes, OutboxOptions options, TimeProvider? timeProvider = null, ILogger<OutboxCleanupWorker>? logger = null)
    {
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _time = timeProvider ?? TimeProvider.System;
        _logger = logger;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var scope = _scopes.CreateAsyncScope();
                await using (scope.ConfigureAwait(false))
                {
                    var store = scope.ServiceProvider.GetRequiredService<IOutboxStore>();
                    await new OutboxOperations(store, _options, _time, scope.ServiceProvider.GetService<ILogger<OutboxOperations>>())
                        .PurgeExpiredAsync(stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // A failed cleanup is retried at the next interval.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                Log.Failed((ILogger?)_logger ?? NullLogger.Instance, ex);
            }

            try
            {
                await Task.Delay(_options.CleanupInterval, _time, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = 6022, Level = LogLevel.Error, Message = "Outbox cleanup failed; it runs again at the next interval.")]
        public static partial void Failed(ILogger logger, Exception exception);
    }
}
