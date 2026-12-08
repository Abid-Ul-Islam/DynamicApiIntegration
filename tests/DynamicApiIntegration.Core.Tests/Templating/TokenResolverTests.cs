using DynamicApiIntegration.Core.Abstractions;
using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Templating;

namespace DynamicApiIntegration.Core.Tests.Templating;

public class TokenResolverTests
{
    private sealed class RecordingResolver(params ResolvedToken[] tokens) : ITokenResolver
    {
        public List<TokenEvaluationContext> Calls { get; } = [];

        public Task<IReadOnlyCollection<ResolvedToken>> ResolveAsync(TokenEvaluationContext context, CancellationToken cancellationToken)
        {
            Calls.Add(context);
            return Task.FromResult<IReadOnlyCollection<ResolvedToken>>(tokens);
        }
    }

    private sealed class ThrowingResolver(Exception exception) : ITokenResolver
    {
        public Task<IReadOnlyCollection<ResolvedToken>> ResolveAsync(TokenEvaluationContext context, CancellationToken cancellationToken) =>
            throw exception;
    }

    private static TokenEvaluationContext Requesting(params string[] names) => new() { RequestedTokens = names };

    private static object? Value(TokenSet set, string name) => set.TryGet(name, out var v) ? v.Value : throw new KeyNotFoundException(name);

    [Fact]
    public async Task Caller_value_wins_over_resolver()
    {
        var resolver = new RecordingResolver(new ResolvedToken("TenantId", "a"));
        var composite = new CompositeTokenResolver([resolver]);

        var tokens = await composite.ResolveAsync(Requesting("TenantId"), new Dictionary<string, object?> { ["TenantId"] = "b" }, null, null, default);

        Assert.Equal("b", new TokenTemplateEngine().Render("{{TenantId}}", TemplateContext.Raw, tokens).Text);
        Assert.Empty(resolver.Calls); // nothing was missing, so the resolver was not called
    }

    [Fact]
    public async Task Precedence_is_resolver_then_mapping_then_caller()
    {
        var resolver = new RecordingResolver(new ResolvedToken("A", "resolver"), new ResolvedToken("B", "resolver"), new ResolvedToken("C", "resolver"));
        var composite = new CompositeTokenResolver([resolver]);

        var tokens = await composite.ResolveAsync(
            Requesting("A", "B", "C"),
            callerTokens: new Dictionary<string, object?> { ["A"] = "caller" },
            callerSensitiveTokens: null,
            mappedTokens: new Dictionary<string, object?> { ["A"] = "mapped", ["B"] = "mapped" },
            default);

        Assert.Equal("caller", Value(tokens, "A"));
        Assert.Equal("mapped", Value(tokens, "B"));
        Assert.Equal("resolver", Value(tokens, "C"));
    }

    [Fact]
    public async Task Later_resolver_overrides_earlier_resolver()
    {
        var composite = new CompositeTokenResolver([new RecordingResolver(new ResolvedToken("X", 1)), new RecordingResolver(new ResolvedToken("X", 2))]);
        var tokens = await composite.ResolveAsync(Requesting("X"), null, null, null, default);
        Assert.Equal(2, Value(tokens, "X"));
    }

    [Fact]
    public async Task Resolvers_receive_only_missing_names_and_the_context()
    {
        var resolver = new RecordingResolver();
        var composite = new CompositeTokenResolver([resolver]);
        var context = new TokenEvaluationContext { TenantId = "acme", Mode = ExecutionMode.Shadow, RequestedTokens = ["A", "B", "b"] };

        await composite.ResolveAsync(context, new Dictionary<string, object?> { ["A"] = 1 }, null, null, default);

        var call = Assert.Single(resolver.Calls);
        Assert.Equal(["B"], call.RequestedTokens);
        Assert.Equal("acme", call.TenantId);
        Assert.Equal(ExecutionMode.Shadow, call.Mode);
    }

    [Fact]
    public async Task Sensitivity_from_any_source_is_kept()
    {
        var resolver = new RecordingResolver(new ResolvedToken("Key", "r", IsSensitive: true));
        var composite = new CompositeTokenResolver([resolver]);

        var tokens = await composite.ResolveAsync(
            Requesting("Key", "Pin"),
            new Dictionary<string, object?> { ["Pin"] = "1234" },
            ["pin"],
            null,
            default);

        Assert.True(tokens.TryGet("Key", out var key) && key.IsSensitive);
        Assert.True(tokens.TryGet("Pin", out var pin) && pin.IsSensitive);

        var set = new TokenSet();
        set.Set("T", "low", isSensitive: true, TokenSource.Resolver);
        set.Set("T", "high", isSensitive: false, TokenSource.Caller);
        Assert.True(set.TryGet("T", out var t) && t.IsSensitive && (string?)t.Value == "high");
    }

    [Fact]
    public async Task Resolver_failure_is_a_token_resolution_error()
    {
        var composite = new CompositeTokenResolver([new ThrowingResolver(new InvalidOperationException("vault down"))]);

        var ex = await Assert.ThrowsAsync<TokenResolutionException>(() => composite.ResolveAsync(Requesting("X"), null, null, null, default));
        Assert.Equal(ErrorCategory.TokenResolution, ex.Category);
        Assert.IsType<InvalidOperationException>(ex.InnerException);
    }

    [Fact]
    public async Task Caller_cancellation_propagates()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var composite = new CompositeTokenResolver([new ThrowingResolver(new OperationCanceledException(cts.Token))]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => composite.ResolveAsync(Requesting("X"), null, null, null, cts.Token));
    }

    [Fact]
    public async Task Dictionary_resolver_supplies_requested_values_and_sensitivity()
    {
        var resolver = new DictionaryTokenResolver(
            new Dictionary<string, object?> { ["Region"] = "eu", ["ApiSecret"] = "s", ["Unused"] = 1 },
            sensitiveTokens: ["ApiSecret"]);

        var resolved = await resolver.ResolveAsync(Requesting("region", "ApiSecret"), default);

        Assert.Equal(2, resolved.Count);
        Assert.Contains(resolved, t => t.Name == "region" && (string?)t.Value == "eu" && !t.IsSensitive);
        Assert.Contains(resolved, t => t.Name == "ApiSecret" && t.IsSensitive);
    }
}
