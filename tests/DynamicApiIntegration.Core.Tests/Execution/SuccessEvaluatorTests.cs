using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Execution;
using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Tests.Execution;

public class SuccessEvaluatorTests
{
    private const string StatusOk = """{"path":"status","op":"eq","value":"ok"}""";

    [Theory]
    [InlineData(200, true)]
    [InlineData(204, true)]
    [InlineData(299, true)]
    [InlineData(302, false)]
    [InlineData(404, false)]
    [InlineData(500, false)]
    public void Default_is_any_2xx(int status, bool success) =>
        Assert.Equal(success, SuccessEvaluator.Evaluate(new ApiSubscription(), status, null).IsSuccess);

    [Fact]
    public void Custom_success_codes()
    {
        var subscription = new ApiSubscription { SuccessStatusCodes = "200, 404" };
        Assert.True(SuccessEvaluator.Evaluate(subscription, 404, null).IsSuccess);
        Assert.False(SuccessEvaluator.Evaluate(subscription, 204, null).IsSuccess);
    }

    [Fact]
    public void Ok_status_with_error_body_fails_the_condition()
    {
        var subscription = new ApiSubscription { SuccessConditionJson = StatusOk };

        var result = SuccessEvaluator.Evaluate(subscription, 200, """{"status":"error"}""");

        Assert.False(result.IsSuccess);
        Assert.NotNull(result.FailureReason);
        Assert.True(SuccessEvaluator.Evaluate(subscription, 200, """{"status":"ok"}""").IsSuccess);
    }

    [Fact]
    public void Condition_requires_success_code_too_and_json_body()
    {
        var subscription = new ApiSubscription { SuccessConditionJson = StatusOk };
        Assert.False(SuccessEvaluator.Evaluate(subscription, 500, """{"status":"ok"}""").IsSuccess);
        Assert.False(SuccessEvaluator.Evaluate(subscription, 200, "<html>ok</html>").IsSuccess);
        Assert.False(SuccessEvaluator.Evaluate(subscription, 200, null).IsSuccess);
    }

    [Fact]
    public void Invalid_stored_settings_are_configuration_errors()
    {
        Assert.Throws<EndpointConfigurationException>(() => SuccessEvaluator.Evaluate(new ApiSubscription { SuccessStatusCodes = "200,abc" }, 200, null));
        Assert.Throws<EndpointConfigurationException>(() => SuccessEvaluator.Evaluate(new ApiSubscription { SuccessConditionJson = """{"path":"a","op":"like","value":1}""" }, 200, "{}"));
    }
}
