using System.Text.Json;
using DynamicApiIntegration.Core.Conditions;
using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Validation;

namespace DynamicApiIntegration.Core.Execution;

/// <summary>The outcome of the success check.</summary>
/// <param name="IsSuccess">Whether the response counts as a success.</param>
/// <param name="FailureReason">Why it does not, or null.</param>
public sealed record SuccessEvaluation(bool IsSuccess, string? FailureReason);

/// <summary>
/// Decides whether a response is a success: the status code must be in the subscription's success codes (default any
/// 2xx), and the optional JSON success condition must hold for the response body.
/// </summary>
public static class SuccessEvaluator
{
    /// <summary>Evaluates a response.</summary>
    /// <param name="subscription">The subscription.</param>
    /// <param name="statusCode">The response status code.</param>
    /// <param name="body">The (bounded) response body.</param>
    /// <exception cref="EndpointConfigurationException">The stored success codes or condition are invalid.</exception>
    public static SuccessEvaluation Evaluate(ApiSubscription subscription, int statusCode, string? body)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        if (string.IsNullOrWhiteSpace(subscription.SuccessStatusCodes))
        {
            if (statusCode is < 200 or > 299)
            {
                return new SuccessEvaluation(false, $"The API returned status {statusCode}.");
            }
        }
        else
        {
            if (!StatusCodeList.TryParse(subscription.SuccessStatusCodes, out var codes, out var invalid))
            {
                throw new EndpointConfigurationException($"The success status code '{invalid}' is invalid.");
            }

            if (!codes.Contains(statusCode))
            {
                return new SuccessEvaluation(false, $"The API returned status {statusCode}, which is not a configured success code.");
            }
        }

        if (string.IsNullOrWhiteSpace(subscription.SuccessConditionJson))
        {
            return new SuccessEvaluation(true, null);
        }

        JsonCondition condition;
        try
        {
            condition = JsonCondition.Parse(subscription.SuccessConditionJson);
        }
        catch (InvalidConditionException ex)
        {
            throw new EndpointConfigurationException($"The success condition is invalid: {ex.Message}");
        }

        try
        {
            using var document = JsonDocument.Parse(body ?? string.Empty);
            return condition.Evaluate(document.RootElement)
                ? new SuccessEvaluation(true, null)
                : new SuccessEvaluation(false, "The response did not meet the success condition.");
        }
        catch (JsonException)
        {
            return new SuccessEvaluation(false, "The response body is not JSON, so the success condition cannot hold.");
        }
    }
}
