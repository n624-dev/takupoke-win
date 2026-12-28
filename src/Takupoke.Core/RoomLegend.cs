using System.Text.Json;
using System.Text.Json.Serialization;

namespace Takupoke.Core;

[JsonConverter(typeof(RoomLegendConverter))]
public sealed record RoomLegend(IReadOnlyList<RoomLegend.Room> Rooms, IReadOnlyList<RoomLegend.Elective> Electives)
{
    public sealed record Room(string? Alias, string Name, string? Place)
    {
        [JsonIgnore] public string FullName => string.IsNullOrEmpty(Place) ? Name : $"{Name}（{Place}）";
    }
    public sealed record Elective(string Option, string Room);
    public bool Valid() => Rooms.Count + Electives.Count is > 0 and <= 200
        && Rooms.All(r => r is { Name.Length: > 0 and <= 80, Alias: not { Length: > 80 }, Place: not { Length: > 80 } })
        && Electives.All(e => e is { Option.Length: > 0 and <= 80, Room.Length: > 0 and <= 80 });
}

// Notes are optional. A damaged note must never invalidate an otherwise readable timetable.
public sealed class RoomLegendConverter : JsonConverter<RoomLegend>
{
    public override RoomLegend? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        try
        {
            T[] Items<T>(string key) => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Array
                ? value.Deserialize<T[]>(options) ?? [] : [];
            var legend = new RoomLegend(Items<RoomLegend.Room>("rooms"), Items<RoomLegend.Elective>("electives"));
            return legend.Valid() ? legend : null;
        }
        catch (JsonException) { return null; }
    }
    public override void Write(Utf8JsonWriter writer, RoomLegend value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("rooms"); JsonSerializer.Serialize(writer, value.Rooms, options);
        writer.WritePropertyName("electives"); JsonSerializer.Serialize(writer, value.Electives, options);
        writer.WriteEndObject();
    }
}
