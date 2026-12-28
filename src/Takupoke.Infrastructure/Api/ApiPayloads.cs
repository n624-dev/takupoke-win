using System.Text.Json;
using System.Text.RegularExpressions;
using Takupoke.Core;
using Takupoke.Infrastructure.Storage;

namespace Takupoke.Infrastructure.Api;

public static class ApiPayloads
{
    public static bool ValidRevision(string value) => Regex.IsMatch(value, @"\A[A-Za-z0-9_-]{43}\z");
    public static bool HexDigest(string value) => Regex.IsMatch(value, "^[a-f0-9]{64}$");
    public static bool ValidETag(string value)
    {
        var tag = value.StartsWith("W/", StringComparison.Ordinal) ? value[2..] : value;
        return tag.Length is >= 3 and <= 256 && tag[0] == '"' && tag[^1] == '"' && tag[1..^1].All(c => c is >= ' ' and <= '~' && c != '"');
    }
    public static bool SourceETag(string value) => value.Length is >= 3 and <= 256 && value[0] == '"' && value[^1] == '"' && !value[1..^1].Any(c => c is '"' or '\r' or '\n');
    public static string OpaqueETag(string tag) => tag.StartsWith("W/", StringComparison.Ordinal) ? tag[2..] : tag;
    public static JsonDocument Json(byte[] bytes, int maximumBytes)
    {
        if (bytes.Length == 0 || bytes.Length > maximumBytes) throw new ApiException(ApiFailure.InvalidResponse);
        var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 64 });
        try { DataCodec.RejectDuplicates(document.RootElement); return document; }
        catch { document.Dispose(); throw; }
    }
    public static void ExactKeys(JsonElement value, params string[] keys)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal).SetEquals(keys))
            throw new ApiException(ApiFailure.InvalidResponse);
    }
    private static T Decode<T>(JsonElement root) => root.Deserialize<T>(DataCodec.Options) ?? throw new ApiException(ApiFailure.InvalidResponse);
    private const int MaximumLinksBytes = 3_000_000;
    /// <summary>Checks an accepted list again as it was saved. The saved form escapes characters, so one response
    /// byte can take six; the limit of the response itself does not apply to it.</summary>
    public static LinksPayload SavedLinks(LinksPayload payload) => Links(DataCodec.Encode(payload), 6 * MaximumLinksBytes);
    public static LinksPayload Links(byte[] bytes) => Links(bytes, MaximumLinksBytes);
    private static LinksPayload Links(byte[] bytes, int maximumBytes)
    {
        using var document = Json(bytes, maximumBytes);
        // Swift Codable requires every nonoptional field, including false booleans and zero sort orders.
        RequiredKeys(document.RootElement, "version", "linksVersion", "categories");
        foreach (var category in document.RootElement.GetProperty("categories").EnumerateArray())
        {
            RequiredKeys(category, "id", "label", "sortOrder", "buttons");
            foreach (var item in category.GetProperty("buttons").EnumerateArray())
                RequiredKeys(item, "id", "categoryId", "label", "href", "color", "visible", "sortOrder", "recommended", "recommendationOrder", "searchAliases", "searchTerms");
        }
        return Decode<LinksPayload>(document.RootElement).Validated();
    }
    private static void RequiredKeys(JsonElement value, params string[] keys)
    {
        if (value.ValueKind != JsonValueKind.Object || keys.Any(key => !value.TryGetProperty(key, out var property) || property.ValueKind == JsonValueKind.Null))
            throw new ApiException(ApiFailure.InvalidResponse);
    }
    public static ScheduleTimes Times(byte[] bytes)
    {
        using var document = Json(bytes, 128 * 1024);
        var root = document.RootElement; ExactKeys(root, "schemaVersion", "days");
        foreach (var day in root.GetProperty("days").EnumerateArray())
        {
            ExactKeys(day, "date", "periods");
            foreach (var period in day.GetProperty("periods").EnumerateArray()) ExactKeys(period, "period", "start", "end");
        }
        return Decode<ScheduleTimes>(root).Validated();
    }
    /// <summary>Fields this version does not know are ignored and never saved.</summary>
    public static SyllabusData Syllabus(byte[] bytes)
    {
        using var document = Json(bytes, SyllabusData.MaximumBytes);
        return Decode<SyllabusData>(document.RootElement).Validated();
    }
    public static EventsPayload Events(byte[] bytes, int schoolYear)
    { using var document = Json(bytes, 1_000_000); return Decode<EventsPayload>(document.RootElement).Validated(schoolYear); }
}
