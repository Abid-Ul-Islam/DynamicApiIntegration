using System.Text.Json;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Outbox;
using DynamicApiIntegration.Core.Templating;

namespace DynamicApiIntegration.Core.Tests.Outbox;

/// <summary>A token renders the same after the outbox's JSON round trip as when passed to a direct call.</summary>
public class OutboxTokenParityTests
{
    public static TheoryData<object, string?> Values() => new()
    {
        { ExecutionMode.Shadow, null },
        { Guid.Parse("6f9619ff-8b86-d011-b42d-00cf4fc964ff"), null },
        { Guid.Parse("6f9619ff-8b86-d011-b42d-00cf4fc964ff"), "N" },
        { new DateTime(2026, 12, 9, 10, 30, 0, DateTimeKind.Unspecified), null },
        { new DateTime(2026, 12, 9, 10, 30, 0, DateTimeKind.Utc), null },
        { new DateTime(2026, 12, 9, 10, 30, 0, DateTimeKind.Utc), "yyyy-MM-dd" },
        { new DateTimeOffset(2026, 12, 9, 10, 30, 0, TimeSpan.FromHours(2)), null },
        { new DateTimeOffset(2026, 12, 9, 10, 30, 0, TimeSpan.FromHours(2)), "yyyy-MM-dd HH:mm zzz" },
        { new DateOnly(2026, 12, 9), null },
        { new DateOnly(2026, 12, 9), "dd.MM.yyyy" },
        { new TimeOnly(10, 30), null },
        { TimeSpan.FromMinutes(90), null },
        { TimeSpan.FromMinutes(90), @"hh\:mm" },
        { 10.50m, null },
        { 10.5m, "F2" },
        { 42, "D6" },
        { true, null },
        { "text", null },
        { "jürgen <b> & 'q' +1", null },
    };

    [Theory]
    [MemberData(nameof(Values))]
    public void Token_renders_the_same_through_the_outbox(object value, string? format)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object?> { ["T"] = value }, OutboxTokenJson.Options);
        using var document = JsonDocument.Parse(json);
        var stored = document.RootElement.GetProperty("T").Clone();

        Assert.Equal(TokenValueFormatter.Format(value, format, "T"), TokenValueFormatter.Format(stored, format, "T"));
        Assert.Equal(TokenValueFormatter.FormatJsonValue(value, format, "T"), TokenValueFormatter.FormatJsonValue(stored, format, "T"));
    }
}
