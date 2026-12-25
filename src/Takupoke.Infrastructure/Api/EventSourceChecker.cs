using Takupoke.Core;
using Takupoke.Infrastructure.Storage;

namespace Takupoke.Infrastructure.Api;

public sealed record EventSourceStatus(string Version, int SchoolYear, string DataVersion,
    string AdoptedSourcePdfSha256, string Status, string? LastSuccessfulStatus,
    DateTimeOffset? LastSuccessAt, DateTimeOffset? LastAttemptAt, DateTimeOffset? NextAttemptAt,
    [property: System.Text.Json.Serialization.JsonRequired] bool Checking,
    [property: System.Text.Json.Serialization.JsonRequired] bool Stale)
{
    [System.Text.Json.Serialization.JsonPropertyName("sourceUrl")]
    [System.Text.Json.Serialization.JsonConverter(typeof(EventSourceLinkConverter))]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public EventSourceLink SourceLink { get; init; }
    public static bool ValidDataVersion(string? value) => value is { Length: 71 } &&
        value.StartsWith("sha256-", StringComparison.Ordinal) && ApiPayloads.HexDigest(value[7..]);
    public EventSourceStatus Validated(int year)
    {
        if (Version != "v1" || SchoolYear != year || year is < 1900 or > 9998 || !ValidDataVersion(DataVersion)
            || AdoptedSourcePdfSha256 is null || !ApiPayloads.HexDigest(AdoptedSourcePdfSha256)
            || Status is not ("matched" or "source_differs" or "unavailable" or "unknown")
            || (LastSuccessfulStatus is null) != (LastSuccessAt is null)
            || LastSuccessfulStatus is not (null or "matched" or "source_differs")
            || Status is "matched" or "source_differs" && (LastSuccessfulStatus != Status || LastSuccessAt is null))
            throw new ApiException(ApiFailure.InvalidResponse);
        return this;
    }
    public bool Matches(SavedEvents saved) => SchoolYear == saved.Payload.SchoolYear &&
        AdoptedSourcePdfSha256 == saved.Payload.SourcePdfSha256 && DataVersion == saved.DataVersion;
}

/// <summary>A missing address and null have different meanings, so null is read here and a missing one stays unspecified.</summary>
internal sealed class EventSourceLinkConverter : System.Text.Json.Serialization.JsonConverter<EventSourceLink>
{
    public override bool HandleNull => true;
    public override EventSourceLink Read(ref System.Text.Json.Utf8JsonReader reader, Type type, System.Text.Json.JsonSerializerOptions options) => reader.TokenType switch
    {
        System.Text.Json.JsonTokenType.Null => EventSourceLink.None,
        System.Text.Json.JsonTokenType.String => new(reader.GetString(), false),
        _ => throw new System.Text.Json.JsonException()
    };
    public override void Write(System.Text.Json.Utf8JsonWriter writer, EventSourceLink value, System.Text.Json.JsonSerializerOptions options)
    { if (value.Ended) writer.WriteNullValue(); else writer.WriteStringValue(value.Address); }
}

public sealed record EventSourceTarget(int Year, string Hash, string? Version, string? Format = null)
{
    public static EventSourceTarget From(SavedEvents saved) => new(saved.Payload.SchoolYear, saved.Payload.SourcePdfSha256, saved.DataVersion,
        saved.Payload.IdentifiedEvents is null ? null : EventsPayload.Identified);
}

public sealed record SavedEventSourceStatus(DateTimeOffset ReceivedAt, EventSourceStatus Response,
    EventSourceTarget Target, EventSourceStatus? PreviousSuccess = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public EventSourceStatus? Successful => PreviousSuccess ?? (Response.LastSuccessAt is null ? null : Response);
    public bool IsFresh(DateTimeOffset now) => now >= ReceivedAt && now - ReceivedAt <
        (Response.Checking ? TimeSpan.FromSeconds(60) : TimeSpan.FromHours(12));
    public bool CanReuse(SavedEvents saved, DateTimeOffset now) => IsFresh(now) &&
        (Response.Matches(saved) || Target == EventSourceTarget.From(saved));
    public SavedEventSourceStatus Validated(int year)
    {
        Response.Validated(year);
        if (Target is null || Target.Year != year || !ApiPayloads.HexDigest(Target.Hash)
            || Target.Format is not (null or EventsPayload.Identified) || Target.Version is not null && !EventSourceStatus.ValidDataVersion(Target.Version)) throw new ApiException(ApiFailure.InvalidResponse);
        if (PreviousSuccess is { } prior)
        {
            prior.Validated(year);
            if (prior.LastSuccessAt is null || prior.AdoptedSourcePdfSha256 != Response.AdoptedSourcePdfSha256
                || prior.DataVersion != Response.DataVersion) throw new ApiException(ApiFailure.InvalidResponse);
        }
        return this;
    }
}

/// <param name="FirstFailureAt">When the current run of failed checks began.</param>
public sealed record EventSourceObservation(SavedEventSourceStatus? Saved, bool Failed, bool FollowUpExhausted = false, DateTimeOffset? FirstFailureAt = null)
{
    /// <summary>What to show about the original PDF. A warning appears only for a difference or a long time without a successful check.</summary>
    public EventSourcePresentation Present(SavedEvents events, bool checking, DateTimeOffset now)
    {
        var saved = Saved?.Response.Matches(events) == true ? Saved : null;
        // New events for the same year do not bring the ended comparison or its link back.
        var ended = ComparisonEnded(events);
        if (ended && saved is not null)
            return new(Failed ? Tr("元PDFの更新状況を確認できませんでした。") : EndedMessage, null, null, null, saved.ReceivedAt, EventSourceEvidence.Unknown) { SourceLink = EventSourceLink.None };
        var successful = saved?.Successful;
        var success = successful?.LastSuccessAt is { } at && at <= now ? at : (DateTimeOffset?)null;
        var differs = saved is not null && successful?.LastSuccessfulStatus == "source_differs" && successful.LastSuccessAt <= saved.ReceivedAt;
        var warning = differs ? Describe("source_differs")
            : FirstFailureAt is { } failure && now - (success ?? failure) >= TimeSpan.FromHours(48)
                ? Tr("学校行事の更新確認がしばらくできていません。保存済みの行事を表示しています。") : null;
        var failed = Tr("元PDFの更新状況を確認できませんでした。");
        if (saved is null)
            return new(Failed ? failed : Saved is not null ? Tr("APIと保存済み行事の配信版が一致しないため、更新状況は未確認です。")
                : checking ? Tr("元PDFの更新状況を確認中です。") : Tr("元PDFの更新状況は未確認です。"), ended ? null : warning, null, null, null,
                checking && !Failed ? EventSourceEvidence.Checking : EventSourceEvidence.Unknown) { SourceLink = ended ? EventSourceLink.None : null };
        var value = saved.Response; var fresh = saved.IsFresh(now);
        var old = value.Stale || !fresh || success is not { } confirmed || now - confirmed >= TimeSpan.FromHours(24);
        var message = Failed ? failed
            : checking ? Tr("元PDFの更新状況を確認中です。")
            : value.Checking ? fresh ? Tr("APIが元PDFを確認中です。前回の確認結果を表示しています。") : Tr("前回確認時は元PDFを確認中でした。現在の更新状況は未確認です。")
            : value.Status == "unavailable" ? Tr("APIで元PDFの更新状況を確認できませんでした。")
            : value.Status == "unknown" ? Tr("元PDFの更新状況は未確認です。")
            : saved.PreviousSuccess is not null ? Tr("APIから以前の確認結果が返りました。現在の更新状況は未確認です。")
            : old ? Tr("元PDFの確認結果は古くなっています。現在の更新状況は未確認です。") : Describe(value.Status);
        var evidence = Failed ? EventSourceEvidence.Unknown
            : checking || value.Checking && fresh ? EventSourceEvidence.Checking
            : value.Checking || old || saved.PreviousSuccess is not null ? EventSourceEvidence.Unknown
            : value.Status == "matched" ? EventSourceEvidence.Matched
            : value.Status == "source_differs" ? EventSourceEvidence.Differs : EventSourceEvidence.Unknown;
        return new(message, warning, success is null ? null : Describe(successful!.LastSuccessfulStatus!), success, saved.ReceivedAt, evidence,
            successful?.LastSuccessfulStatus == "source_differs" && warning is not null, value.SourceLink.For(value.SchoolYear)) { SourceLink = value.SourceLink };
    }
    private static string EndedMessage => Tr("この年度は、学校の元PDFとの照合を行っていません。保存済みの行事を表示しています。");
    private bool ComparisonEnded(SavedEvents events) => Saved?.Response is { SourceLink.Ended: true } response && response.SchoolYear == events.Payload.SchoolYear;
    private static string Describe(string status) => status == "matched" ? Tr("学校の元PDFと配信データの内容は一致しています。")
        : Tr("学校の元PDFと配信データに差異があるため、配信元の更新待ちです。端末で再取得しても解消しません。");

    public bool IsUpdateWaiting(SavedEvents events) => Saved?.Response.Matches(events) == true
        && Saved.Successful?.LastSuccessfulStatus == "source_differs";

    /// <summary>Whether a countdown may notify from these events: only while a match with the original PDF is under 24 hours old.</summary>
    public (Takupoke.Core.CountdownAvailability State, DateTimeOffset? FreshUntil) CountdownEvidence(SavedEvents events, bool checking, DateTimeOffset now)
    {
        if (Saved is { } saved && saved.Response.Matches(events) && saved.Successful is { LastSuccessAt: { } at } success && at <= saved.ReceivedAt)
        {
            if (success.LastSuccessfulStatus == "source_differs") return (Takupoke.Core.CountdownAvailability.SourceDifference, null);
            if (success.LastSuccessfulStatus == "matched" && !saved.Response.Stale && at <= now && now < at.AddHours(24))
                return (Takupoke.Core.CountdownAvailability.Available, at.AddHours(24));
        }
        if (checking || Saved is { Response.Checking: true } waiting && waiting.IsFresh(now) && waiting.Response.Matches(events))
            return (Takupoke.Core.CountdownAvailability.SourceChecking, null);
        return (Failed ? Takupoke.Core.CountdownAvailability.SourceCheckFailed : Takupoke.Core.CountdownAvailability.SourcePending, null);
    }

    public string? Warning(SavedEvents events, DateTimeOffset now)
    {
        if (Saved is null) return Failed ? Tr("元PDFの状態APIに接続できませんでした。保存済み行事は表示しています。") : Tr("元PDFの更新状況は未確認です。");
        var response = Saved.Response;
        if (ComparisonEnded(events)) return null;
        if (!response.Matches(events)) return Tr("APIと保存済み行事の年度・元PDF・配信版が一致しません。学校行事を更新してください。");
        if (IsUpdateWaiting(events)) return Tr("更新待ち。学校の元PDFと採用原本に差異があり、保存済みの行事を表示しています。");
        if (Failed) return Tr("元PDFの状態APIを確認できませんでした。前回の成功結果と保存済み行事は保持しています。");
        if (response.Checking) return FollowUpExhausted
            ? Tr("元PDFの確認完了を取得できませんでした。前回の確認結果を表示しています。現在の更新状況は未確認です。")
            : Saved.IsFresh(now) ? Tr("APIが元PDFを確認中です。前回の確認結果を表示しています。")
            : Tr("前回確認時は元PDFを確認中でした。現在の更新状況は未確認です。");
        if (response.Status is "unavailable" or "unknown") return response.Status == "unknown" ? Tr("元PDFの更新状況は未確認です。") : Tr("APIで元PDFの更新状況を確認できませんでした。");
        if (Saved.PreviousSuccess is not null) return Tr("APIから以前の結果が返りました。新しい成功結果を保持し、現在の更新状況は未確認としています。");
        if (response.Stale || !Saved.IsFresh(now) || response.LastSuccessAt is not { } success ||
            now < success || now - success >= TimeSpan.FromHours(24)) return Tr("元PDFの確認結果は古くなっています。現在の更新状況は未確認です。");
        return null;
    }
    public string Description(SavedEvents events, DateTimeOffset now)
    {
        var text = Warning(events, now) ?? (ComparisonEnded(events) ? EndedMessage : Tr("元PDFの本文は登録元と一致しています。"));
        if (Saved?.Response.Matches(events) == true && Saved.Successful is { LastSuccessAt: { } at } success)
            text += Trf($" 最終成功の結果：{(success.LastSuccessfulStatus == "matched" ? Tr("登録元と一致") : Tr("元PDFに差異あり"))}。最終成功確認：{DateText.DateTime(at)}（日本時間）。");
        return text;
    }
}

/// Only public API metadata is fetched. Cache failures never affect events.
public sealed class EventSourceChecker(ApiClient api, PublicEventsStore store, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<int, SavedEventSourceStatus> _saved = [];
    /// The first failure of each year whose latest check failed.
    private readonly Dictionary<int, DateTimeOffset> _failed = [];
    private readonly HashSet<int> _restored = [];
    private EventSourceObservation Observe(int year, SavedEventSourceStatus? saved) => _failed.TryGetValue(year, out var since) ? new(saved, true, FirstFailureAt: since) : new(saved, false);
    public async Task<EventSourceObservation> CheckAsync(SavedEvents saved, bool force = false, CancellationToken token = default)
    {
        var year = saved.Payload.SchoolYear;
        await _gate.WaitAsync(token);
        try
        {
            _saved.TryGetValue(year, out var previous);
            try { previous ??= await store.LoadSourceStatusAsync(year, token); }
            catch (Exception error) when (error is not OperationCanceledException) { /* advisory cache only */ }
            // A time in the future comes from a changed clock and says nothing.
            if (_restored.Add(year) && await store.LoadSourceFailureAsync(year, token) is { } since && since <= _clock.GetUtcNow()) _failed.TryAdd(year, since);
            if (!force && previous?.CanReuse(saved, _clock.GetUtcNow()) == true) return Observe(year, previous);
            try
            {
                var response = await api.DownloadEventSourceStatusAsync(year, saved.Payload.IdentifiedEvents is not null, token);
                var prior = previous?.Successful;
                // A comparison that ended must not keep reporting the last difference it found.
                if (prior is null || response.SourceLink.Ended || prior.SchoolYear != response.SchoolYear || prior.AdoptedSourcePdfSha256 != response.AdoptedSourcePdfSha256
                    || prior.DataVersion != response.DataVersion || response.LastSuccessAt >= prior.LastSuccessAt) prior = null;
                var result = new SavedEventSourceStatus(_clock.GetUtcNow(), response, EventSourceTarget.From(saved), prior);
                await store.SaveSourceStatusAsync(result, token);
                _saved[year] = result;
                if (_failed.Remove(year)) await store.SaveSourceFailureAsync(year, null, token);
                return new(result, false);
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                if (_failed.TryAdd(year, _clock.GetUtcNow())) await store.SaveSourceFailureAsync(year, _failed[year], token);
                return Observe(year, previous);
            }
        }
        finally { _gate.Release(); }
    }
}
