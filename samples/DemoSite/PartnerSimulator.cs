using System.Collections.Concurrent;

namespace DemoSite;

/// <summary>
/// A fake third-party API served by this same app under <c>/partner</c>. Its behaviour can be switched from the page,
/// so retries, timeouts, dead letters and requeues can be tried without a real partner.
/// </summary>
public sealed class PartnerSimulator
{
    public static readonly string[] Modes = ["ok", "fail-once", "always-503", "always-400", "slow"];

    private readonly ConcurrentQueue<PartnerRequest> _requests = new();
    private readonly ConcurrentDictionary<string, int> _seen = new();
    private int _next;
    private int _received;

    public string Mode { get; set; } = "ok";

    public IReadOnlyList<PartnerRequest> Requests => _requests.Reverse().Take(50).ToList();

    public void Clear()
    {
        _requests.Clear();
        _seen.Clear();
    }

    public async Task<IResult> HandleAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(request.Body);
        var body = await reader.ReadToEndAsync(cancellationToken);
        var path = request.Path.Value ?? "/";
        var attempt = _seen.AddOrUpdate(path, 1, (_, n) => n + 1);

        var status = Mode switch
        {
            "always-503" => 503,
            "always-400" => 400,
            "fail-once" when attempt == 1 => 503,
            _ => request.Method == "POST" ? 201 : 200,
        };

        _requests.Enqueue(new PartnerRequest(
            Interlocked.Increment(ref _received),
            DateTime.UtcNow,
            request.Method,
            path,
            string.Join("\n", request.Headers.Where(h => h.Key is not ("Host" or "Content-Length" or "traceparent")).Select(h => $"{h.Key}: {h.Value}")),
            body,
            Mode == "slow" ? 0 : status));

        if (Mode == "slow")
        {
            await Task.Delay(TimeSpan.FromSeconds(8), cancellationToken); // longer than the subscription's 3 s timeout
        }

        return status >= 400
            ? Results.Json(new { error = status == 400 ? "invalid order" : "try again later" }, statusCode: status)
            : Results.Json(new { partnerReference = $"P-{Interlocked.Increment(ref _next):D5}", accessToken = "partner-issued-secret" }, statusCode: status);
    }
}

public sealed record PartnerRequest(int Id, DateTime AtUtc, string Method, string Path, string Headers, string Body, int Status);
