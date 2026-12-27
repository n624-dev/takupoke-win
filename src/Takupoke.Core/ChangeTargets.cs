using System.Text.Json.Serialization;

namespace Takupoke.Core;

public enum PendingScopeReason { UndefinedSchoolYear, UndefinedGrade }
public sealed record ChangePendingScope(int SchoolYear, IReadOnlyList<string> Grades, PendingScopeReason Reason)
{
    [JsonIgnore]
    public string Label => Reason == PendingScopeReason.UndefinedSchoolYear
        ? Trf($"{SchoolYear}年度の対象定義なし（学 年 {string.Join(Tr("、"), Grades)}）")
        : Trf($"{SchoolYear}年度の学 年 {string.Join(Tr("、"), Grades)} の対象定義なし");
    public bool Includes(string className) => Grades.Contains(className.Split('_')[0]);
}

/// <summary>What 「全」 meant for one row, with the part that is still waiting for a class definition.</summary>
public sealed record ChangeAllTargets(IReadOnlyList<string> Classes, int CatalogVersion, ChangePendingScope? Pending = null);

public sealed record ChangeUnresolvedTargets(int SourceRow, string Date, string Period, ChangePendingScope Scope,
    IReadOnlyList<string> Confirmed, int? CatalogVersion, string Original, string ReadableOriginal)
{
    [JsonIgnore] public string Summary => Trf($"{SourceRow}行目の「全」・{Scope.Label}");
    public static string Message(IEnumerable<ChangeUnresolvedTargets> targets) =>
        Trf($"時間割変更の対象を確認中です。{string.Join(Tr("、"), targets.Select(t => t.Scope.Label).Distinct().Order(StringComparer.Ordinal))}。");
}

public sealed record ChangeResolution(IReadOnlyList<ScheduleChange> Records, IReadOnlyList<ChangeUnresolvedTargets> Unresolved);

public sealed record ChangeEditionProvenance(string SourceDigest, string SourceName, int ParserVersion, int SchoolYear,
    DateTimeOffset ParsedAt, DateTimeOffset? SourceModifiedAt);
/// <param name="SourceIdentity">The selected file the rows came from, across its versions.</param>
/// <param name="Personal">The rows were read with the user's corrections.</param>
public sealed record RetainedChangeEdition(ChangeEditionProvenance Provenance, IReadOnlyList<ScheduleChange> Records, string? SourceIdentity = null, bool Personal = false);

/// <summary>What the user took back or excluded, so that a kept earlier row does not bring it back.</summary>
/// <param name="UndoneRows">Rows whose corrected class, date or period was withdrawn or replaced.</param>
/// <param name="UndoneOriginals">The cell keys of those rows that are unique in the file, for matching earlier versions.</param>
/// <param name="ExcludedOriginals">The same for excluded rows.</param>
/// <param name="Fingerprints">Rows already taken back while this same file was in use.</param>
public sealed record ChangeWithdrawals(IReadOnlySet<int> ExcludedRows, IReadOnlySet<int> UndoneRows, IReadOnlySet<string> UndoneOriginals,
    IReadOnlySet<string> ExcludedOriginals, IReadOnlyList<string> Fingerprints)
{
    public static ChangeWithdrawals None { get; } = new(new HashSet<int>(), new HashSet<int>(), new HashSet<string>(), new HashSet<string>(), []);

    /// <param name="before">The corrections that were in effect before this save.</param>
    /// <param name="manual">The user saved the corrections, as opposed to a new file reusing them.</param>
    public static ChangeWithdrawals Create(ChangeEditTable table, IReadOnlyDictionary<int, ChangeRowEdit> before, IReadOnlyDictionary<int, ChangeRowEdit> after,
        ChangeResolution resolution, bool manual, IReadOnlyList<string> fingerprints, CancellationToken token = default,
        IReadOnlyList<string>? previousHeaders = null)
    {
        static IEnumerable<int> Targets(IReadOnlyList<string> headers) => Enumerable.Range(0, headers.Count)
            .Where(column => ChangeNormalizer.Text(headers[column]) is "月日" or "学 年" or "学科・クラス")
            .Concat(ChangeNormalizer.Columns(headers)[ChangeNormalizer.Field.Period]);
        var targets = Targets(table.Headers).Union(Targets(previousHeaders ?? table.Headers)).ToArray();
        var undone = manual ? before.Where(pair => targets.Any(column => pair.Value.Values.TryGetValue(column, out var old)
                && after.GetValueOrDefault(pair.Key)?.Values.GetValueOrDefault(column) != old))
            .Select(pair => pair.Key).ToHashSet() : [];
        var excluded = after.Where(pair => pair.Value.Excluded).Select(pair => pair.Key).ToHashSet();
        if (resolution.Unresolved.Count == 0 || undone.Count == 0 && excluded.Count == 0) return new(excluded, undone, new HashSet<string>(), new HashSet<string>(), fingerprints);
        var counts = new Dictionary<ChangeOriginalRow, int>();
        foreach (var row in table.RowIds()) { token.ThrowIfCancellationRequested(); var original = table.Original(row); counts[original] = counts.GetValueOrDefault(original) + 1; }
        bool Unique(int row) => counts.GetValueOrDefault(table.Original(row)) == 1;
        HashSet<string> Keys(IEnumerable<int> rows) => rows.Where(Unique)
            .SelectMany(row => new[] { table.OriginalKey(row), table.OriginalKey(row, legacy: true) }).OfType<string>().ToHashSet();
        return new(excluded, undone, Keys(undone), Keys(excluded), fingerprints);
    }
}
public sealed record ChangeRetentionResult(IReadOnlyList<RetainedChangeEdition> Editions, IReadOnlyList<string> Undone);

/// <summary>The dates, grades and periods whose target classes are not confirmed yet.</summary>
public sealed class PendingChangeCoverage
{
    private readonly Dictionary<(string Date, string Grade), (bool Unknown, HashSet<int> Periods)> _affected = [];
    public PendingChangeCoverage(IEnumerable<ChangeUnresolvedTargets> targets)
    {
        foreach (var target in targets)
        {
            var periods = ScheduleChange.ParsePeriods(target.Period);
            foreach (var grade in target.Scope.Grades)
            {
                var current = _affected.TryGetValue((target.Date, grade), out var value) ? value : (Unknown: false, Periods: []);
                if (periods is null) current.Unknown = true; else current.Periods.UnionWith(periods);
                _affected[(target.Date, grade)] = current;
            }
        }
    }
    public bool Includes(string date, string className, string period)
    {
        if (!_affected.TryGetValue((date, className.Split('_')[0]), out var affected)) return false;
        return affected.Unknown || ScheduleChange.ParsePeriods(period) is not { } slots || slots.Any(affected.Periods.Contains);
    }
    public bool Includes(ScheduleChange change) => Includes(change.ChangeDate, change.DisplayClassName, change.Period);
    /// <summary>The periods of a row that are still pending; null when the row's own periods cannot be read.</summary>
    public IReadOnlyList<int>? AffectedPeriods(ScheduleChange change)
    {
        if (change.DetailPeriods is not { } slots) return null;
        if (!_affected.TryGetValue((change.ChangeDate, change.DisplayClassName.Split('_')[0]), out var affected)) return [];
        return affected.Unknown ? slots : slots.Where(affected.Periods.Contains).ToArray();
    }
}

/// <summary>Keeps the last known rows only where the current workbook's targets are unconfirmed.</summary>
public static class ChangeRetention
{
    /// <summary>Retained rows first (oldest edition first), then the current rows, as the schedule reads them.</summary>
    public static IReadOnlyList<ScheduleChange> ScheduleRecords(IReadOnlyList<ScheduleChange> records,
        IReadOnlyList<ChangeUnresolvedTargets>? unresolved, IReadOnlyList<RetainedChangeEdition>? retained)
    {
        if (retained is not { Count: > 0 }) return records;
        var coverage = new PendingChangeCoverage(unresolved ?? []);
        return retained.Reverse().SelectMany(edition => edition.Records.Select(record =>
        {
            var remaining = coverage.AffectedPeriods(record);
            var previous = record with { RetainedFrom = edition.Provenance };
            return remaining is not null && !remaining.SequenceEqual(record.DetailPeriods!) ? previous with { RetainedPeriods = remaining } : previous;
        })).Concat(records).ToArray();
    }

    /// <summary>
    /// Newest evidence first. Older evidence can only fill a period that newer evidence left open, and a row
    /// the current result already contains, or that the user excluded from the same file, is never brought back.
    /// </summary>
    public static ChangeRetentionResult Retain(ChangeResolution current, string sourceDigest, string? sourceIdentity, bool personal,
        RetainedChangeEdition? previous, IReadOnlyList<RetainedChangeEdition>? previousRetained,
        ChangeWithdrawals withdrawals, CancellationToken cancellationToken = default, int? parserVersion = null)
    {
        if (current.Unresolved.Count == 0 || previous is null) return new([], []);
        var undone = previous.Provenance.SourceDigest == sourceDigest ? withdrawals.Fingerprints.ToHashSet() : [];
        var coverage = new PendingChangeCoverage(current.Unresolved);
        var pendingRows = current.Unresolved.Select(target => target.SourceRow).ToHashSet();
        var currentRows = current.Records.Select(NotificationDiff.Fingerprint).ToHashSet();
        var seenPeriods = new Dictionary<ChangeFingerprint, HashSet<int>>();
        var seenUndated = new HashSet<ChangeFingerprint>();
        var result = new List<RetainedChangeEdition>();
        foreach (var edition in new[] { previous }.Concat(previousRetained ?? []))
        {
            var superseded = parserVersion is not null && edition.Provenance.ParserVersion != parserVersion
                && edition.Provenance.SourceDigest == sourceDigest;
            var kept = new List<ScheduleChange>(); var sameSource = sourceIdentity is not null && edition.SourceIdentity == sourceIdentity;
            var rowsByKey = edition.Records.Where(record => record.SourceRow is not null && record.OriginalRowKey is not null && (withdrawals.ExcludedOriginals.Contains(record.OriginalRowKey) || withdrawals.UndoneOriginals.Contains(record.OriginalRowKey)))
                .GroupBy(record => record.OriginalRowKey!).ToDictionary(group => group.Key, group => group.Select(record => record.SourceRow).Distinct().Count());
            foreach (var record in edition.Records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!coverage.Includes(record)) continue;
                if (superseded && (record.SourceRow is null || pendingRows.Contains(record.SourceRow.Value))) continue;
                var identity = NotificationDiff.Fingerprint(record);
                var sameRow = edition.Provenance.SourceDigest == sourceDigest && record.SourceRow is { } row
                    && (withdrawals.ExcludedRows.Contains(row) || record.PersonallyEdited && withdrawals.UndoneRows.Contains(row));
                var unique = sameSource && record.OriginalRowKey is not null && rowsByKey.GetValueOrDefault(record.OriginalRowKey) == 1;
                if (sameRow || unique && record.OriginalRowKey is not null && (withdrawals.ExcludedOriginals.Contains(record.OriginalRowKey)
                    || personal && edition.Personal && record.PersonallyEdited && withdrawals.UndoneOriginals.Contains(record.OriginalRowKey)))
                { undone.Add(identity.Fingerprint); continue; }
                if (undone.Contains(identity.Fingerprint) || currentRows.Contains(identity)) continue;
                if (coverage.AffectedPeriods(record) is not { } affected)
                {
                    if (record.RetainedPeriods is null && seenUndated.Add(identity)) kept.Add(record);
                    continue;
                }
                if (!seenPeriods.TryGetValue(identity, out var seen)) seenPeriods[identity] = seen = [];
                var unseen = affected.Where(period => !seen.Contains(period)).ToArray();
                if (unseen.Length == 0) continue;
                seen.UnionWith(unseen);
                kept.Add(record with { RetainedPeriods = unseen.SequenceEqual(ScheduleChange.ParsePeriods(record.Period) ?? []) ? null : unseen });
            }
            if (kept.Count > 0) result.Add(edition with { Records = kept });
        }
        if (result.Sum(edition => edition.Records.Count) > ChangeNormalizer.MaximumRecords) throw new ChangeParseException(ChangeErrorCode.Limit);
        // A later correction can reinstate a withdrawn change while other rows remain pending.
        undone.ExceptWith(currentRows.Select(row => row.Fingerprint));
        return new(result, undone.Order(StringComparer.Ordinal).ToArray());
    }
}
