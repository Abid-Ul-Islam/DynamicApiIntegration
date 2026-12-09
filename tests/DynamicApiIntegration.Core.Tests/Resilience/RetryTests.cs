using System.Net;
using System.Net.Http.Headers;
using DynamicApiIntegration.Core.Execution;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Resilience;

namespace DynamicApiIntegration.Core.Tests.Resilience;

public class RetryTests
{
    private static ApiSubscription Get(int? retries = 3, int delayMs = 500, BackoffStrategy strategy = BackoffStrategy.Exponential, bool jitter = false) => new()
    {
        Name = "s",
        HttpMethod = HttpMethodType.Get,
        MaxRetryCount = retries,
        RetryDelayMilliseconds = delayMs,
        BackoffStrategy = strategy,
        UseJitter = jitter,
    };

    private static Func<int, Task<HttpResponseMessage>> Respond(params Func<HttpResponseMessage>[] responses) =>
        n => Task.FromResult(responses[Math.Min(n, responses.Length - 1)]());

    [Fact]
    public async Task Transient_503_then_success()
    {
        using var h = new ResilienceHarness(new ScriptedHandler(503, 200));
        var result = await h.Run(Get());
        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.AttemptCount);
        Assert.Null(result.ErrorCategory);
    }

    [Fact]
    public async Task Non_retryable_status()
    {
        using var h = new ResilienceHarness(new ScriptedHandler(400, 200));
        var result = await h.Run(Get());
        Assert.False(result.IsSuccess);
        Assert.Equal(1, result.AttemptCount);
        Assert.Equal(ErrorCategory.HttpError, result.ErrorCategory);
        Assert.Equal(400, result.LastAttempt!.StatusCode);
    }

    [Fact]
    public async Task Failure_after_all_retries_returns_last_status()
    {
        using var h = new ResilienceHarness(new ScriptedHandler(500));
        var result = await h.Run(Get(retries: 2));
        Assert.Equal(3, result.AttemptCount);
        Assert.Equal(500, result.LastAttempt!.StatusCode);
        Assert.Equal(ErrorCategory.HttpError, result.ErrorCategory);
    }

    [Fact]
    public async Task Post_without_idempotency_key_is_not_retried()
    {
        using var h = new ResilienceHarness(new ScriptedHandler(503, 200));
        var subscription = Get(retries: 3);
        subscription.HttpMethod = HttpMethodType.Post;

        var result = await h.Run(subscription);

        Assert.Equal(1, result.AttemptCount);
        Assert.Equal(1, h.Handler.Calls);
    }

    [Fact]
    public async Task Get_defaults_to_three_retries()
    {
        using var h = new ResilienceHarness(new ScriptedHandler(503));
        Assert.Equal(4, (await h.Run(Get(retries: null))).AttemptCount);
    }

    [Fact]
    public async Task Exponential_without_jitter()
    {
        using var h = new ResilienceHarness(new ScriptedHandler(503));
        await h.Run(Get(retries: 3));
        Assert.Equal([500, 1000, 2000], h.Delays.Select(d => d.TotalMilliseconds));
    }

    [Theory]
    [InlineData(BackoffStrategy.Constant, new[] { 500.0, 500, 500 })]
    [InlineData(BackoffStrategy.Linear, new[] { 500.0, 1000, 1500 })]
    [InlineData(BackoffStrategy.Exponential, new[] { 500.0, 1000, 2000 })]
    public void Backoff_strategies(BackoffStrategy strategy, double[] expected)
    {
        var subscription = Get(strategy: strategy);
        Assert.Equal(expected, Enumerable.Range(1, 3).Select(n => RetryPolicy.BackoffDelay(subscription, n, 0.3).TotalMilliseconds));
    }

    [Fact]
    public void Jitter_spreads_delays_around_the_backoff()
    {
        var subscription = Get(jitter: true);
        Assert.Equal(375, RetryPolicy.BackoffDelay(subscription, 1, 0).TotalMilliseconds);
        Assert.Equal(1000, RetryPolicy.BackoffDelay(subscription, 2, 0.5).TotalMilliseconds);
        Assert.InRange(RetryPolicy.BackoffDelay(subscription, 3, 0.999).TotalMilliseconds, 2400, 2500);
        Assert.Equal(TimeSpan.FromHours(1), RetryPolicy.BackoffDelay(subscription, 200, 0.5));
    }

    [Fact]
    public async Task Retry_after_within_cap_sets_the_next_delay()
    {
        var response = () => new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(2)) } };
        using var h = new ResilienceHarness(new ScriptedHandler(Respond(response, () => new HttpResponseMessage(HttpStatusCode.OK))));

        var result = await h.Run(Get());

        Assert.True(result.IsSuccess);
        Assert.Equal([TimeSpan.FromSeconds(2)], h.Delays);
        Assert.Equal(TimeSpan.FromSeconds(2), result.Attempts[1].DelayBefore);
    }

    [Fact]
    public async Task Retry_after_as_http_date()
    {
        using var h = new ResilienceHarness(new ScriptedHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        var date = h.Time.GetUtcNow().AddSeconds(5);
        var outcome = new AttemptOutcome { StatusCode = 503, RetryAfter = new RetryConditionHeaderValue(date) };
        Assert.Equal(TimeSpan.FromSeconds(5), RetryPolicy.RetryAfter(outcome, h.Time.GetUtcNow()));
        Assert.Equal(TimeSpan.Zero, RetryPolicy.RetryAfter(outcome, date.AddSeconds(10)));
        Assert.Null(RetryPolicy.RetryAfter(new AttemptOutcome { StatusCode = 500, RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(1)) }, date));
    }

    [Fact]
    public async Task Retry_after_over_cap_stops_retrying()
    {
        var response = () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(3600)) } };
        var options = new ResilienceOptions { ExecutionBudget = TimeSpan.FromHours(2), CircuitBreaker = { Enabled = false } };
        using var h = new ResilienceHarness(new ScriptedHandler(Respond(response)), options);

        var result = await h.Run(Get());

        Assert.False(result.IsSuccess);
        Assert.Equal(1, result.AttemptCount);
        Assert.Equal(503, result.LastAttempt!.StatusCode);
        Assert.Equal(ErrorCategory.HttpError, result.ErrorCategory);
        Assert.Contains("Retry-After", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(h.Delays);
    }

    [Fact]
    public async Task Budget_exhausted_stops_with_timeout()
    {
        using var h = new ResilienceHarness(new ScriptedHandler(503), new ResilienceOptions { ExecutionBudget = TimeSpan.FromSeconds(1), CircuitBreaker = { Enabled = false } });

        var result = await h.Run(Get(delayMs: 2000, strategy: BackoffStrategy.Constant));

        Assert.Equal(1, result.AttemptCount);
        Assert.Equal(ErrorCategory.Timeout, result.ErrorCategory);
        Assert.Empty(h.Delays);
    }

    [Fact]
    public async Task Backoff_that_overruns_the_budget_stops_with_timeout()
    {
        using var h = new ResilienceHarness(new ScriptedHandler(503), new ResilienceOptions { ExecutionBudget = TimeSpan.FromSeconds(5), CircuitBreaker = { Enabled = false } });
        h.Executor.Delay = (d, _) =>
        {
            h.Time.Advance(d + TimeSpan.FromSeconds(4)); // a timer firing late: 2 s planned, 6 s taken
            return Task.CompletedTask;
        };

        var result = await h.Run(Get(retries: 3, delayMs: 2000, strategy: BackoffStrategy.Constant));

        Assert.Equal(1, result.AttemptCount);
        Assert.Equal(ErrorCategory.Timeout, result.ErrorCategory);
        Assert.Equal(503, result.LastAttempt!.StatusCode);
        Assert.Contains("ran out before the next attempt", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Default_budget_is_attempt_timeout_times_attempts()
    {
        using var h = new ResilienceHarness(new ScriptedHandler(503));
        var subscription = Get(retries: 3, delayMs: 2000, strategy: BackoffStrategy.Constant);
        subscription.TimeoutSeconds = 3; // budget 12 s: attempts at 0, 2, 4, 6 s fit

        Assert.Equal(4, (await h.Run(subscription)).AttemptCount);

        subscription.RetryDelayMilliseconds = 5000; // 0, 5, 10 s; the next delay would reach 15 s
        using var h2 = new ResilienceHarness(new ScriptedHandler(503));
        var result = await h2.Run(subscription);
        Assert.Equal(3, result.AttemptCount);
        Assert.Equal(ErrorCategory.Timeout, result.ErrorCategory);
    }

    [Fact]
    public async Task Network_errors_retried_when_enabled()
    {
        using var h = new ResilienceHarness(new ScriptedHandler(n => n == 0 ? throw new HttpRequestException("reset") : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        Assert.Equal(2, (await h.Run(Get())).AttemptCount);

        using var off = new ResilienceHarness(new ScriptedHandler(_ => throw new HttpRequestException("reset")));
        var subscription = Get();
        subscription.RetryOnHttpRequestException = false;
        var result = await off.Run(subscription);
        Assert.Equal(1, result.AttemptCount);
        Assert.Equal(ErrorCategory.HttpError, result.ErrorCategory);
    }

    [Fact]
    public void Retry_conditions()
    {
        var subscription = Get();
        var defaults = new ResilienceOptions().DefaultRetryStatusCodes;
        Assert.True(RetryPolicy.IsRetryable(subscription, new AttemptOutcome { StatusCode = 429 }, defaults));
        Assert.False(RetryPolicy.IsRetryable(subscription, new AttemptOutcome { StatusCode = 404 }, defaults));
        Assert.False(RetryPolicy.IsRetryable(subscription, new AttemptOutcome { ErrorCategory = ErrorCategory.Timeout }, defaults));
        Assert.False(RetryPolicy.IsRetryable(subscription, new AttemptOutcome { ErrorCategory = ErrorCategory.Configuration }, defaults));

        subscription.RetryOnTimeout = true;
        subscription.RetryOnStatusCodes = "404";
        Assert.True(RetryPolicy.IsRetryable(subscription, new AttemptOutcome { ErrorCategory = ErrorCategory.Timeout }, defaults));
        Assert.True(RetryPolicy.IsRetryable(subscription, new AttemptOutcome { StatusCode = 404 }, defaults));
        Assert.False(RetryPolicy.IsRetryable(subscription, new AttemptOutcome { StatusCode = 503 }, defaults));
    }

    [Fact]
    public async Task Success_condition_failure_on_200_is_not_retried()
    {
        using var h = new ResilienceHarness(new ScriptedHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"status":"error"}""") })));
        var subscription = Get();
        subscription.SuccessConditionJson = """{"path":"status","op":"eq","value":"ok"}""";

        var result = await h.Run(subscription);

        Assert.False(result.IsSuccess);
        Assert.Equal(1, result.AttemptCount);
        Assert.Equal(ErrorCategory.HttpError, result.ErrorCategory);
        Assert.Contains("success condition", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Caller_cancellation_during_backoff_stops_attempts()
    {
        var firstCall = new TaskCompletionSource();
        var handler = new ScriptedHandler(_ =>
        {
            firstCall.TrySetResult();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        });
        using var h = new ResilienceHarness(handler);
        h.Executor.Delay = null; // real Task.Delay on the fake clock: never completes unless time is advanced
        using var cts = new CancellationTokenSource();

        var run = h.Run(Get(retries: 3), cancellationToken: cts.Token);
        await firstCall.Task;
        await Task.Delay(50);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        h.Time.Advance(TimeSpan.FromMinutes(5));
        await Task.Delay(50);
        Assert.Equal(1, handler.Calls);
    }
}
