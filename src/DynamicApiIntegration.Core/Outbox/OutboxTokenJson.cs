using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DynamicApiIntegration.Core.Outbox;

/// <summary>
/// How outbox tokens are written to JSON, so a token renders the same after the round trip as when passed directly:
/// enums as their names, strings with the template engine's escaping, and dates and times in the round-trip ("O") format the template engine uses.
/// </summary>
internal static class OutboxTokenJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        // As the template engine writes JSON values, so a stored string renders with the same escaping.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters =
        {
            new JsonStringEnumConverter(),
            new RoundTrip<DateTime>((w, v) => w.WriteStringValue(v.ToString("O", CultureInfo.InvariantCulture))),
            new RoundTrip<DateTimeOffset>((w, v) => w.WriteStringValue(v.ToString("O", CultureInfo.InvariantCulture))),
            new RoundTrip<DateOnly>((w, v) => w.WriteStringValue(v.ToString("O", CultureInfo.InvariantCulture))),
            new RoundTrip<TimeOnly>((w, v) => w.WriteStringValue(v.ToString("O", CultureInfo.InvariantCulture))),
        },
    };

    /// <summary>Writes a value; tokens are only ever read back as <see cref="JsonElement"/>, never as the type.</summary>
    private sealed class RoundTrip<T>(Action<Utf8JsonWriter, T> write) : JsonConverter<T>
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => write(writer, value);
    }
}
