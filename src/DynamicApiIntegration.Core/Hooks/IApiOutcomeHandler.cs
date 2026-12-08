namespace DynamicApiIntegration.Core.Hooks;

/// <summary>
/// Reacts to execution outcomes. Implement either callback or both; the other does nothing. Register handlers with
/// <see cref="OutcomeHandlerServiceCollectionExtensions.AddApiOutcomeHandler{THandler}"/> under a key.
/// </summary>
public interface IApiOutcomeHandler
{
    /// <summary>Called after a successful execution.</summary>
    /// <param name="context">The outcome.</param>
    /// <param name="cancellationToken">Cancelled when the handler timeout passes.</param>
    ValueTask OnSuccessAsync(ApiSuccessContext context, CancellationToken cancellationToken) => ValueTask.CompletedTask;

    /// <summary>Called after a failed execution.</summary>
    /// <param name="context">The outcome.</param>
    /// <param name="cancellationToken">Cancelled when the handler timeout passes.</param>
    ValueTask OnFailureAsync(ApiFailureContext context, CancellationToken cancellationToken) => ValueTask.CompletedTask;
}
