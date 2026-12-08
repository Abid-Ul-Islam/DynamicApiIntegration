using System.Text.Json;
using DynamicApiIntegration.Core.Conditions;
using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Tests.Conditions;

public class JsonConditionTests
{
    private const string Payload = """
        {"order":{"total":150.5,"status":"paid","tags":["vip","eu"],"items":[{"sku":"A1"}],"note":null,"express":true}}
        """;

    private static bool Eval(string condition, string payload = Payload)
    {
        using var document = JsonDocument.Parse(payload);
        return JsonCondition.Parse(condition).Evaluate(document.RootElement);
    }

    private static string C(string path, string op, string value) => $$"""{"path":"{{path}}","op":"{{op}}","value":{{value}}}""";

    [Theory]
    [InlineData("order.total", "gt", "100", true)]
    [InlineData("order.total", "gt", "150.5", false)]
    [InlineData("order.total", "gte", "150.5", true)]
    [InlineData("order.total", "lt", "200", true)]
    [InlineData("order.total", "lte", "150.50", true)]
    [InlineData("order.total", "eq", "150.50", true)]
    [InlineData("order.status", "eq", "\"paid\"", true)]
    [InlineData("order.status", "eq", "\"PAID\"", false)]
    [InlineData("order.status", "neq", "\"open\"", true)]
    [InlineData("order.status", "in", "[\"paid\",\"shipped\"]", true)]
    [InlineData("order.status", "notIn", "[\"paid\"]", false)]
    [InlineData("order.tags", "contains", "\"vip\"", true)]
    [InlineData("order.status", "contains", "\"ai\"", true)]
    [InlineData("order.items.0.sku", "eq", "\"A1\"", true)]
    [InlineData("order.note", "eq", "null", true)]
    [InlineData("order.express", "eq", "true", true)]
    [InlineData("order.total", "eq", "\"150.5\"", false)]
    [InlineData("order.status", "gt", "1", false)]
    public void Operators(string path, string op, string value, bool expected) =>
        Assert.Equal(expected, Eval(C(path, op, value)));

    [Fact]
    public void Condition_not_satisfied() => Assert.False(Eval(C("order.total", "gt", "100"), """{"order":{"total":50}}"""));

    [Theory]
    [InlineData("eq", "\"x\"")]
    [InlineData("neq", "\"x\"")]
    [InlineData("notIn", "[\"x\"]")]
    [InlineData("gt", "0")]
    [InlineData("contains", "\"x\"")]
    public void Missing_field_is_false_without_error(string op, string value) => Assert.False(Eval(C("order.coupon", op, value)));

    [Fact]
    public void Exists()
    {
        Assert.False(Eval("""{"path":"order.coupon","op":"exists"}"""));
        Assert.True(Eval("""{"path":"order.status","op":"exists"}"""));
        Assert.True(Eval("""{"path":"order.coupon","op":"exists","value":false}"""));
    }

    [Fact]
    public void Nested_groups()
    {
        var condition = $$"""{"and":[{{C("order.status", "eq", "\"paid\"")}},{"or":[{{C("order.total", "lt", "10")}},{{C("order.tags", "contains", "\"vip\"")}}]}]}""";
        Assert.True(Eval(condition));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"path":"a","op":"like","value":1}""")]
    [InlineData("""{"path":"","op":"eq","value":1}""")]
    [InlineData("""{"path":"a..b","op":"eq","value":1}""")]
    [InlineData("""{"path":"a","op":"eq"}""")]
    [InlineData("""{"path":"a","op":"eq","value":{"x":1}}""")]
    [InlineData("""{"path":"a","op":"in","value":1}""")]
    [InlineData("""{"and":[]}""")]
    [InlineData("""{"and":[{"path":"a","op":"exists"}],"or":[]}""")]
    public void Malformed_conditions_are_trigger_evaluation_errors(string condition)
    {
        var ex = Assert.Throws<InvalidConditionException>(() => JsonCondition.Parse(condition));
        Assert.Equal(ErrorCategory.TriggerEvaluation, ex.Category);
    }

    [Fact]
    public void Depth_and_node_limits()
    {
        var leaf = """{"path":"a","op":"exists"}""";
        var deep = leaf;
        for (var i = 0; i < 40; i++)
        {
            deep = $$"""{"and":[{{deep}}]}""";
        }

        Assert.Throws<InvalidConditionException>(() => JsonCondition.Parse(deep));

        var wide = $$"""{"or":[{{string.Join(',', Enumerable.Repeat(leaf, 300))}}]}""";
        Assert.Throws<InvalidConditionException>(() => JsonCondition.Parse(wide));
        JsonCondition.Parse($$"""{"or":[{{string.Join(',', Enumerable.Repeat(leaf, 255))}}]}""");
    }
}
