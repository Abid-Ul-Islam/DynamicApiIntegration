namespace DynamicApiIntegration.Core.Models;

/// <summary>
/// How an execution behaves. Values are ordered from least to most effect (<see cref="Off"/> &lt;
/// <see cref="Shadow"/> &lt; <see cref="Live"/>), so a cap is the minimum of two modes.
/// </summary>
public enum ExecutionMode
{
    /// <summary>Nothing happens: no HTTP call, no log record, no hook.</summary>
    Off = 0,

    /// <summary>The request is fully built and logged, but never sent.</summary>
    Shadow = 1,

    /// <summary>The request is sent to the third party.</summary>
    Live = 2,
}
