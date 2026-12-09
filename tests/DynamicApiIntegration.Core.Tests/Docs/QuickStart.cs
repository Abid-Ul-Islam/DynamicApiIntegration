// The code between the quickstart markers is the README's quick start, verbatim (QuickStartTests checks this).
// <quickstart>
using DynamicApiIntegration.Core.Abstractions;
using DynamicApiIntegration.Core.DependencyInjection;
using DynamicApiIntegration.Core.Hooks;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Triggers;
using Microsoft.Extensions.DependencyInjection;

namespace MyApp;

public static class IntegrationSetup
{
    public static IServiceCollection AddPartnerIntegrations(this IServiceCollection services)
    {
        services
            .AddDynamicApiIntegration(options =>
            {
                // Start in Shadow: requests are fully built and logged, but nothing is sent.
                options.Execution.MaxAllowedExecutionMode = ExecutionMode.Shadow;
            })
            .UseStore<MyIntegrationStore>()                          // your store, or the EF Core package
            .AddOutcomeHandler<CreateOrderOutcomeHandler>("CreateOrder");
        return services;
    }
}

public sealed class OrderService(IApiExecutionEngine engine, IApiEventDispatcher events)
{
    // Run one subscription directly...
    public Task<ExecutionResult> SendOrderAsync(int orderId, CancellationToken cancellationToken) =>
        engine.ExecuteAsync(
            new ExecutionRequest
            {
                EndpointName = "Partner",
                SubscriptionName = "CreateOrder",
                Tokens = new Dictionary<string, object?> { ["OrderId"] = orderId },
            },
            cancellationToken);

    // ...or publish an event and let the stored triggers decide what to call.
    public Task<TriggerDispatchResult> OrderCreatedAsync(string orderJson, CancellationToken cancellationToken) =>
        events.PublishAsync(new EventPublishRequest { EventName = "Order.Created", Payload = orderJson }, cancellationToken);
}

public sealed class CreateOrderOutcomeHandler : IApiOutcomeHandler
{
    public ValueTask OnFailureAsync(ApiFailureContext context, CancellationToken cancellationToken)
    {
        // Alert, compensate or schedule a retry. Exceptions here never change the execution result.
        return ValueTask.CompletedTask;
    }
}
// </quickstart>
