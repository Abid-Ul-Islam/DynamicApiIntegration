using Microsoft.Extensions.Logging;

namespace DynamicApiIntegration.Core.Auth;

/// <summary>Authentication behavior.</summary>
public sealed class AuthenticationOptions
{
    /// <summary>
    /// Allow literal credential values in auth records whose secrets are not resolved through the secret resolver.
    /// Default false: such records fail with a <c>Configuration</c> error. When true, a warning is logged at startup.
    /// </summary>
    public bool AllowPlainTextCredentials { get; set; }

    /// <summary>Treat an endpoint without an auth record as a configuration error instead of auth type <c>None</c>. Default false.</summary>
    public bool TreatMissingAuthAsError { get; set; }

    /// <summary>
    /// Let extra headers override headers set by authentication (for example <c>Authorization</c>). Default false:
    /// authentication wins and a warning is logged.
    /// </summary>
    public bool AllowAuthHeaderOverride { get; set; }

    /// <summary>Logs the startup warnings these options call for.</summary>
    /// <param name="logger">The logger.</param>
    public void LogStartupWarnings(ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        if (AllowPlainTextCredentials)
        {
            AuthLog.PlainTextCredentialsAllowed(logger);
        }

        if (AllowAuthHeaderOverride)
        {
            AuthLog.AuthHeaderOverrideAllowed(logger);
        }
    }
}

internal static partial class AuthLog
{
    [LoggerMessage(EventId = 1001, Level = LogLevel.Warning,
        Message = "AllowPlainTextCredentials is enabled: credentials stored as plain text in the configuration store will be used. Prefer secret references resolved through an ISecretResolver.")]
    public static partial void PlainTextCredentialsAllowed(ILogger logger);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Warning,
        Message = "AllowAuthHeaderOverride is enabled: extra headers can replace authentication headers.")]
    public static partial void AuthHeaderOverrideAllowed(ILogger logger);

    [LoggerMessage(EventId = 1003, Level = LogLevel.Warning,
        Message = "Extra header '{HeaderName}' was ignored because authentication sets it. Enable AllowAuthHeaderOverride to change this.")]
    public static partial void ExtraHeaderOverridden(ILogger logger, string headerName);

    [LoggerMessage(EventId = 1004, Level = LogLevel.Warning,
        Message = "Content header '{HeaderName}' was dropped because the request has no body.")]
    public static partial void ContentHeaderDropped(ILogger logger, string headerName);

    [LoggerMessage(EventId = 1005, Level = LogLevel.Warning,
        Message = "Header '{HeaderName}' was dropped because it is controlled by the HTTP stack.")]
    public static partial void RestrictedHeaderDropped(ILogger logger, string headerName);
}
