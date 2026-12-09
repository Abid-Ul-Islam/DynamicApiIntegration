using System.Collections.Concurrent;
using DynamicApiIntegration.Core.Hooks;

namespace DemoSite;

/// <summary>Records what outcome handlers were told, for the page.</summary>
public sealed class ActivityFeed
{
    private readonly ConcurrentQueue<HandlerEvent> _events = new();

    public IReadOnlyList<HandlerEvent> Events => _events.Reverse().Take(30).ToList();

    public void Add(HandlerEvent item) => _events.Enqueue(item);

    public void Clear() => _events.Clear();
}

public sealed record HandlerEvent(DateTime AtUtc, string Outcome, string Subscription, string? Event, int? Status, string? Error, string CorrelationId);

/// <summary>An outcome handler, registered under the key the seeded subscriptions name.</summary>
public sealed class DemoOutcomeHandler(ActivityFeed feed) : IApiOutcomeHandler
{
    public ValueTask OnSuccessAsync(ApiSuccessContext context, CancellationToken cancellationToken)
    {
        feed.Add(new HandlerEvent(DateTime.UtcNow, "success", context.Subscription.Name, context.EventName, context.StatusCode, null, context.CorrelationId));
        return ValueTask.CompletedTask;
    }

    public ValueTask OnFailureAsync(ApiFailureContext context, CancellationToken cancellationToken)
    {
        feed.Add(new HandlerEvent(DateTime.UtcNow, "failure", context.Subscription.Name, context.EventName, context.StatusCode, $"{context.ErrorCategory}: {context.ErrorMessage}", context.CorrelationId));
        return ValueTask.CompletedTask;
    }
}
