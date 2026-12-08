using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Abstractions;

/// <summary>Executes one subscription.</summary>
public interface IApiExecutionEngine
{
    /// <summary>
    /// Executes a subscription. Failures are returned as results; only caller cancellation throws.
    /// </summary>
    /// <param name="request">What to execute, with tokens, headers and options.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <exception cref="OperationCanceledException">The caller cancelled.</exception>
    Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken = default);
}
