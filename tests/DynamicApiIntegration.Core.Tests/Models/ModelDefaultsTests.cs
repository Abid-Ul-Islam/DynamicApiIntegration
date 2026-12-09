using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Tests.Models;

public class ModelDefaultsTests
{
    [Fact]
    public void Endpoint_defaults_to_live_active_and_30s_timeout()
    {
        var endpoint = new ApiEndpoint();
        Assert.Equal(ExecutionMode.Live, endpoint.ExecutionMode);
        Assert.True(endpoint.IsActive);
        Assert.Equal(30, endpoint.DefaultTimeoutSeconds);
        Assert.Null(endpoint.TenantId);
    }

    [Fact]
    public void Subscription_defaults()
    {
        var subscription = new ApiSubscription();
        Assert.Equal("application/json", subscription.ContentType);
        Assert.Null(subscription.ExecutionMode);
        Assert.True(subscription.IsActive);
        Assert.True(subscription.UseJitter);
        Assert.Equal(BackoffStrategy.Exponential, subscription.BackoffStrategy);
        Assert.Equal("Idempotency-Key", subscription.IdempotencyHeaderName);
        Assert.False(subscription.EnableIdempotencyKey);
        Assert.False(subscription.ExecuteOutcomeHooksInShadowMode);
        Assert.False(subscription.AllowRawBodyLogging);
        Assert.Equal(500, subscription.RetryDelayMilliseconds);
        Assert.True(subscription.RetryOnHttpRequestException);
        Assert.False(subscription.RetryOnTimeout);
        Assert.True(subscription.LogRequestBody);
        Assert.True(subscription.LogResponseBody);
    }

    [Theory]
    [InlineData(HttpMethodType.Post, 0)]
    [InlineData(HttpMethodType.Patch, 0)]
    [InlineData(HttpMethodType.Get, 3)]
    [InlineData(HttpMethodType.Put, 3)]
    [InlineData(HttpMethodType.Delete, 3)]
    public void Default_retry_count_depends_on_method(HttpMethodType method, int expected)
    {
        Assert.Equal(expected, new ApiSubscription { HttpMethod = method }.GetEffectiveMaxRetryCount());
    }

    [Theory]
    [InlineData(HttpMethodType.Post)]
    [InlineData(HttpMethodType.Patch)]
    public void Post_and_patch_are_not_retried_without_an_idempotency_key(HttpMethodType method)
    {
        var subscription = new ApiSubscription { HttpMethod = method, MaxRetryCount = 3 };
        Assert.Equal(0, subscription.GetEffectiveMaxRetryCount());

        subscription.EnableIdempotencyKey = true;
        Assert.Equal(3, subscription.GetEffectiveMaxRetryCount());
    }

    [Fact]
    public void Header_entry_defaults_to_replace()
    {
        Assert.Equal(HeaderMergeBehavior.Replace, new HeaderEntry().Behavior);
    }

    [Fact]
    public void Trigger_and_auth_defaults()
    {
        var trigger = new ApiTrigger();
        Assert.True(trigger.IsActive);
        Assert.Equal(0, trigger.ExecutionOrder);
        Assert.False(trigger.RunInParallel);
        Assert.Equal(AuthType.None, new EndpointAuth().AuthType);
    }

    [Fact]
    public void Execution_modes_are_ordered_off_shadow_live()
    {
        Assert.True(ExecutionMode.Off < ExecutionMode.Shadow);
        Assert.True(ExecutionMode.Shadow < ExecutionMode.Live);
    }

    [Fact]
    public void Execution_request_factories()
    {
        var byName = ExecutionRequest.ForName("Stripe", "Charge");
        Assert.Equal("Stripe", byName.EndpointName);
        Assert.Equal("Charge", byName.SubscriptionName);
        Assert.Empty(byName.Tokens);

        var id = Guid.NewGuid();
        Assert.Equal(id, ExecutionRequest.ForSubscriptionId(id).SubscriptionId);
        Assert.Throws<ArgumentException>(() => ExecutionRequest.ForName(" ", "x"));
    }
}
