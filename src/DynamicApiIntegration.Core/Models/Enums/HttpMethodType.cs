namespace DynamicApiIntegration.Core.Models;

/// <summary>The HTTP method a subscription uses.</summary>
public enum HttpMethodType
{
    /// <summary>GET.</summary>
    Get = 0,

    /// <summary>POST. Not retried unless retries and an idempotency key are both configured.</summary>
    Post = 1,

    /// <summary>PUT.</summary>
    Put = 2,

    /// <summary>PATCH. Not retried unless retries and an idempotency key are both configured.</summary>
    Patch = 3,

    /// <summary>DELETE.</summary>
    Delete = 4,
}
