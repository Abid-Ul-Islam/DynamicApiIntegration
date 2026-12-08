using System.Net;
using DynamicApiIntegration.Core.Execution;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Resilience;

namespace DynamicApiIntegration.Core.Tests.Resilience;

public class CircuitAndConcurrencyTests
{
    private static readonly ApiSubscription NoRetry = new() { Name = "s", HttpMethod = HttpMethodType.Get, MaxRetryCount = 0 };

    private static async Task WaitForCalls(ScriptedHandler handler, int calls)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (handler.Calls < calls)
        {
            Assert.True(DateTime.UtcNow < deadline, $"Expected {calls} calls, saw {handler.Calls}.");
            await Task.Delay(5);
        }
    }

    private static ResilienceOptions BreakerOptions() => new()
    {
        CircuitBreaker = { FailureRatio = 0.5, MinimumThroughput = 2, SamplingDuration = TimeSpan.FromSeconds(10), BreakDuration = TimeSpan.FromSeconds(30) },
    };

    [Fact]
    public async Task Circuit_opens_and_fails_fast_without_sending()
    {
        using var h = new ResilienceHarness(new ScriptedHandler(500), BreakerOptions());
        await h.Run(NoRetry);
        await h.Run(NoRetry);

        var result = await h.Run(NoRetry);

        Assert.Equal(ErrorCategory.CircuitOpen, result.ErrorCategory);
        Assert.Equal(0, result.AttemptCount);
        Assert.Equal(2, h.Handler.Calls);
    }

    [Fact]
    public async Task Half_open_allows_one_probe_whose_success_closes_the_circuit()
    {
        var healthy = false;
        var release = new TaskCompletionSource();
        var handler = new ScriptedHandler(async _ =>
        {
            if (!healthy)
            {
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }

            await release.Task;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var h = new ResilienceHarness(handler, BreakerOptions());
        await h.Run(NoRetry);
        await h.Run(NoRetry);
        Assert.Equal(ErrorCategory.CircuitOpen, (await h.Run(NoRetry)).ErrorCategory);

        h.Time.Advance(TimeSpan.FromSeconds(31));
        healthy = true;
        var probe = h.Run(NoRetry);
        await WaitForCalls(handler, 3);

        Assert.Equal(ErrorCategory.CircuitOpen, (await h.Run(NoRetry)).ErrorCategory);
        release.SetResult();
        Assert.True((await probe).IsSuccess);
        Assert.True((await h.Run(NoRetry)).IsSuccess);
    }

    [Fact]
    public async Task Client_errors_do_not_open_the_circuit()
    {
        using var h = new ResilienceHarness(new ScriptedHandler(404), BreakerOptions());
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(ErrorCategory.HttpError, (await h.Run(NoRetry)).ErrorCategory);
        }

        Assert.Equal(5, h.Handler.Calls);
    }

    [Fact]
    public async Task Open_circuit_for_acme_does_not_block_globex_on_a_shared_endpoint()
    {
        var handler = new ScriptedHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        using var h = new ResilienceHarness(handler, BreakerOptions());
        await h.Run(NoRetry, "acme");
        await h.Run(NoRetry, "acme");
        Assert.Equal(ErrorCategory.CircuitOpen, (await h.Run(NoRetry, "acme")).ErrorCategory);

        var globex = await h.Run(NoRetry, "globex");

        Assert.Equal(1, globex.AttemptCount);
        Assert.Equal(500, globex.LastAttempt!.StatusCode);
    }

    [Fact]
    public async Task Circuit_opening_mid_retry_stops_the_retries()
    {
        using var h = new ResilienceHarness(new ScriptedHandler(503), BreakerOptions());
        var result = await h.Run(new ApiSubscription { Name = "s", HttpMethod = HttpMethodType.Get, MaxRetryCount = 5, UseJitter = false });

        Assert.Equal(ErrorCategory.CircuitOpen, result.ErrorCategory);
        Assert.Equal(2, result.AttemptCount);
    }

    [Theory]
    [InlineData(500, null, true)]
    [InlineData(503, null, true)]
    [InlineData(408, null, true)]
    [InlineData(429, null, true)]
    [InlineData(400, null, false)]
    [InlineData(404, null, false)]
    [InlineData(200, null, false)]
    [InlineData(null, ErrorCategory.HttpError, true)]
    [InlineData(null, ErrorCategory.Timeout, true)]
    [InlineData(null, ErrorCategory.Configuration, false)]
    public void Breaker_failure_classification(int? status, ErrorCategory? category, bool failure) =>
        Assert.Equal(failure, EndpointResilienceRegistry.IsBreakerFailure(new AttemptOutcome { StatusCode = status, ErrorCategory = category }));

    [Fact]
    public async Task Concurrency_limit_reached_with_full_queue_is_throttled()
    {
        var release = new TaskCompletionSource();
        var handler = new ScriptedHandler(async _ =>
        {
            await release.Task;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var options = new ResilienceOptions { CircuitBreaker = { Enabled = false }, ConcurrencyLimit = new() { MaxConcurrentRequests = 2, QueueLimit = 0 } };
        using var h = new ResilienceHarness(handler, options);

        var first = h.Run(NoRetry);
        var second = h.Run(NoRetry);
        await WaitForCalls(handler, 2);

        var third = await h.Run(NoRetry);

        Assert.Equal(ErrorCategory.Throttled, third.ErrorCategory);
        Assert.Equal(0, third.AttemptCount);
        Assert.Equal(2, handler.Calls);

        var otherTenant = h.Run(NoRetry, "globex");
        await WaitForCalls(handler, 3);

        release.SetResult();
        Assert.True((await first).IsSuccess);
        Assert.True((await second).IsSuccess);
        Assert.True((await otherTenant).IsSuccess);
    }

    [Fact]
    public async Task Queued_execution_waits_for_a_slot()
    {
        var release = new TaskCompletionSource();
        var handler = new ScriptedHandler(async n =>
        {
            if (n == 0)
            {
                await release.Task;
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var options = new ResilienceOptions { CircuitBreaker = { Enabled = false }, ConcurrencyLimit = new() { MaxConcurrentRequests = 1, QueueLimit = 1 } };
        using var h = new ResilienceHarness(handler, options);

        var first = h.Run(NoRetry);
        await WaitForCalls(handler, 1);

        var queued = h.Run(NoRetry);
        await Task.Delay(50);
        Assert.Equal(1, handler.Calls);
        Assert.False(queued.IsCompleted);

        release.SetResult();
        Assert.True((await first).IsSuccess);
        Assert.True((await queued).IsSuccess);
    }
}
