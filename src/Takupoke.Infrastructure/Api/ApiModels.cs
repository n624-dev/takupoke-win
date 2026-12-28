using Takupoke.Core;

namespace Takupoke.Infrastructure.Api;

public enum DataSet { Links, Mapping, Times, Syllabus, Campus }
public enum ApiFailure { Unavailable, InvalidResponse, Authentication, Changed, UnsupportedYear, Storage, AuthenticationTimeout, AuthenticationUnavailable, SignInCancelled, OutsideSchool }
public sealed class ApiException(ApiFailure failure) : Exception(failure switch
{
    ApiFailure.OutsideSchool => "学内ネットワークに接続すると、学内限定のリンクを自動で取得します。",
    ApiFailure.Authentication => "学校アカウントの認証を完了できませんでした。",
    ApiFailure.AuthenticationTimeout => "ブラウザでの認証結果を受け取れないか、認証処理が時間切れになりました。もう一度取得を開始してください。",
    ApiFailure.AuthenticationUnavailable => "認証サーバーと通信できませんでした。通信状態を確認して、もう一度取得を開始してください。保存済みのデータは保持しています。",
    ApiFailure.SignInCancelled => "ブラウザでの認証を中止しました。保存済みのデータは保持しています。",
    ApiFailure.Changed => "取得中にデータが更新されました。もう一度お試しください。",
    ApiFailure.UnsupportedYear => "この年度の学校行事はまだ公開されていません。",
    ApiFailure.InvalidResponse => "取得したデータの内容を確認できませんでした。保存済みの結果は保持しています。",
    ApiFailure.Storage => "データを保存できませんでした。保存済みの結果は保持しています。",
    _ => "データを取得できませんでした。通信状態を確認して再試行してください。"
}) { public ApiFailure Failure { get; } = failure; }
public sealed record RevisionResult(string Revision, bool Changed, bool Downloaded = false);
public sealed record SavedLinks(LinksPayload Payload, string ApiETag, DateTimeOffset CheckedAt, string Revision = "");
public sealed record SavedMapping(string Revision, string Version, int SchemaVersion, string ArchiveETag,
    string ArchiveSha256, string PublishedAt, DateTimeOffset FetchedAt, MappingRules Rules);
public sealed record SavedTimes(string Revision, DateTimeOffset FetchedAt, ScheduleTimes Data);
public sealed record SavedSyllabus(string Revision, DateTimeOffset FetchedAt, SyllabusData Data);
public sealed record EventRow(string StartDate, string EndDate, string Title, string Tag)
{
    /// <summary>Carried over from the v2 event this date range belongs to; v1 has no such field.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public TimetableInstruction? Timetable { get; init; }
}
/// <summary>How the timetable changes on the event's dates, separate from the event's title. Only a weekday is known. Any other instruction
/// makes the whole response invalid, so that the previously saved events stay in use instead of a guess.</summary>
public sealed record TimetableInstruction(string Type, int? Weekday)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public int? ReplacementWeekday => Type == "weekday" && Weekday is >= 1 and <= 5 ? Weekday : null;
}
public sealed record EventDates(string StartDate, string EndDate);
/// <summary>An event of format v2: one stable ID for all of its separate date ranges.</summary>
public sealed record IdentifiedEvent(string EventId, string Title, string Tag, IReadOnlyList<EventDates> Ranges,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] TimetableInstruction? Timetable = null);
/// <summary>Published events. v2 adds event IDs; <see cref="Events"/> always lists one row per date range.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(EventsPayloadConverter))]
public sealed record EventsPayload(string Version, int SchoolYear, string SourcePdfSha256, string? SourcePdfETag, IReadOnlyList<EventRow> Events)
{
    public const string Identified = "v2";
    public IReadOnlyList<IdentifiedEvent>? IdentifiedEvents { get; private init; }
    public static EventsPayload WithIds(int schoolYear, string sourcePdfSha256, string? sourcePdfETag, IReadOnlyList<IdentifiedEvent> events) =>
        new(Identified, schoolYear, sourcePdfSha256, sourcePdfETag, events is null ? null! : events.SelectMany(e => e?.Ranges is null ? []
            : e.Ranges.Select(r => r is null ? null! : new EventRow(r.StartDate, r.EndDate, e.Title, e.Tag) { Timetable = e.Timetable })).ToArray()) { IdentifiedEvents = events };
    public static IReadOnlySet<string> Tags { get; } = new HashSet<string>
    { "授業なし", "曜日振替", "補講日", "行事（授業なし）", "行事（授業あり）", "行事", "行事（時間割変更）", "テスト", "テスト返却", "行事メモ" };
    private static int? OverrideDay(string value) => value.Trim() switch
    { "月曜日授業" => 1, "火曜日授業" => 2, "水曜日授業" => 3, "木曜日授業" => 4, "金曜日授業" => 5, _ => null };
    /// <summary>The instruction decides when there is one, even an unusable one. The title is read only for events without it.</summary>
    private static int? ReplacementWeekday(string title, TimetableInstruction? timetable) => timetable is null ? OverrideDay(title) : timetable.ReplacementWeekday;
    private static bool ValidContent(string? title, string? tag, TimetableInstruction? timetable) => !string.IsNullOrWhiteSpace(title) && title.Length <= 200
        && tag is not null && Tags.Contains(tag) && (tag == "曜日振替" ? ReplacementWeekday(title, timetable) is not null : timetable is null);
    public EventsPayload Validated(int requestedYear)
    {
        if (Version is not ("v1" or Identified) || (Version == Identified) != (IdentifiedEvents is not null)
            || SchoolYear != requestedYear || SchoolYear is < 1900 or > 9998 || SourcePdfSha256 is null || !ApiPayloads.HexDigest(SourcePdfSha256)
            || SourcePdfETag is not null && !ApiPayloads.SourceETag(SourcePdfETag) || Events is null || Events.Count > 2000
            || Version == "v1" && Events.Count == 0) throw new ApiException(ApiFailure.InvalidResponse);
        if (IdentifiedEvents is { } identified && (identified.Count > 2000 || identified.Any(e => e is null || !CountdownEventReference.ValidEventId(e.EventId)
                || !ValidContent(e.Title, e.Tag, e.Timetable) || e.Ranges is not { Count: > 0 } || e.Ranges.Any(r => r is null)
                || e.Ranges.Zip(e.Ranges.Skip(1)).Any(pair => string.CompareOrdinal(pair.First.EndDate, pair.Second.StartDate) >= 0))
            || identified.Select(e => e.EventId).Distinct().Count() != identified.Count)) throw new ApiException(ApiFailure.InvalidResponse);
        foreach (var row in Events)
            if (row is null || !SchoolDate.TryParse(row.StartDate, out var start) || !SchoolDate.TryParse(row.EndDate, out var end)
                || start < new DateOnly(SchoolYear, 4, 1) || start > end || end > new DateOnly(SchoolYear + 1, 3, 31)
                || !ValidContent(row.Title, row.Tag, row.Timetable)) throw new ApiException(ApiFailure.InvalidResponse);
        return this;
    }
    /// <summary>The events a countdown can follow. Call only on a validated payload.</summary>
    public IEnumerable<CountdownPublicEvent> CountdownEvents() => (IdentifiedEvents ?? []).Select(e => new CountdownPublicEvent(new(SchoolYear, e.EventId),
        new(e.Title, e.Ranges.Select(r => new CountdownRange(Day(r.StartDate), Day(r.EndDate))).ToArray()), e.Tag));
    private static DateOnly Day(string value) => SchoolDate.TryParse(value, out var day) ? day : throw new ApiException(ApiFailure.InvalidResponse);
    public IReadOnlyList<SchoolEvent> Project() => Events.Select(row => new SchoolEvent(row.StartDate, row.Title, row.Tag,
        row.EndDate == row.StartDate ? null : row.EndDate, row.Tag switch
        { "授業なし" => EventClassification.NoClass, "曜日振替" => EventClassification.WeekdayOverride,
            "補講日" => EventClassification.Supplementary, "行事（授業なし）" => EventClassification.SchoolEventNoClass, _ => EventClassification.None },
        row.Tag == "曜日振替" ? ReplacementWeekday(row.Title, row.Timetable) : null)).ToArray();
}
/// <summary>FetchedAt is the last successful check, including 304. Older files have no known UpdatedAt.</summary>
public sealed record SavedEvents(DateTimeOffset FetchedAt, EventsPayload Payload, string? ApiETag, string? ResponseDataVersion = null,
    DateTimeOffset? UpdatedAt = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string? DataVersion
    {
        get
        {
            if (EventSourceStatus.ValidDataVersion(ResponseDataVersion)) return ResponseDataVersion;
            if (ApiETag is null || !ApiPayloads.ValidETag(ApiETag)) return null;
            var opaque = ApiPayloads.OpaqueETag(ApiETag);
            var hash = opaque[1..^1];
            return ApiPayloads.HexDigest(hash) ? "sha256-" + hash : null;
        }
    }
}
internal sealed class EventsPayloadConverter : System.Text.Json.Serialization.JsonConverter<EventsPayload>
{
    private sealed record Rows<T>(string Version, int SchoolYear, string SourcePdfSha256, string? SourcePdfETag, IReadOnlyList<T> Events);
    public override EventsPayload Read(ref System.Text.Json.Utf8JsonReader reader, Type type, System.Text.Json.JsonSerializerOptions options)
    {
        using var document = System.Text.Json.JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        T Decode<T>() => System.Text.Json.JsonSerializer.Deserialize<T>(root, options)!;
        if (root.ValueKind != System.Text.Json.JsonValueKind.Object) throw new System.Text.Json.JsonException();
        if (root.TryGetProperty("version", out var version) && version.ValueKind == System.Text.Json.JsonValueKind.String && version.GetString() == EventsPayload.Identified)
        {
            var value = Decode<Rows<IdentifiedEvent>>();
            return EventsPayload.WithIds(value.SchoolYear, value.SourcePdfSha256, value.SourcePdfETag, value.Events);
        }
        var legacy = Decode<Rows<EventRow>>();
        return new(legacy.Version, legacy.SchoolYear, legacy.SourcePdfSha256, legacy.SourcePdfETag, legacy.Events);
    }
    public override void Write(System.Text.Json.Utf8JsonWriter writer, EventsPayload value, System.Text.Json.JsonSerializerOptions options)
    {
        if (value.IdentifiedEvents is { } events) System.Text.Json.JsonSerializer.Serialize(writer,
            new Rows<IdentifiedEvent>(value.Version, value.SchoolYear, value.SourcePdfSha256, value.SourcePdfETag, events), options);
        else System.Text.Json.JsonSerializer.Serialize(writer,
            new Rows<EventRow>(value.Version, value.SchoolYear, value.SourcePdfSha256, value.SourcePdfETag, value.Events), options);
    }
}
