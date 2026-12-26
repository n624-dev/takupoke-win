using System.Text.Json.Serialization;
using Takupoke.Core;
using Takupoke.Infrastructure.Parsing;
using Takupoke.Infrastructure.Recovery;

namespace Takupoke.Infrastructure.Storage;

public readonly record struct SchoolLease(long Generation, SchoolDataPeriod Period);
public sealed record SourceRecord(string Id, MaterialKind Kind, string Path, string FileIdentity, string OriginalName,
    string Digest, long ByteCount, DateTimeOffset AcquiredAt, DateTimeOffset LastCheckedAt,
    DateTimeOffset? SourceModifiedAt, ChangeRowSkipConsent? RowSkipConsent = null, PersonalChangeSettings? PersonalChanges = null);
public sealed record MaterialAnalysis(string OriginalId, MaterialKind Kind, int ParserVersion, string SourceDigest,
    string SourceName, DateTimeOffset ParsedAt, int SchoolYear, TimetableAnalysis? Timetable = null,
    IReadOnlyList<ScheduleChange>? Changes = null, SpecialAnalysis? Special = null,
    DateTimeOffset? SourceModifiedAt = null,
    IReadOnlyList<ChangeUnresolvedTargets>? UnresolvedChanges = null, IReadOnlyList<RetainedChangeEdition>? RetainedChanges = null) : IJsonOnDeserialized
{
    void IJsonOnDeserialized.OnDeserialized()
    {
        var complete = Kind switch
        {
            MaterialKind.Timetable => Timetable is not null,
            MaterialKind.Changes => Changes is not null,
            MaterialKind.Exam or MaterialKind.ExamReturn => Special?.Kind == Kind,
            _ => false
        };
        if (!complete) throw new System.Text.Json.JsonException();
    }

    /// <summary>Which selection the changes came from, and whether the user's corrections were applied to them.</summary>
    public string? SourceIdentity { get; init; }
    public bool Personal { get; init; }
    public string? CorrectionKey { get; init; }
    /// <summary>The user saved this result in the correction screen, as opposed to a file check.</summary>
    public bool PersonalEdit { get; init; }
    public ChangeNoticeEvidence? NoticeEvidence { get; init; }
    /// <summary>Earlier rows the user took back while this same file was in use.</summary>
    public IReadOnlyList<string>? UndoneChanges { get; init; }
    /// <summary>Set when the ordinary parser refused the file and the user checked and adopted the recovered table.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public RecoveryAdopted? Recovery { get; init; }
    [JsonIgnore] public PersonalChangeNotice PersonalNotice => new(PersonalEdit, NoticeEvidence, UndoneChanges);
    [JsonIgnore] public bool IsPartial => UnresolvedChanges is { Count: > 0 };
    /// <summary>The rows the schedule reads, including the last known rows where the new targets are unconfirmed.</summary>
    [JsonIgnore] public IReadOnlyList<ScheduleChange>? ScheduleChanges => Changes is null ? null
        : ChangeRetention.ScheduleRecords(Changes, UnresolvedChanges, RetainedChanges);
}
public sealed record MaterialAttempt(DateTimeOffset At, string? Failure, bool Parsing, string? SourceDigest = null,
    int? SchoolYear = null, ChangeErrorCode? ChangeError = null, int? ParserVersion = null, int? Page = null, PdfFailurePosition? Cell = null, string? CorrectionKey = null);
public sealed record RetentionMarker(int SchemaVersion, int SchoolYear, int Half);
public interface IKeyProtector
{
    byte[] Protect(byte[] key);
    byte[] Unprotect(byte[] wrapped);
}
