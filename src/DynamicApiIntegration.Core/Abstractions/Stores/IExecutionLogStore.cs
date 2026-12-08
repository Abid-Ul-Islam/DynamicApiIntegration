using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Abstractions.Stores;

/// <summary>
/// Writes execution log records. The record's <see cref="ApiExecutionLog.TenantId"/> carries the tenant scope.
/// Implementations may write directly, buffer to a background writer, or publish to a broker.
/// </summary>
public interface IExecutionLogStore
{
    /// <summary>Writes one execution log record.</summary>
    /// <param name="log">The sanitized record.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    Task WriteAsync(ApiExecutionLog log, CancellationToken cancellationToken = default);
}
