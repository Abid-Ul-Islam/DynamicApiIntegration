using System.Text.Json;
using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Templating;

namespace DynamicApiIntegration.Core.Tests.Templating;

public class TokenTemplateEngineTests
{
    private readonly TokenTemplateEngine _engine = new();

    private static TokenSet Tokens(params (string Name, object? Value)[] values) =>
        TokenSet.From(values.Select(v => new KeyValuePair<string, object?>(v.Name, v.Value)));

    private string Render(string template, TemplateContext context, params (string Name, object? Value)[] values) =>
        _engine.Render(template, context, Tokens(values)).Text;

    // ----- Placeholder syntax ----------------------------------------------------------------------------

    [Fact]
    public void Nested_path_with_format()
    {
        var order = new Dictionary<string, object?> { ["Total"] = 12.5m };
        Assert.Equal("12.50", Render("{{Order.Total:F2}}", TemplateContext.Raw, ("Order", order)));
    }

    [Fact]
    public void Flat_dotted_token_name_also_resolves()
    {
        Assert.Equal("12.50", Render("{{Order.Total:F2}}", TemplateContext.Raw, ("Order.Total", 12.5)));
    }

    [Fact]
    public void Indexers_and_objects_and_json_elements_resolve()
    {
        var poco = new { Customer = new { Address = new { PostalCode = "1011" } } };
        Assert.Equal("1011", Render("{{Data.Customer.Address.PostalCode}}", TemplateContext.Raw, ("Data", poco)));

        var list = new List<object?> { new Dictionary<string, object?> { ["Sku"] = "A-1" } };
        Assert.Equal("A-1", Render("{{Items[0].Sku}}", TemplateContext.Raw, ("Items", list)));

        using var doc = JsonDocument.Parse("""{"items":[{"sku":"B-2","qty":3}]}""");
        Assert.Equal("B-2 x3", Render("{{Evt.items[0].SKU}} x{{Evt.items[0].qty}}", TemplateContext.Raw, ("Evt", doc.RootElement)));
    }

    [Fact]
    public void Dates_and_numbers_use_the_invariant_culture()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
        try
        {
            var date = new DateTime(2026, 12, 8, 10, 30, 0, DateTimeKind.Utc);
            Assert.Equal("2026-12-08", Render("{{D:yyyy-MM-dd}}", TemplateContext.Raw, ("D", date)));
            Assert.Equal("1234.50", Render("{{A:F2}}", TemplateContext.Raw, ("A", 1234.5m)));
            Assert.Equal("1.5", Render("{{A}}", TemplateContext.Raw, ("A", 1.5)));
            Assert.Equal("2026-12-08T10:30:00.0000000Z", Render("{{D}}", TemplateContext.Raw, ("D", date)));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Json_string_date_can_be_formatted()
    {
        using var doc = JsonDocument.Parse("""{"at":"2026-12-08T10:30:00Z"}""");
        Assert.Equal("2026-12-08", Render("{{E.at:yyyy-MM-dd}}", TemplateContext.Raw, ("E", doc.RootElement)));
    }

    [Fact]
    public void Token_names_are_case_insensitive()
    {
        Assert.Equal("42", Render("{{orderid}}", TemplateContext.Raw, ("OrderId", 42)));
    }

    // ----- Escaping --------------------------------------------------------------------------------------

    [Fact]
    public void Path_traversal_is_neutralized()
    {
        Assert.Equal("/orders/..%2Fadmin%3Fx%3D1", Render("/orders/{{OrderId}}", TemplateContext.Path, ("OrderId", "../admin?x=1")));
    }

    [Theory]
    [InlineData("@evil.com", "%40evil.com")]
    [InlineData("a#frag", "a%23frag")]
    [InlineData("100%", "100%25")]
    [InlineData("a b", "a%20b")]
    [InlineData("x/y", "x%2Fy")]
    [InlineData("ü", "%C3%BC")]
    public void Path_values_are_encoded_as_one_segment(string value, string expected)
    {
        Assert.Equal("/c/" + expected, Render("/c/{{V}}", TemplateContext.Path, ("V", value)));
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    public void Dot_segments_from_values_are_rejected(string value)
    {
        Assert.Throws<TokenResolutionException>(() => Render("/orders/{{V}}/items", TemplateContext.Path, ("V", value)));
    }

    [Fact]
    public void Authority_cannot_be_changed_through_a_path_value()
    {
        var path = Render("{{V}}/x", TemplateContext.Path, ("V", "//evil.com"));
        var uri = new Uri(new Uri("https://api.example.com/"), path.TrimStart('/'));
        Assert.Equal("api.example.com", uri.Host);
    }

    [Fact]
    public void Query_values_cannot_add_parameters()
    {
        Assert.Equal("q=a%26admin%3Dtrue%23x", Render("q={{V}}", TemplateContext.Query, ("V", "a&admin=true#x")));
    }

    [Fact]
    public void Json_quote_is_escaped()
    {
        var payload = Render("""{"name":"{{Name}}"}""", TemplateContext.Json, ("Name", "a\"b"));
        using var doc = JsonDocument.Parse(payload);
        Assert.Equal("a\"b", doc.RootElement.GetProperty("name").GetString());
    }

    [Fact]
    public void Json_bare_values_are_serialized_by_type()
    {
        var payload = Render(
            """{"s":{{S}},"n":{{N}},"b":{{B}},"o":{{O}},"d":{{D}},"f":{{F:F2}},"fs":{{FS:N2}}}""",
            TemplateContext.Json,
            ("S", "x\"y"),
            ("N", 42),
            ("B", true),
            ("O", new Dictionary<string, object?> { ["k"] = 1 }),
            ("D", new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero)),
            ("F", 1.5),
            ("FS", 1234.5));
        using var doc = JsonDocument.Parse(payload);
        var root = doc.RootElement;
        Assert.Equal("x\"y", root.GetProperty("s").GetString());
        Assert.Equal(42, root.GetProperty("n").GetInt32());
        Assert.True(root.GetProperty("b").GetBoolean());
        Assert.Equal(1, root.GetProperty("o").GetProperty("k").GetInt32());
        Assert.Equal(JsonValueKind.String, root.GetProperty("d").ValueKind);
        Assert.Equal(1.50m, root.GetProperty("f").GetDecimal());
        Assert.Equal("1,234.50", root.GetProperty("fs").GetString());
    }

    [Fact]
    public void Placeholders_after_escaped_quotes_in_literals_keep_correct_position()
    {
        var payload = Render("""{"a":"x\"{{V}}","b":{{W}}}""", TemplateContext.Json, ("V", "\""), ("W", 1));
        using var doc = JsonDocument.Parse(payload);
        Assert.Equal("x\"\"", doc.RootElement.GetProperty("a").GetString());
        Assert.Equal(1, doc.RootElement.GetProperty("b").GetInt32());
    }

    [Fact]
    public void Xml_values_are_escaped()
    {
        Assert.Equal("<n>a&lt;/n&gt;&amp;</n>", Render("<n>{{V}}</n>", TemplateContext.Xml, ("V", "a</n>&")));
    }

    [Theory]
    [InlineData("a\r\nX-Injected: 1")]
    [InlineData("a\nb")]
    [InlineData("a\0b")]
    public void Header_values_with_control_characters_are_rejected(string value)
    {
        var ex = Assert.Throws<EndpointConfigurationException>(() => Render("Bearer {{V}}", TemplateContext.Header, ("V", value)));
        Assert.Equal(ErrorCategory.Configuration, ex.Category);
    }

    [Theory]
    [InlineData("application/json", TemplateContext.Json)]
    [InlineData("application/vnd.api+json; charset=utf-8", TemplateContext.Json)]
    [InlineData("application/x-www-form-urlencoded", TemplateContext.Query)]
    [InlineData("text/xml", TemplateContext.Xml)]
    [InlineData("application/soap+xml", TemplateContext.Xml)]
    [InlineData("text/plain", TemplateContext.Raw)]
    [InlineData(null, TemplateContext.Raw)]
    public void Body_context_follows_content_type(string? contentType, TemplateContext expected)
    {
        Assert.Equal(expected, TemplateContexts.ForContentType(contentType));
    }

    // ----- Single pass -----------------------------------------------------------------------------------

    [Theory]
    [InlineData(TemplateContext.Raw)]
    [InlineData(TemplateContext.Header)]
    [InlineData(TemplateContext.Json)]
    public void Value_containing_a_placeholder_is_output_literally(TemplateContext context)
    {
        var tokens = Tokens(("Comment", "{{ApiSecret}}"), ("ApiSecret", "s3cr3t"));
        var output = _engine.Render(context == TemplateContext.Json ? "\"{{Comment}}\"" : "{{Comment}}", context, tokens).Text;

        Assert.Contains("{{ApiSecret}}", output, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cr3t", output, StringComparison.Ordinal);
    }

    // ----- Missing tokens --------------------------------------------------------------------------------

    [Fact]
    public void Throw_lists_all_missing_tokens()
    {
        var ex = Assert.Throws<TokenResolutionException>(() => Render("{{A}}-{{B}}-{{A}}", TemplateContext.Raw));
        Assert.Equal(ErrorCategory.TokenResolution, ex.Category);
        Assert.Equal(["A", "B"], ex.UnresolvedTokens);
        Assert.Contains("A", ex.Message, StringComparison.Ordinal);
        Assert.Contains("B", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_nested_member_counts_as_missing()
    {
        var ex = Assert.Throws<TokenResolutionException>(() =>
            Render("{{Order.Missing}}", TemplateContext.Raw, ("Order", new Dictionary<string, object?>())));
        Assert.Equal(["Order.Missing"], ex.UnresolvedTokens);
    }

    [Fact]
    public void Leave_as_is_keeps_the_placeholder()
    {
        var result = _engine.Render("x{{ A:F2 }}y", TemplateContext.Raw, TokenSet.Empty, new TemplateRenderOptions { MissingTokenBehavior = MissingTokenBehavior.LeaveAsIs });
        Assert.Equal("x{{ A:F2 }}y", result.Text);
        Assert.Equal(["A"], result.MissingTokens);
    }

    [Fact]
    public void Replace_with_empty_substitutes_empty_text_and_keeps_json_valid()
    {
        var options = new TemplateRenderOptions { MissingTokenBehavior = MissingTokenBehavior.ReplaceWithEmpty };
        Assert.Equal("xy", _engine.Render("x{{A}}y", TemplateContext.Raw, TokenSet.Empty, options).Text);

        var json = _engine.Render("""{"s":"{{A}}","v":{{A}}}""", TemplateContext.Json, TokenSet.Empty, options).Text;
        Assert.Equal("""{"s":"","v":null}""", json);
    }

    // ----- Null values -----------------------------------------------------------------------------------

    [Fact]
    public void Null_in_json_value_position_is_json_null()
    {
        Assert.Equal("""{"note": null}""", Render("""{"note": {{Note}}}""", TemplateContext.Json, ("Note", null)));
    }

    [Fact]
    public void Null_elsewhere_is_empty()
    {
        Assert.Equal("""{"note":""}""", Render("""{"note":"{{Note}}"}""", TemplateContext.Json, ("Note", null)));
        Assert.Equal("/a/", Render("/a/{{Note}}", TemplateContext.Path, ("Note", null)));
        Assert.Equal("q=", Render("q={{Note:F2}}", TemplateContext.Query, ("Note", null)));
    }

    // ----- Format errors ---------------------------------------------------------------------------------

    [Fact]
    public void Bad_format_specifier_names_token_and_specifier()
    {
        var ex = Assert.Throws<TokenResolutionException>(() => Render("{{Amount:Q9}}", TemplateContext.Raw, ("Amount", 12.5m)));
        Assert.Contains("Amount", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Q9", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Format_on_a_string_is_an_error()
    {
        var ex = Assert.Throws<TokenResolutionException>(() => Render("{{Name:F2}}", TemplateContext.Raw, ("Name", "x")));
        Assert.Contains("Name", ex.Message, StringComparison.Ordinal);
    }

    // ----- Limits ----------------------------------------------------------------------------------------

    [Fact]
    public void Oversized_output_fails()
    {
        var options = new TemplateRenderOptions { MaxRenderedLength = 100 };
        Assert.Throws<TokenResolutionException>(() =>
            _engine.Render("{{Big}}", TemplateContext.Raw, Tokens(("Big", new string('x', 101))), options));
        Assert.Equal(100, _engine.Render("{{Big}}", TemplateContext.Raw, Tokens(("Big", new string('x', 100))), options).Text.Length);
    }

    [Fact]
    public void Default_size_limit_is_one_megabyte()
    {
        Assert.Throws<TokenResolutionException>(() =>
            Render("{{Big}}", TemplateContext.Raw, ("Big", new string('x', (1024 * 1024) + 1))));
    }

    [Fact]
    public void Path_depth_limit()
    {
        var deep = "{{" + string.Join('.', Enumerable.Range(0, 17).Select(i => "p" + i)) + "}}";
        Assert.Throws<TokenResolutionException>(() => Render(deep, TemplateContext.Raw, ("p0", null)));
    }

    // ----- Sensitive tokens ------------------------------------------------------------------------------

    [Fact]
    public void Sensitive_path_token_is_redacted_in_logged_text()
    {
        var tokens = TokenSet.From([new("Ssn", "123-45-6789")], sensitive: ["ssn"]);
        var result = _engine.Render("/customers/{{Ssn}}", TemplateContext.Path, tokens);

        Assert.Equal("/customers/123-45-6789", result.Text);
        Assert.Equal("/customers/" + Redaction.Marker, result.RedactedText);
        Assert.True(result.ContainsSensitiveValues);
    }

    [Fact]
    public void Redacted_json_stays_valid_json()
    {
        var tokens = TokenSet.From([new("Card", "4111111111111111"), new("Name", "Ann")], sensitive: ["Card"]);
        var result = _engine.Render("""{"card":{{Card}},"c2":"x{{Card}}","name":"{{Name}}"}""", TemplateContext.Json, tokens);

        using var doc = JsonDocument.Parse(result.RedactedText);
        Assert.Equal(Redaction.Marker, doc.RootElement.GetProperty("card").GetString());
        Assert.Equal("x" + Redaction.Marker, doc.RootElement.GetProperty("c2").GetString());
        Assert.Equal("Ann", doc.RootElement.GetProperty("name").GetString());
        Assert.DoesNotContain("4111", result.RedactedText, StringComparison.Ordinal);
    }

    [Fact]
    public void Referenced_tokens_include_dotted_prefixes()
    {
        Assert.Equal(["Order", "Order.Total", "Items", "B"], _engine.GetReferencedTokens("{{Order.Total}}{{Items[0].Sku}}{{B}}{{b}}"));
    }
}
