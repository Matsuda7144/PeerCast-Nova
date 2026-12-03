using System.Text.Json;
using System.Text.Json.Serialization;

namespace PeerCast.Nova.Foundation.Configuration;

[JsonConverter(typeof(NovaGuiModeJsonConverter))]
public enum NovaGuiMode
{
    Classic,
    Modern,
}

// Tolerance is confined to this optional appearance field. Malformed documents
// and errors in other settings still follow the existing store error path.
public sealed class NovaGuiModeJsonConverter : JsonConverter<NovaGuiMode>
{
    public override bool HandleNull => true;

    public override NovaGuiMode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var value = reader.GetString();
            if (value == nameof(NovaGuiMode.Classic))
                return NovaGuiMode.Classic;
            if (value == nameof(NovaGuiMode.Modern))
                return NovaGuiMode.Modern;
        }
        reader.Skip();
        return NovaGuiMode.Modern;
    }

    public override void Write(Utf8JsonWriter writer, NovaGuiMode value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value == NovaGuiMode.Classic ? nameof(NovaGuiMode.Classic) : nameof(NovaGuiMode.Modern));
}
