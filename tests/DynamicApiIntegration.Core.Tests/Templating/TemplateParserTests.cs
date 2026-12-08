using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Templating;

namespace DynamicApiIntegration.Core.Tests.Templating;

public class TemplateParserTests
{
    private static PlaceholderSegment Single(string template) =>
        Assert.IsType<PlaceholderSegment>(Assert.Single(TemplateParser.Parse(template).Segments));

    [Fact]
    public void Parses_simple_name()
    {
        var p = Single("{{OrderId}}");
        Assert.Equal("OrderId", p.PathText);
        Assert.Null(p.Format);
    }

    [Fact]
    public void Parses_dotted_path_indexers_and_format()
    {
        var p = Single("{{Items[0].Price:F2}}");
        Assert.Equal(["Items", "[0]", "Price"], p.Path.Select(x => x.ToString()));
        Assert.Equal("F2", p.Format);
        Assert.Equal("Items", p.RootName);
    }

    [Fact]
    public void Format_may_contain_colons()
    {
        Assert.Equal("yyyy-MM-ddTHH:mm:ssZ", Single("{{LastSync:yyyy-MM-ddTHH:mm:ssZ}}").Format);
    }

    [Fact]
    public void Whitespace_inside_braces_is_ignored()
    {
        var p = Single("{{ Customer.Name }}");
        Assert.Equal("Customer.Name", p.PathText);
    }

    [Fact]
    public void Literals_and_placeholders_alternate()
    {
        var segments = TemplateParser.Parse("/orders/{{OrderId}}/items/{{ItemId}}").Segments;
        Assert.Collection(
            segments,
            s => Assert.Equal("/orders/", Assert.IsType<LiteralSegment>(s).Text),
            s => Assert.Equal("OrderId", Assert.IsType<PlaceholderSegment>(s).PathText),
            s => Assert.Equal("/items/", Assert.IsType<LiteralSegment>(s).Text),
            s => Assert.Equal("ItemId", Assert.IsType<PlaceholderSegment>(s).PathText));
    }

    [Fact]
    public void Extra_opening_braces_and_closing_braces_are_literal()
    {
        var segments = TemplateParser.Parse("""{"a":{"b":{{{X}}}}}""").Segments;
        Assert.Equal("""{"a":{"b":{""", Assert.IsType<LiteralSegment>(segments[0]).Text);
        Assert.Equal("X", Assert.IsType<PlaceholderSegment>(segments[1]).PathText);
        Assert.Equal("}}}", Assert.IsType<LiteralSegment>(segments[2]).Text);
    }

    [Fact]
    public void Json_with_nested_closing_braces_parses()
    {
        var placeholders = TemplateParser.Parse("""{"note": {{Note}}}""").Placeholders;
        Assert.Equal(["Note"], placeholders.Select(p => p.PathText));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("no placeholders")]
    public void Templates_without_placeholders(string? template)
    {
        Assert.Empty(TemplateParser.Parse(template).Placeholders);
    }

    [Theory]
    [InlineData("{{Unclosed")]
    [InlineData("{{}}")]
    [InlineData("{{ }}")]
    [InlineData("{{1abc}}")]
    [InlineData("{{a b}}")]
    [InlineData("{{a..b}}")]
    [InlineData("{{a.}}")]
    [InlineData("{{a[x]}}")]
    [InlineData("{{a[-1]}}")]
    [InlineData("{{a[0}}")]
    [InlineData("{{a:}}")]
    [InlineData("{{a/b}}")]
    public void Malformed_placeholders_are_rejected(string template)
    {
        Assert.False(TemplateParser.TryParse(template, out _, out var error));
        Assert.NotNull(error);
        Assert.Throws<EndpointConfigurationException>(() => TemplateParser.Parse(template));
    }
}
