using DynamicApiIntegration.Core.Logging;
using DynamicApiIntegration.Core.Templating;

namespace DynamicApiIntegration.Core.Tests.Engine;

public class LogSanitizerTests
{
    private readonly DefaultLogSanitizer _sanitizer = new();

    [Fact]
    public void Query_api_key_redacted() =>
        Assert.Equal("https://x.test/a?page=2&api_key=[REDACTED]", _sanitizer.SanitizeUrl("https://x.test/a?page=2&api_key=abc", ["api_key"]));

    [Fact]
    public void Sensitive_field_names_in_query_redacted_by_default() =>
        Assert.Equal("https://x.test/?Token=[REDACTED]&q=1", _sanitizer.SanitizeUrl("https://x.test/?Token=abc&q=1"));

    [Fact]
    public void Nested_json_redaction()
    {
        Assert.Equal("""{"card":{"cardNumber":"[REDACTED]"}}""", _sanitizer.SanitizeBody("""{"card":{"cardNumber":"4111"}}""", "application/json", false));
        Assert.Equal("""[{"user":{"PASSWORD":"[REDACTED]","name":"jürgen"}}]""", _sanitizer.SanitizeBody("""[{"user":{"PASSWORD":{"x":1},"name":"jürgen"}}]""", "application/vnd.x+json; charset=utf-8", false));
    }

    [Fact]
    public void Field_names_containing_a_sensitive_fragment_redacted()
    {
        Assert.Equal(
            """{"access_token":"[REDACTED]","refresh-token":"[REDACTED]","api_key":"[REDACTED]","client_secret":"[REDACTED]","private_key":"[REDACTED]","expires_in":3600}""",
            _sanitizer.SanitizeBody("""{"access_token":"a","refresh-token":"r","api_key":"k","client_secret":"s","private_key":"p","expires_in":3600}""", "application/json", false));
        Assert.Equal("grant=x&client_secret=[REDACTED]", _sanitizer.SanitizeBody("grant=x&client_secret=s", "application/x-www-form-urlencoded", false));
        Assert.Equal("https://x.test/cb?access_token=[REDACTED]&state=1", _sanitizer.SanitizeUrl("https://x.test/cb?access_token=abc&state=1"));
    }

    [Fact]
    public void Form_redaction() =>
        Assert.Equal("user=a&password=[REDACTED]&cvv=[REDACTED]", _sanitizer.SanitizeBody("user=a&password=p%40ss&cvv=123", "application/x-www-form-urlencoded", false));

    [Fact]
    public void Xml_body_not_logged_by_default()
    {
        Assert.Equal("[body not logged: 19 bytes, content type 'application/xml']", _sanitizer.SanitizeBody("<a><ssn>1</ssn></a>", "application/xml", false));
        Assert.Equal("<a><ssn>1</ssn></a>", _sanitizer.SanitizeBody("<a><ssn>1</ssn></a>", "application/xml", true));
        Assert.StartsWith("[body not logged", _sanitizer.SanitizeBody("{broken", "application/json", false), StringComparison.Ordinal);
    }

    [Fact]
    public void Large_body_truncated_with_indicator()
    {
        var body = _sanitizer.SanitizeBody(new string('a', 200 * 1024), "text/plain", true)!;
        Assert.Equal((64 * 1024) + DefaultLogSanitizer.TruncationMarker.Length, body.Length);
        Assert.EndsWith(DefaultLogSanitizer.TruncationMarker, body, StringComparison.Ordinal);
        Assert.Equal("é" + DefaultLogSanitizer.TruncationMarker, DefaultLogSanitizer.Truncate("éé", 3));
    }

    [Fact]
    public void Headers_redacted_by_name_and_fragment_and_bounded()
    {
        var json = _sanitizer.SanitizeHeaders([new("Authorization", "Bearer x"), new("X-Refresh-Token", "t"), new("X-Tag", "a"), new("X-Tag", "b")]);
        Assert.Equal("""{"Authorization":["[REDACTED]"],"X-Refresh-Token":["[REDACTED]"],"X-Tag":["a","b"]}""", json);

        var small = new DefaultLogSanitizer(new LogSanitizerOptions { MaxLoggedBytes = 40 });
        Assert.Contains("X-Log-Truncated", small.SanitizeHeaders(Enumerable.Range(0, 10).Select(i => new KeyValuePair<string, string>("X-H" + i, "value"))), StringComparison.Ordinal);
    }

    [Fact]
    public void Exception_message_with_url_has_key_redacted()
    {
        var message = "Connection failed for https://api.x.test/v1/items?page=2&api_key=s3cr3t-key (Bearer tok-123)";
        var sanitized = _sanitizer.SanitizeText(message, ["tok-123"], ["api_key"]);
        Assert.Equal("Connection failed for https://api.x.test/v1/items?page=2&api_key=[REDACTED] (Bearer [REDACTED])", sanitized);
        Assert.Equal("key [REDACTED] here", _sanitizer.SanitizeText("key a%26b here", ["a&b"]));
        Assert.Contains(Redaction.Marker, _sanitizer.SanitizeText("x=1&secret=abc", null), StringComparison.Ordinal);
    }
}
