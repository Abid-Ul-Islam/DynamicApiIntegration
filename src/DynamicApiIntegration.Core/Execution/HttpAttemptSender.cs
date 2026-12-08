using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Execution;

/// <summary>The outcome of one HTTP attempt.</summary>
public sealed class AttemptOutcome
{
    /// <summary>The response status code, or null when no response was received.</summary>
    public int? StatusCode { get; init; }

    /// <summary>The response headers (content headers included), with sensitive values redacted.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> ResponseHeaders { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>The <c>Retry-After</c> header, if the response had one.</summary>
    public System.Net.Http.Headers.RetryConditionHeaderValue? RetryAfter { get; init; }

    /// <summary>The bounded response body, or null.</summary>
    public string? Body { get; init; }

    /// <summary>Whether the body was truncated.</summary>
    public bool IsBodyTruncated { get; init; }

    /// <summary>The error category when no response was received, or null.</summary>
    public ErrorCategory? ErrorCategory { get; init; }

    /// <summary>The error message when no response was received, or null.</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>The exception when no response was received, or null.</summary>
    public Exception? Exception { get; init; }
}

/// <summary>
/// Sends one attempt: builds a fresh message, enforces the timeout, reads the body up to the limit and maps failures to
/// categories. Caller cancellation is rethrown as <see cref="OperationCanceledException"/>; a timeout is returned as
/// <see cref="ErrorCategory.Timeout"/>.
/// </summary>
public sealed class HttpAttemptSender
{
    private readonly OutboundRequestPolicy _policy;
    private readonly TimeProvider _time;

    /// <summary>Creates the sender.</summary>
    /// <param name="policy">The outbound policy (URL checks and response limit).</param>
    /// <param name="timeProvider">The time provider for timeouts.</param>
    public HttpAttemptSender(OutboundRequestPolicy policy, TimeProvider? timeProvider = null)
    {
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Sends one attempt.</summary>
    /// <param name="client">The endpoint's client (its primary handler should come from <see cref="OutboundHttpHandlerFactory"/>).</param>
    /// <param name="request">The rendered request.</param>
    /// <param name="timeout">The attempt timeout.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <exception cref="OperationCanceledException">The caller cancelled.</exception>
    /// <exception cref="EndpointConfigurationException">The URL is not allowed; nothing is sent.</exception>
    public async Task<AttemptOutcome> SendAsync(HttpClient client, OutboundRequest request, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(request);
        _policy.EnsureAllowed(request.Uri);
        cancellationToken.ThrowIfCancellationRequested();

        using var timeoutSource = new CancellationTokenSource(timeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token);
        try
        {
            using var message = request.CreateMessage();
            using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            var body = await BoundedResponseReader.ReadAsync(response.Content, _policy.Options.MaxResponseBytes, linked.Token).ConfigureAwait(false);
            return new AttemptOutcome
            {
                StatusCode = (int)response.StatusCode,
                ResponseHeaders = SensitiveHeaders.Sanitize(response),
                RetryAfter = response.Headers.RetryAfter,
                Body = body.Text,
                IsBodyTruncated = body.IsTruncated,
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex) when (timeoutSource.IsCancellationRequested)
        {
            return Failure(Models.ErrorCategory.Timeout, $"The attempt timed out after {timeout.TotalSeconds:0.###} s.", ex);
        }
        catch (HttpRequestException ex) when (FindBlocked(ex) is { } blocked)
        {
            return Failure(Models.ErrorCategory.Configuration, blocked.Message, blocked);
        }
        catch (HttpRequestException ex)
        {
            return Failure(Models.ErrorCategory.HttpError, ex.Message, ex);
        }
    }

    private static AttemptOutcome Failure(ErrorCategory category, string message, Exception exception) =>
        new() { ErrorCategory = category, ErrorMessage = message, Exception = exception };

    private static OutboundRequestBlockedException? FindBlocked(Exception? exception)
    {
        for (; exception is not null; exception = exception.InnerException)
        {
            if (exception is OutboundRequestBlockedException blocked)
            {
                return blocked;
            }
        }

        return null;
    }
}
