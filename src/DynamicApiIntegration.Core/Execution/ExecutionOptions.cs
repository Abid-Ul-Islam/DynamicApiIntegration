using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Templating;
using DynamicApiIntegration.Core.Validation;

namespace DynamicApiIntegration.Core.Execution;

/// <summary>Global execution settings.</summary>
public sealed class ExecutionOptions
{
    /// <summary>The mode used when nothing else sets one. Default <see cref="ExecutionMode.Live"/>.</summary>
    public ExecutionMode DefaultExecutionMode { get; set; } = ExecutionMode.Live;

    /// <summary>The highest mode any execution may run in (<c>Off</c> &lt; <c>Shadow</c> &lt; <c>Live</c>), for example <c>Shadow</c> in staging. Default <c>Live</c>.</summary>
    public ExecutionMode MaxAllowedExecutionMode { get; set; } = ExecutionMode.Live;

    /// <summary>Whether <see cref="ExecutionRequest.ModeOverride"/> is honored. Default false: callers cannot change the stored mode.</summary>
    public bool AllowRuntimeModeOverride { get; set; }

    /// <summary>Whether metrics carry the tenant id as a tag. Off by default to bound cardinality; spans always carry it.</summary>
    public bool IncludeTenantInMetrics { get; set; }

    /// <summary>Template rendering options (missing token behavior and limits).</summary>
    public TemplateRenderOptions RenderOptions { get; set; } = new();

    /// <summary>Configuration rules also checked at run time.</summary>
    public ConfigurationValidationOptions Validation { get; set; } = new();
}

/// <summary>Resolves the effective execution mode.</summary>
public static class ExecutionModeResolver
{
    /// <summary>
    /// Resolves the mode: the runtime override if allowed, otherwise the subscription mode, otherwise the endpoint mode,
    /// otherwise the default; then caps it at <see cref="ExecutionOptions.MaxAllowedExecutionMode"/>.
    /// </summary>
    /// <param name="options">The options.</param>
    /// <param name="runtimeOverride">The request's override.</param>
    /// <param name="subscriptionMode">The subscription's mode.</param>
    /// <param name="endpointMode">The endpoint's mode.</param>
    public static ExecutionMode Resolve(ExecutionOptions options, ExecutionMode? runtimeOverride, ExecutionMode? subscriptionMode, ExecutionMode? endpointMode)
    {
        ArgumentNullException.ThrowIfNull(options);
        var mode = (options.AllowRuntimeModeOverride ? runtimeOverride : null) ?? subscriptionMode ?? endpointMode ?? options.DefaultExecutionMode;
        return mode > options.MaxAllowedExecutionMode ? options.MaxAllowedExecutionMode : mode;
    }
}
