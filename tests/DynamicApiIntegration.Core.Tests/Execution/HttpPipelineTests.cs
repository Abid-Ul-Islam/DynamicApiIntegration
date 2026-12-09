using System.Net;
using System.Text;
using DynamicApiIntegration.Core.Execution;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Templating;
using Microsoft.Extensions.Logging.Abstractions;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace DynamicApiIntegration.Core.Tests.Execution;

public sealed class HttpPipelineTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private readonly WireMockServer _server = WireMockServer.Start();
    private readonly List<HttpClient> _clients = [];

    public void Dispose()
    {
        _server.Stop();
        _server.Dispose();
        foreach (var client in _clients)
        {
            client.Dispose();
        }
    }

    private int Port => _server.Ports[0];

    private (HttpClient Client, HttpAttemptSender Sender) Create(Action<OutboundSafetyOptions>? configure = null, bool allowLoopback = true)
    {
        var options = new OutboundSafetyOptions { AllowInsecureHttp = true };
        if (allowLoopback)
        {
            options.AllowedInternalRanges.Add("127.0.0.0/8");
            options.AllowedInternalRanges.Add("::1/128");
        }

        configure?.Invoke(options);
        var policy = new OutboundRequestPolicy(options);
        var client = new HttpClient(OutboundHttpHandlerFactory.Create(policy));
        _clients.Add(client);
        return (client, new HttpAttemptSender(policy));
    }

    private static HeaderBuildResult Headers(params (string Name, string Value)[] headers) =>
        new(headers.Select(h => new BuiltHeader(h.Name, h.Value, h.Value)).ToList(), NullLogger.Instance);

    private OutboundRequest Get(string path, string host = "localhost") =>
        OutboundRequest.Create(HttpMethodType.Get, new Uri($"http://{host}:{Port}{path}"), null, "application/json", Headers());

    private static Func<string, CancellationToken, Task<IPAddress[]>> Resolve(string host, string address) =>
        (name, _) => Task.FromResult(name == host ? [IPAddress.Parse(address)] : Array.Empty<IPAddress>());

    [Fact]
    public async Task Metadata_endpoint_blocked_at_connect_time()
    {
        var (client, sender) = Create(o => o.ResolveHost = Resolve("metadata.test", "169.254.169.254"), allowLoopback: false);

        var outcome = await sender.SendAsync(client, Get("/latest/meta-data", "metadata.test"), Timeout, default);

        Assert.Equal(ErrorCategory.Configuration, outcome.ErrorCategory);
        Assert.Null(outcome.StatusCode);
        Assert.Contains("169.254.169.254", outcome.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Public_name_resolving_to_loopback_is_refused_and_nothing_is_sent()
    {
        _server.Given(Request.Create().UsingAnyMethod()).RespondWith(Response.Create().WithStatusCode(200));
        var (client, sender) = Create(o => o.ResolveHost = Resolve("rebind.test", "127.0.0.1"), allowLoopback: false);

        var outcome = await sender.SendAsync(client, Get("/x", "rebind.test"), Timeout, default);

        Assert.Equal(ErrorCategory.Configuration, outcome.ErrorCategory);
        Assert.Empty(_server.LogEntries);
    }

    [Fact]
    public async Task Allowed_internal_range_proceeds()
    {
        _server.Given(Request.Create().WithPath("/ok").UsingGet()).RespondWith(Response.Create().WithStatusCode(200).WithBody("fine"));
        var (client, sender) = Create(o =>
        {
            o.ResolveHost = Resolve("partner.test", "127.0.0.1");
        });

        var outcome = await sender.SendAsync(client, Get("/ok", "partner.test"), Timeout, default);

        Assert.Null(outcome.ErrorCategory);
        Assert.Equal(200, outcome.StatusCode);
        Assert.Equal("fine", outcome.Body);
    }

    [Fact]
    public async Task Cross_host_redirect_is_not_followed()
    {
        _server.Given(Request.Create().WithPath("/r")).RespondWith(Response.Create().WithStatusCode(302).WithHeader("Location", "https://other.com/x"));
        var (client, sender) = Create();

        var outcome = await sender.SendAsync(client, Get("/r"), Timeout, default);

        Assert.Equal(302, outcome.StatusCode);
        Assert.Equal(["https://other.com/x"], outcome.ResponseHeaders["Location"]);
        Assert.Single(_server.LogEntries);
    }

    [Fact]
    public async Task Same_host_redirect_is_not_followed_either()
    {
        _server.Given(Request.Create().WithPath("/r")).RespondWith(Response.Create().WithStatusCode(301).WithHeader("Location", "/target"));
        _server.Given(Request.Create().WithPath("/target")).RespondWith(Response.Create().WithStatusCode(200));
        var (client, sender) = Create();

        Assert.Equal(301, (await sender.SendAsync(client, Get("/r"), Timeout, default)).StatusCode);
        Assert.Single(_server.LogEntries);
    }

    [Fact]
    public async Task Slow_server_times_out()
    {
        _server.Given(Request.Create().WithPath("/slow")).RespondWith(Response.Create().WithStatusCode(200).WithDelay(TimeSpan.FromSeconds(3)));
        var (client, sender) = Create();

        var outcome = await sender.SendAsync(client, Get("/slow"), TimeSpan.FromMilliseconds(200), default);

        Assert.Equal(ErrorCategory.Timeout, outcome.ErrorCategory);
    }

    [Fact]
    public async Task Caller_cancellation_is_thrown_not_reported_as_timeout()
    {
        _server.Given(Request.Create().WithPath("/slow")).RespondWith(Response.Create().WithStatusCode(200).WithDelay(TimeSpan.FromSeconds(3)));
        var (client, sender) = Create();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sender.SendAsync(client, Get("/slow"), Timeout, cts.Token));
    }

    [Fact]
    public async Task Connection_failure_is_an_http_error()
    {
        var (client, sender) = Create();
        var closedPort = Port;
        _server.Stop();

        var outcome = await sender.SendAsync(client, OutboundRequest.Create(HttpMethodType.Get, new Uri($"http://127.0.0.1:{closedPort}/"), null, "application/json", Headers()), Timeout, default);

        Assert.Equal(ErrorCategory.HttpError, outcome.ErrorCategory);
    }

    [Fact]
    public async Task Https_required_before_anything_is_sent()
    {
        var (client, sender) = Create(o => o.AllowInsecureHttp = false);
        await Assert.ThrowsAsync<Exceptions.EndpointConfigurationException>(() => sender.SendAsync(client, Get("/x"), Timeout, default));
        Assert.Empty(_server.LogEntries);
    }

    [Fact]
    public async Task Post_with_empty_payload_sends_no_body()
    {
        _server.Given(Request.Create().UsingPost()).RespondWith(Response.Create().WithStatusCode(204));
        var (client, sender) = Create();
        var request = OutboundRequest.Create(HttpMethodType.Post, new Uri($"http://localhost:{Port}/orders"), "", "application/json", Headers());

        var outcome = await sender.SendAsync(client, request, Timeout, default);

        Assert.Equal(204, outcome.StatusCode);
        var logged = Assert.Single(_server.LogEntries).RequestMessage!;
        Assert.True(string.IsNullOrEmpty(logged.Body));
        Assert.False(logged.Headers!.ContainsKey("Content-Type"));
    }

    [Fact]
    public async Task Retry_rebuilds_a_complete_request()
    {
        _server.Given(Request.Create().UsingPost()).RespondWith(Response.Create().WithStatusCode(500));
        var (client, sender) = Create();
        var request = OutboundRequest.Create(
            HttpMethodType.Post,
            new Uri($"http://localhost:{Port}/orders"),
            "{\"id\":1}",
            "application/json",
            Headers(("X-Trace", "t1"), ("Content-Type", "application/vnd.partner+json")));

        using (var first = request.CreateMessage())
        using (var second = request.CreateMessage())
        {
            Assert.NotSame(first, second);
            Assert.NotSame(first.Content, second.Content);
        }

        await sender.SendAsync(client, request, Timeout, default);
        await sender.SendAsync(client, request, Timeout, default);

        Assert.Equal(2, _server.LogEntries.Count());
        foreach (var entry in _server.LogEntries.Select(e => e.RequestMessage!))
        {
            Assert.Equal("{\"id\":1}", entry.Body);
            Assert.Equal("t1", entry.Headers!["X-Trace"].Single());
            Assert.StartsWith("application/vnd.partner+json", entry.Headers["Content-Type"].Single(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Json_body_gets_utf8_charset()
    {
        _server.Given(Request.Create().UsingPut()).RespondWith(Response.Create().WithStatusCode(200));
        var (client, sender) = Create();
        var request = OutboundRequest.Create(HttpMethodType.Put, new Uri($"http://localhost:{Port}/x"), "{\"name\":\"jürgen\"}", "application/json", Headers());

        await sender.SendAsync(client, request, Timeout, default);

        var logged = Assert.Single(_server.LogEntries).RequestMessage!;
        Assert.Equal("application/json; charset=utf-8", logged.Headers!["Content-Type"].Single());
        Assert.Equal("{\"name\":\"jürgen\"}", logged.Body);
    }

    [Fact]
    public async Task Sensitive_response_headers_are_redacted()
    {
        _server.Given(Request.Create()).RespondWith(Response.Create().WithStatusCode(200).WithHeader("Set-Cookie", "sid=abc").WithHeader("X-Request-Id", "r1"));
        var (client, sender) = Create();

        var outcome = await sender.SendAsync(client, Get("/x"), Timeout, default);

        Assert.Equal([Redaction.Marker], outcome.ResponseHeaders["Set-Cookie"]);
        Assert.Equal(["r1"], outcome.ResponseHeaders["X-Request-Id"]);
    }

    [Fact]
    public async Task Oversized_response_body_is_truncated()
    {
        _server.Given(Request.Create()).RespondWith(Response.Create().WithStatusCode(200).WithBody(new string('a', 5000)));
        var (client, sender) = Create(o => o.MaxResponseBytes = 1000);

        var outcome = await sender.SendAsync(client, Get("/x"), Timeout, default);

        Assert.True(outcome.IsBodyTruncated);
        Assert.Equal(1000, outcome.Body!.Length);
    }

    [Fact]
    public async Task Huge_streamed_response_keeps_memory_bounded()
    {
        var stream = new EndlessStream(500L * 1024 * 1024);
        var policy = new OutboundRequestPolicy(new OutboundSafetyOptions());
        using var client = new HttpClient(new StreamingHandler(stream));
        var request = OutboundRequest.Create(HttpMethodType.Get, new Uri("https://api.x.test/export"), null, "application/json", Headers());

        var outcome = await new HttpAttemptSender(policy).SendAsync(client, request, Timeout, default);

        Assert.True(outcome.IsBodyTruncated);
        Assert.Equal(1024 * 1024, outcome.Body!.Length);
        Assert.InRange(stream.BytesServed, 1024 * 1024, (1024 * 1024) + (256 * 1024));
    }

    [Fact]
    public async Task Truncation_never_splits_a_multibyte_character()
    {
        using var content = new ByteArrayContent(Encoding.UTF8.GetBytes("ééé"));
        var body = await BoundedResponseReader.ReadAsync(content, 3, default);
        Assert.True(body.IsTruncated);
        Assert.Equal("é", body.Text);

        using var exact = new ByteArrayContent(Encoding.UTF8.GetBytes("éé"));
        Assert.Equal(new BoundedBody("éé", false), await BoundedResponseReader.ReadAsync(exact, 4, default));
    }

    [Fact]
    public void Get_with_body_is_refused_unless_allowed()
    {
        var uri = new Uri("https://api.x.test/");
        Assert.Throws<Exceptions.EndpointConfigurationException>(() => OutboundRequest.Create(HttpMethodType.Get, uri, "{}", "application/json", Headers()));
        Assert.NotNull(OutboundRequest.Create(HttpMethodType.Get, uri, "{}", "application/json", Headers(), allowBodyForGetAndDelete: true).Body);
        Assert.Throws<Exceptions.EndpointConfigurationException>(() => OutboundRequest.Create(HttpMethodType.Post, uri, "{}", "not a type", Headers()));
    }

    private sealed class StreamingHandler(Stream stream) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) });
    }

    private sealed class EndlessStream(long length) : Stream
    {
        public long BytesServed { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position { get => BytesServed; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = (int)Math.Min(count, length - BytesServed);
            buffer.AsSpan(offset, n).Fill((byte)'x');
            BytesServed += n;
            return n;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Cookies_are_not_stored_or_replayed()
    {
        _server.Given(Request.Create()).RespondWith(Response.Create().WithStatusCode(200).WithHeader("Set-Cookie", "sid=abc; Path=/"));
        var (client, sender) = Create();

        await sender.SendAsync(client, Get("/first"), Timeout, default);
        await sender.SendAsync(client, Get("/second"), Timeout, default);

        var second = _server.LogEntries.Single(e => e.RequestMessage!.Path == "/second").RequestMessage!;
        Assert.False(second.Headers!.ContainsKey("Cookie"));
    }

    [Fact]
    public async Task Untrusted_certificate_fails_as_an_http_error()
    {
        using var tls = WireMockServer.Start(new WireMock.Settings.WireMockServerSettings { UseSSL = true });
        tls.Given(Request.Create().UsingGet()).RespondWith(Response.Create().WithStatusCode(200));
        var (client, sender) = Create(o => o.ResolveHost = Resolve("partner.test", "127.0.0.1"));

        var outcome = await sender.SendAsync(client, OutboundRequest.Create(HttpMethodType.Get, new Uri($"https://partner.test:{tls.Ports[0]}/"), null, "application/json", Headers()), Timeout, default);

        Assert.Equal(ErrorCategory.HttpError, outcome.ErrorCategory);
        Assert.Null(outcome.StatusCode);
        Assert.Empty(tls.LogEntries);
    }
}
