using System.Net;
using DynamicApiIntegration.Core.Execution;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Resilience;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace DynamicApiIntegration.Core.Tests.Resilience;

internal sealed class ScriptedHandler : HttpMessageHandler
{
    private readonly Func<int, Task<HttpResponseMessage>> _respond;
    private int _calls;

    public ScriptedHandler(Func<int, Task<HttpResponseMessage>> respond) => _respond = respond;

    public ScriptedHandler(params int[] statuses)
        : this(n => Task.FromResult(new HttpResponseMessage((HttpStatusCode)statuses[Math.Min(n, statuses.Length - 1)])))
    {
    }

    public int Calls => Volatile.Read(ref _calls);

    public List<Dictionary<string, string>> RequestHeaders { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (RequestHeaders)
        {
            RequestHeaders.Add(request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase));
        }

        var n = Interlocked.Increment(ref _calls) - 1;
        return _respond(n);
    }
}

internal sealed class ResilienceHarness : IDisposable
{
    public ResilienceHarness(ScriptedHandler handler, ResilienceOptions? options = null)
    {
        Handler = handler;
        Options = options ?? new ResilienceOptions { CircuitBreaker = { Enabled = false } };
        Client = new HttpClient(handler);
        var policy = new OutboundRequestPolicy(new OutboundSafetyOptions());
        Registry = new EndpointResilienceRegistry(Options, Time);
        Executor = new ResilientRequestExecutor(new HttpAttemptSender(policy, Time), Registry, Options, Time)
        {
            Delay = (d, _) =>
            {
                Delays.Add(d);
                Time.Advance(d);
                return Task.CompletedTask;
            },
            NextRandom = () => 0.5,
        };
    }

    public FakeTimeProvider Time { get; } = new(DateTimeOffset.Parse("2026-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture));

    public ScriptedHandler Handler { get; }

    public ResilienceOptions Options { get; }

    public HttpClient Client { get; }

    public EndpointResilienceRegistry Registry { get; }

    public ResilientRequestExecutor Executor { get; }

    public List<TimeSpan> Delays { get; } = [];

    public ApiEndpoint Endpoint { get; } = new() { Id = Guid.NewGuid(), Name = "Partner", BaseUrl = "https://api.x.test/", DefaultTimeoutSeconds = 30 };

    public static OutboundRequest Request(HttpMethodType method = HttpMethodType.Get, HeaderEntry? idempotency = null)
    {
        var headers = idempotency is null
            ? new HeaderBuildResult([], NullLogger.Instance)
            : new HeaderBuildResult([new BuiltHeader(idempotency.Name, idempotency.Value, idempotency.Value)], NullLogger.Instance);
        var body = method is HttpMethodType.Post or HttpMethodType.Put or HttpMethodType.Patch ? "{}" : null;
        return OutboundRequest.Create(method, new Uri("https://api.x.test/orders"), body, "application/json", headers);
    }

    public Task<ResilientOutcome> Run(ApiSubscription subscription, string? tenant = "acme", OutboundRequest? request = null, CancellationToken cancellationToken = default) =>
        Executor.ExecuteAsync(Client, request ?? Request(subscription.HttpMethod), Endpoint, subscription, tenant, cancellationToken);

    public void Dispose() => Client.Dispose();
}
