namespace Takupoke.Core;

/// <summary>
/// Separates what the user corrected from what the school changed, so that a notice only announces the school's part.
/// Everything is kept as fingerprints; no name is stored here.
/// </summary>
/// <param name="PersonalResults">Current rows that exist, or look as they do, only because of a correction.</param>
/// <param name="ProtectedPreviousResults">Rows that disappeared for a reason the file does not prove to be the school's.</param>
/// <param name="VerifiedOriginals">Corrected rows and what the file itself says at their place.</param>
/// <param name="VerifiedExclusions">What the file says in rows the user excluded.</param>
public sealed record ChangeNoticeEvidence(IReadOnlyList<string> PersonalResults, IReadOnlyList<string> ProtectedPreviousResults,
    IReadOnlyDictionary<string, string> VerifiedOriginals, IReadOnlyList<string> VerifiedExclusions,
    IReadOnlyDictionary<string, ChangeNoticeEvidence.SubjectDigests>? VerifiedSubjects = null)
{
    public sealed record SubjectDigests(string Before, string After);
    private static SubjectDigests Subjects(ScheduleChange row) => new(NotificationDiff.Digest(row.BeforeSubject), NotificationDiff.Digest(row.AfterSubject));

    public static ChangeNoticeEvidence Create(ChangeEditTable table, IReadOnlyDictionary<int, ChangeRowEdit> edits, IReadOnlyDictionary<int, ChangeRowEdit> previousEdits,
        IReadOnlyList<ScheduleChange> accepted, IReadOnlyList<ScheduleChange> previousRecords, ChangeNoticeEvidence? prior, int schoolYear, CancellationToken token = default)
    {
        static string[] Sorted(IEnumerable<string> values) => values.Distinct().Order(StringComparer.Ordinal).ToArray();
        static string Print(ScheduleChange row) => NotificationDiff.Fingerprint(row).Fingerprint;
        if (table.WrittenChanges(schoolYear, token) is not { } written)
            return new(Sorted(accepted.Select(Print)), Sorted(previousRecords.Select(Print)), new Dictionary<string, string>(), []);
        var byRow = written.Select(row => (Record: row, Identity: NotificationDiff.Fingerprint(row))).ToLookup(item => item.Record.SourceRow);
        var school = byRow.SelectMany(rows => rows).Select(item => item.Identity.Fingerprint).ToHashSet();
        var priorSchool = (prior?.VerifiedExclusions ?? []).ToHashSet();
        var unverified = (prior?.PersonalResults ?? []).ToHashSet();
        var priorApplied = new HashSet<ChangeFingerprint>();
        var priorResults = new List<(ScheduleChange Record, ChangeFingerprint Applied, string? Original)>();
        foreach (var record in previousRecords)
        {
            token.ThrowIfCancellationRequested();
            var applied = NotificationDiff.Fingerprint(record);
            var original = prior?.VerifiedOriginals.GetValueOrDefault(applied.Fingerprint)
                ?? (record.PersonallyEdited || unverified.Contains(applied.Fingerprint) ? null : applied.Fingerprint);
            if (original is not null) priorSchool.Add(original);
            priorApplied.Add(applied); priorResults.Add((record, applied, original));
        }
        var personal = new HashSet<string>(); var verified = new Dictionary<string, string>(); var subjects = new Dictionary<string, SubjectDigests>();
        var current = new HashSet<ChangeFingerprint>();
        foreach (var record in accepted)
        {
            token.ThrowIfCancellationRequested();
            var actual = NotificationDiff.Fingerprint(record); current.Add(actual);
            var (source, original) = byRow[record.SourceRow].FirstOrDefault(row =>
                row.Identity.Date == actual.Date && row.Identity.ClassName == actual.ClassName && row.Identity.Period == actual.Period);
            if (source is null) { personal.Add(actual.Fingerprint); continue; }
            // The file already said this before; only the user's own decision made it appear now.
            var local = priorSchool.Contains(original.Fingerprint) && !priorApplied.Contains(actual);
            if (original != actual || record.PersonallyEdited || local) { verified[actual.Fingerprint] = original.Fingerprint; subjects[actual.Fingerprint] = Subjects(source); }
            if (local) personal.Add(actual.Fingerprint);
        }
        var affected = edits.Concat(previousEdits).Where(pair => !pair.Value.IsEmpty).Select(pair => pair.Key).ToHashSet();
        var unreadable = affected.Where(row => !byRow[row].Any()).Select(row => new UnreadableRow(table, row, schoolYear)).ToLookup(row => row.Date);
        var kept = new HashSet<string>();
        foreach (var (record, applied, original) in priorResults.Where(result => !current.Contains(result.Applied)))
        {
            token.ThrowIfCancellationRequested();
            if (original is null || school.Contains(original)) { kept.Add(applied.Fingerprint); continue; }
            // Compare with what the previous file printed, even where the display had been corrected.
            var printed = prior?.VerifiedSubjects?.GetValueOrDefault(applied.Fingerprint) ?? (original == applied.Fingerprint ? Subjects(record) : null);
            if (unreadable[record.ChangeDate].Concat(unreadable[null]).Any(row => row.MayDescribe(record, printed))) kept.Add(applied.Fingerprint);
        }
        return new(Sorted(personal), Sorted(kept), verified,
            Sorted(written.Where(row => row.SourceRow is { } number && edits.GetValueOrDefault(number)?.Excluded == true).Select(Print)), subjects.Count == 0 ? null : subjects);
    }

    /// <summary>What can still be read in a row the file alone does not explain.</summary>
    private sealed class UnreadableRow
    {
        private readonly IReadOnlyList<string>? _grades, _classes; private readonly bool _all; private readonly IReadOnlyList<int>? _periods;
        private readonly string? _before, _after, _subject;
        public string? Date { get; }
        public UnreadableRow(ChangeEditTable table, int row, int schoolYear)
        {
            var values = table.Values(row, ChangeRowEdit.None, schoolYear); var names = table.Headers.Select(ChangeNormalizer.Text).ToArray();
            var aliases = ChangeNormalizer.Columns(names);
            string? Value(int column) => column < 0 || table.Issues(row).ContainsKey(column) ? null : ChangeNormalizer.Number(values[column]) is { Length: > 0 } text ? text : null;
            string? Optional(ChangeNormalizer.Field field) => aliases[field].Select(Value).OfType<string>().Distinct().ToArray() is [var only] ? only : null;
            Date = table.NormalizedDate(values, row, ChangeRowEdit.None, schoolYear);
            if (Value(Array.IndexOf(names, "学 年")) is { } grade) try { _grades = ChangeNormalizer.Years(grade); } catch (ChangeParseException) { }
            if (Value(Array.IndexOf(names, "学科・クラス")) is { } classes) try { _classes = ChangeNormalizer.ClassScope(classes); _all = _classes is null; } catch (ChangeParseException) { }
            _periods = Optional(ChangeNormalizer.Field.Period) is { } period ? ScheduleChange.ParsePeriods(period) : null;
            _before = Optional(ChangeNormalizer.Field.Before) is { } before ? NotificationDiff.Digest(before) : null;
            _after = Optional(ChangeNormalizer.Field.After) is { } after ? NotificationDiff.Digest(after) : null;
            _subject = Optional(ChangeNormalizer.Field.Subject) is { } subject ? NotificationDiff.Digest(subject) : null;
        }
        public bool MayDescribe(ScheduleChange record, SubjectDigests? subjects)
        {
            if (_periods is not null && record.DetailPeriods is { } periods && !_periods.Intersect(periods).Any()) return false;
            if (subjects is not null)
            {
                if (_before is not null && _before != subjects.Before || _after is not null && _after != subjects.After) return false;
                if (_before is null && _after is null && _subject is not null && _subject != subjects.After && _subject != subjects.Before) return false;
            }
            var parts = record.DisplayClassName.Split('_');
            if (parts.Length != 2) return true;
            if (_classes is not null && _grades is not null) return _grades.Any(grade => _classes.Any(name => ClassSelection.Canonical(grade + "_" + name) == record.DisplayClassName));
            if (_grades is not null && !_grades.Contains(parts[0])) return false;
            return _all || _classes is null || _classes.Contains(parts[1]) || parts[0] == "AI" && _classes.Contains("AI");
        }
    }
}
