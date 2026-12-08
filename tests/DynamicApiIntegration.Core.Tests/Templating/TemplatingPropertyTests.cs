using System.Text;
using System.Text.Json;
using DynamicApiIntegration.Core.Templating;

namespace DynamicApiIntegration.Core.Tests.Templating;

/// <summary>Randomized checks that escaping holds for arbitrary values (fixed seeds, so failures reproduce).</summary>
public class TemplatingPropertyTests
{
    private const int Iterations = 3000;
    private static readonly string Alphabet = "aZ09 \"\\/'{}[]:,.?#&=%@+-_~<>\r\n\t\0\u0001\u007f\u2028\u00fc\u00e9\u6f22\U0001F600";
    private readonly TokenTemplateEngine _engine = new();

    private static string RandomString(Random random)
    {
        var length = random.Next(0, 24);
        var builder = new StringBuilder();
        for (var i = 0; i < length; i++)
        {
            builder.Append(random.Next(20) == 0
                ? (char)random.Next(0xD800, 0xE000) // lone surrogates too
                : Alphabet[random.Next(Alphabet.Length)]);
        }

        return builder.ToString();
    }

    private static object? RandomValue(Random random) => random.Next(8) switch
    {
        0 => null,
        1 => random.Next(int.MinValue, int.MaxValue),
        2 => random.NextDouble() * 1e6,
        3 => random.Next(2) == 0,
        4 => new Dictionary<string, object?> { [RandomString(random)] = RandomString(random) },
        5 => new List<object?> { RandomString(random), random.Next() },
        _ => RandomString(random),
    };

    [Fact]
    public void Rendered_json_always_parses_and_strings_round_trip()
    {
        var random = new Random(1234);
        const string template = """{"s":"{{S}}","pre":"<{{S}}>","v":{{V}},"arr":[{{V}},"{{S}}"],"nested":{"x":{{S}}}}""";
        for (var i = 0; i < Iterations; i++)
        {
            var s = RandomString(random);
            var v = RandomValue(random);
            var tokens = TokenSet.From([new("S", s), new("V", v)]);

            var result = _engine.Render(template, TemplateContext.Json, tokens);

            using var doc = JsonDocument.Parse(result.Text);
            var expected = JsonSerializer.Deserialize<string>(JsonSerializer.Serialize(s)); // lone surrogates become U+FFFD
            Assert.Equal(expected, doc.RootElement.GetProperty("s").GetString());
            Assert.Equal("<" + expected + ">", doc.RootElement.GetProperty("pre").GetString());
            Assert.Equal(expected, doc.RootElement.GetProperty("nested").GetProperty("x").GetString());
            Assert.Equal(5, doc.RootElement.EnumerateObject().Count());
        }
    }

    [Fact]
    public void Rendered_path_never_changes_host_or_segment_count()
    {
        var random = new Random(5678);
        var baseUri = new Uri("https://api.example.com/v1/");
        for (var i = 0; i < Iterations; i++)
        {
            var value = RandomString(random);
            string path;
            try
            {
                path = _engine.Render("orders/{{V}}/items", TemplateContext.Path, TokenSet.From([new("V", value)])).Text;
            }
            catch (Exceptions.TokenResolutionException)
            {
                Assert.True(value is "." or "..", $"Unexpected rejection of '{value}'.");
                continue;
            }

            var uri = new Uri(baseUri, path);
            Assert.Equal("api.example.com", uri.Host);
            Assert.Equal(["/", "v1/", "orders/", null, "items"], uri.Segments.Select((seg, idx) => idx == 3 ? null : seg));
            Assert.Equal(Uri.EscapeDataString(value) + "/", uri.Segments[3]);
            Assert.Equal(string.Empty, uri.Query);
            Assert.Equal(string.Empty, uri.Fragment);
        }
    }

    [Fact]
    public void Rendered_query_value_is_always_a_single_parameter()
    {
        var random = new Random(91011);
        for (var i = 0; i < Iterations; i++)
        {
            var value = RandomString(random);
            var query = _engine.Render("a={{V}}&b=1", TemplateContext.Query, TokenSet.From([new("V", value)])).Text;

            var parts = query.Split('&');
            Assert.Equal(2, parts.Length);
            Assert.Equal("b=1", parts[1]);
            Assert.DoesNotContain('#', query);
            Assert.Equal(1, parts[0].Count(c => c == '='));
        }
    }

    [Fact]
    public void Placeholder_syntax_in_values_is_never_evaluated()
    {
        var random = new Random(1213);
        for (var i = 0; i < Iterations; i++)
        {
            var value = RandomString(random) + "{{Secret}}" + RandomString(random);
            var tokens = TokenSet.From([new("V", value), new("Secret", "TOPSECRET")]);
            var output = _engine.Render("{{V}}", TemplateContext.Raw, tokens).Text;

            Assert.DoesNotContain("TOPSECRET", output, StringComparison.Ordinal);
        }
    }
}
