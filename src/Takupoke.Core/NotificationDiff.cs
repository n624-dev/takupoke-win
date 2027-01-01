using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Takupoke.Core;

/// <param name="Group">Shared by the classes one workbook row was expanded to, so that they count as one change.
/// It is not part of the comparison: a class added to the row does not announce the others again.</param>
/// <param name="Visibility">Who sees the row in the timetable. Also outside the comparison, so that a setting or a new
/// name rule is never taken for a change by the school. Null in a baseline saved by an earlier version.</param>
public sealed record ChangeFingerprint(string Date, string ClassName, string Period, string Fingerprint, string? Group = null,
    ChangeVisibility? Visibility = null)
{
    public bool Equals(ChangeFingerprint? other) => other is not null && Date == other.Date && ClassName == other.ClassName
        && Period == other.Period && Fingerprint == other.Fingerprint;
    public override int GetHashCode() => HashCode.Combine(Date, ClassName, Period, Fingerprint);
}
public enum ChangeVisibility { Everyone, International, NotInTimetable }
/// <param name="Row">The fingerprint of the row that was added or removed there.</param>
/// <param name="Visibility">Who saw the row under <paramref name="Rules"/>, for when the row itself is gone.</param>
public sealed record ChangeNoticeTarget(string Date, string ClassName, string Period, string? Group = null,
    string? Row = null, ChangeVisibility? Visibility = null, string? Rules = null);
/// <summary>What the user's timetable shows now. Only changes seen there are announced.</summary>
/// <param name="Rules">Identifies the name rules that decided which rows are for international students.</param>
public sealed record ChangeNoticeScope(bool ShowsChanges, bool International, string Rules, string ArtRevision = "");
/// <summary>Fingerprint identifies one delivery across retries. Older notices used the revision itself as the tag.</summary>
public sealed record PendingNotice(string Fingerprint, int Count, IReadOnlyList<ChangeNoticeTarget>? ChangeTargets = null, string? Revision = null,
    [property: System.Text.Json.Serialization.JsonConverter(typeof(OptionalNoticeCollection<string[]>))] string[]? WaitingRows = null);
public sealed record NotificationBaseline(IReadOnlyList<ChangeFingerprint>? Changes = null,
    IReadOnlyDictionary<string, string>? SpecialDigests = null, IReadOnlyDictionary<string, PendingNotice>? Pending = null,
    ChangeRevisionSource? Source = null, string? Rules = null, string ArtRevision = "",
    [property: System.Text.Json.Serialization.JsonConverter(typeof(OptionalNoticeCollection<Dictionary<string, string>>))] Dictionary<string, string>? SeenFiles = null,
    [property: System.Text.Json.Serialization.JsonConverter(typeof(OptionalNoticeCollection<string[]>))] string[]? SeenRows = null);

public sealed class OptionalNoticeCollection<T> : System.Text.Json.Serialization.JsonConverter<T> where T : class
{
    public override T? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && reader.ValueTextEquals("") ? null : JsonSerializer.Deserialize<T>(ref reader, options);
    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => JsonSerializer.Serialize(writer, value, options);
}

/// <summary>Identifies which file and parser version produced the compared rows.</summary>
public sealed record ChangeRevisionSource(string Digest, int ParserVersion);

public enum NotificationSourceState { Unavailable, Absent, Available }

/// <summary>How the compared rows depend on the user's own corrections.</summary>
/// <param name="JustSaved">The user saved corrections of the file; nothing in it is news from the school.</param>
/// <param name="Undone">Fingerprints of kept rows the user took back.</param>
public sealed record PersonalChangeNotice(bool JustSaved = false, ChangeNoticeEvidence? Evidence = null, IReadOnlyList<string>? Undone = null);

public static class NotificationDiff
{
    public static ChangeFingerprint Fingerprint(ScheduleChange change)
    {
        var period = ScheduleChange.NotificationPeriod(change.Period);
        var fields = new List<string> { change.ChangeDate, change.DisplayClassName, period, change.BeforeSubject, change.AfterSubject, change.Teacher, change.Room, change.Note };
        var oldKind = change.Note.Normalize(NormalizationForm.FormKC).Trim();
        if (oldKind is not ("休講" or "補講")) oldKind = "変更";
        if (oldKind != change.NotificationKind) fields.Add(change.NotificationKind);
        if (change.NotificationOccurrence is { } occurrence) fields.Add("occurrence/" + occurrence.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var group = change.HasMultipleTargets
            ? Digest(JsonSerializer.SerializeToUtf8Bytes(fields.Where((_, index) => index != 1).Concat(change.SourceClasses.Order(StringComparer.Ordinal)))) : null;
        return new(change.ChangeDate, change.DisplayClassName, period, Digest(JsonSerializer.SerializeToUtf8Bytes(fields)), group);
    }
    /// <summary>Rows kept from an earlier file are evidence for display only and never announce a change.</summary>
    public static IReadOnlyList<ChangeFingerprint> Fingerprints(IEnumerable<ScheduleChange> changes, Func<ScheduleChange, bool>? international = null,
        LessonVisibility? visibility = null) => changes
        .Where(change => change.RetainedFrom is null).Select(change => Fingerprint(change) with
        {
            Visibility = change.DetailPeriods is null || visibility?.Hides(change) == true ? ChangeVisibility.NotInTimetable
                : (international ?? (row => TimetableEngine.IsInternationalChange(row)))(change) ? ChangeVisibility.International : ChangeVisibility.Everyone
        }).Distinct().OrderBy(f => f.Date, StringComparer.Ordinal).ThenBy(f => f.ClassName, StringComparer.Ordinal).ThenBy(f => f.Period, StringComparer.Ordinal)
        .ThenBy(f => f.Fingerprint, StringComparer.Ordinal).ToArray();
    public static int ChangeCount(IReadOnlyList<ChangeFingerprint>? previous, IReadOnlyList<ChangeFingerprint> next,
        DateOnly today, IReadOnlySet<string> classes) => Count(ChangedTargets(previous, next, today, classes));
    /// <summary>A class and period counts once, and places connected by the same workbook row count together.</summary>
    private static int Count(IReadOnlyList<ChangeNoticeTarget> targets)
    {
        // Each place and each workbook row is a node; the targets join them.
        var parents = new Dictionary<string, string>(StringComparer.Ordinal);
        string Root(string node)
        {
            parents.TryAdd(node, node);
            while (parents[node] != node) node = parents[node] = parents[parents[node]];
            return node;
        }
        var count = 0;
        foreach (var target in targets)
        {
            var slot = string.Join("|", "slot", target.Date, target.ClassName, target.Period);
            var row = target.Group is null ? slot : "row|" + target.Group;
            foreach (var node in new[] { slot, row }.Distinct()) if (!parents.ContainsKey(node)) count++;
            var (first, second) = (Root(slot), Root(row));
            if (first != second) { parents[first] = second; count--; }
        }
        return count;
    }
    private static IReadOnlyList<ChangeNoticeTarget> ChangedTargets(IReadOnlyList<ChangeFingerprint>? previous, IReadOnlyList<ChangeFingerprint> next,
        DateOnly today, IReadOnlySet<string> classes, string? rules = null)
    {
        if (previous is null) return [];
        var before = previous.ToHashSet(); var after = next.ToHashSet();
        return EligibleTargets(previous.Where(c => !after.Contains(c)).Select(c => Target(c, rules)).Concat(next.Where(c => !before.Contains(c)).Select(c => Target(c, null))), today, classes);
        static ChangeNoticeTarget Target(ChangeFingerprint c, string? rules) => new(c.Date, c.ClassName, c.Period, c.Group, c.Fingerprint, c.Visibility, rules);
    }
    /// <summary>
    /// Drops places where the user's timetable shows neither the new row nor the one that was removed. A row that still
    /// exists is judged as it is now; a removed one only counts for the rules it was judged by.
    /// </summary>
    private static IReadOnlyList<ChangeNoticeTarget> VisibleTargets(IReadOnlyList<ChangeNoticeTarget> targets, IReadOnlyList<ChangeFingerprint>? current, ChangeNoticeScope? scope)
    {
        if (scope is { ShowsChanges: false }) return [];
        var rows = new Dictionary<(string, string, string, string), ChangeVisibility?>();
        foreach (var row in current ?? []) rows.TryAdd((row.Date, row.ClassName, row.Period, row.Fingerprint), row.Visibility);
        bool Exists(ChangeNoticeTarget target) => target.Row is not null && rows.ContainsKey((target.Date, target.ClassName, target.Period, target.Row));
        return targets.Where(target =>
        {
            if (scope is null) return true;
            var exists = Exists(target);
            var visibility = exists ? rows[(target.Date, target.ClassName, target.Period, target.Row!)] : target.Visibility;
            // Rows saved by an earlier version carry no visibility and stay announced.
            return visibility is null || visibility != ChangeVisibility.NotInTimetable && (scope.International
                || visibility == ChangeVisibility.Everyone && (exists || target.Rules is null || target.Rules == scope.Rules));
        })
            // One entry per place and workbook row, so that repeated unsent updates do not pile up. The most widely seen one stays.
            .GroupBy(target => (target.Date, target.ClassName, target.Period, target.Group))
            .Select(same => same.OrderBy(target => target.Visibility ?? ChangeVisibility.Everyone).ThenBy(target => Exists(target) ? 0 : 1).First()).ToArray();
    }
    private static IReadOnlyList<ChangeNoticeTarget> EligibleTargets(IEnumerable<ChangeNoticeTarget> targets, DateOnly today, IReadOnlySet<string> classes) =>
        targets.Where(c => SchoolDate.TryParse(c.Date, out var day) && day >= today && classes.Contains(c.ClassName)).Distinct()
            .OrderBy(c => c.Date, StringComparer.Ordinal).ThenBy(c => c.ClassName, StringComparer.Ordinal).ThenBy(c => c.Period, StringComparer.Ordinal)
            .ThenBy(c => c.Group, StringComparer.Ordinal).ThenBy(c => c.Row, StringComparer.Ordinal).ToArray();
    /// <summary>Compares with other rows from now on, without losing a notice that is still waiting to be sent.</summary>
    private static NotificationBaseline Rebased(NotificationBaseline baseline, IReadOnlyList<ChangeFingerprint> changes, Func<ChangeNoticeTarget, bool>? keeps = null)
    {
        var pending = baseline.Pending;
        if (pending?.GetValueOrDefault("changes") is { } waiting && (waiting.Revision ?? waiting.Fingerprint) == ChangeRevision(baseline.Changes!))
            pending = new Dictionary<string, PendingNotice>(pending)
            { ["changes"] = waiting with { Revision = ChangeRevision(changes), ChangeTargets = keeps is null ? waiting.ChangeTargets : waiting.ChangeTargets?.Where(keeps).ToArray() } };
        return baseline with { Changes = changes, Pending = pending };
    }
    public static NotificationBaseline Reconcile(NotificationBaseline previous, IReadOnlyList<ChangeFingerprint>? changes,
        IReadOnlyDictionary<string, string> specialDigests, DateOnly today, IReadOnlySet<string> classes, bool notifyChanges, bool notifySpecials,
        IReadOnlyDictionary<string, NotificationSourceState>? availability = null,
        PendingChangeCoverage? unresolved = null, ChangeRevisionSource? source = null, ChangeNoticeScope? scope = null,
        PersonalChangeNotice? personal = null)
    {
        if (changes is not null && previous.Changes is { } rows)
        {
            if (personal?.Undone is { Count: > 0 } undone)
                previous = Rebased(previous, rows = rows.Where(row => !undone.Contains(row.Fingerprint)).ToArray(), target => target.Row is null || !undone.Contains(target.Row));
            // Places whose target classes are unconfirmed keep the last compared rows until they are confirmed.
            if (unresolved is not null)
            {
                bool Held(ChangeFingerprint row) => unresolved.Includes(row.Date, row.ClassName, row.Period);
                // A held row cannot be checked against a new elective until its class is confirmed.
                ChangeFingerprint Kept(ChangeFingerprint row)
                {
                    if (scope is null) return row;
                    if (previous.ArtRevision != scope.ArtRevision) return row with { Visibility = ChangeVisibility.NotInTimetable };
                    return previous.Rules != scope.Rules && row.Visibility == ChangeVisibility.Everyone
                        ? row with { Visibility = ChangeVisibility.International } : row;
                }
                changes = changes.Where(row => !Held(row)).Concat(rows.Where(Held).Select(Kept)).Distinct().ToArray();
            }
            // An app update can read the same file differently. That is not a change by the school.
            if (source is not null && (previous.Source is null || previous.Source.Digest == source.Digest && previous.Source.ParserVersion != source.ParserVersion))
                previous = Rebased(previous, changes);
            else if (personal is { JustSaved: true } && source is not null && previous.Source!.Digest == source.Digest)
            {
                // An unsent notice about a row the user has just corrected would describe something no longer shown.
                var known = rows.Select(row => row.Fingerprint).ToHashSet(); var now = changes.Select(row => row.Fingerprint).ToHashSet();
                previous = Rebased(previous, changes, target => target.Row is null || !known.Contains(target.Row) || now.Contains(target.Row));
            }
            else if (personal?.Evidence is { } evidence)
            {
                var (before, after) = (rows.ToHashSet(), changes.ToHashSet());
                var (own, kept) = (evidence.PersonalResults.ToHashSet(), evidence.ProtectedPreviousResults.ToHashSet());
                previous = Rebased(previous, rows.Where(row => after.Contains(row) || !kept.Contains(row.Fingerprint))
                    .Concat(changes.Where(row => !before.Contains(row) && own.Contains(row.Fingerprint))).ToArray());
            }
        }
        NotificationSourceState State(string kind) => availability?.GetValueOrDefault(kind) ??
            (kind == "changes" ? changes is null ? NotificationSourceState.Unavailable : NotificationSourceState.Available
                : specialDigests.ContainsKey(kind) ? NotificationSourceState.Available : NotificationSourceState.Unavailable);
        var pending = new Dictionary<string, PendingNotice>(previous.Pending ?? new Dictionary<string, PendingNotice>());
        var specials = new Dictionary<string, string>(previous.SpecialDigests ?? new Dictionary<string, string>());
        if (pending.TryGetValue("changes", out var notice))
        {
            // Older saved notices lack the targets needed to determine whether a retry
            // is still relevant. Keep the baseline, but safely discard those notices.
            var targets = EligibleTargets(notice.ChangeTargets ?? [], today, classes);
            if (changes is not null) targets = VisibleTargets(targets, changes, scope);
            if (!notifyChanges || State("changes") == NotificationSourceState.Absent || targets.Count == 0
                || State("changes") == NotificationSourceState.Available && changes is not null && (previous.Changes is null || (notice.Revision ?? notice.Fingerprint) != ChangeRevision(previous.Changes))) pending.Remove("changes");
            else pending["changes"] = notice with { Count = Count(targets), ChangeTargets = targets };
        }
        if (State("changes") == NotificationSourceState.Available && changes is not null)
        {
            var targets = VisibleTargets(ChangedTargets(previous.Changes, changes, today, classes, previous.Rules), changes, scope);
            if (notifyChanges && targets.Count > 0)
            {
                // Collect unsent slots across updates, counting a repeatedly changed slot once.
                var retained = pending.GetValueOrDefault("changes")?.ChangeTargets ?? [];
                targets = VisibleTargets(EligibleTargets(retained.Concat(targets), today, classes), changes, scope);
                pending["changes"] = new(Guid.NewGuid().ToString("N"), Count(targets), targets, ChangeRevision(changes));
            }
            else if (pending.TryGetValue("changes", out var retained))
            {
                // Unrelated edits advance the validation baseline without changing
                // the OS tag for a notice that may already have been accepted.
                pending["changes"] = retained with { Revision = ChangeRevision(changes) };
            }
        }
        foreach (var kind in new[] { "exam", "examReturn" })
            if (State(kind) == NotificationSourceState.Absent) { pending.Remove(kind); specials.Remove(kind); }
        foreach (var pair in specialDigests)
        {
            if (State(pair.Key) != NotificationSourceState.Available) continue;
            if (notifySpecials && specials.TryGetValue(pair.Key, out var old) && old != pair.Value) pending[pair.Key] = new(Guid.NewGuid().ToString("N"), 1, Revision: pair.Value);
            else if (pending.TryGetValue(pair.Key, out var waiting) && (waiting.Revision ?? waiting.Fingerprint) != pair.Value) pending.Remove(pair.Key);
            specials[pair.Key] = pair.Value;
        }
        if (!notifyChanges) pending.Remove("changes");
        if (!notifySpecials) { pending.Remove("exam"); pending.Remove("examReturn"); }
        return previous with { Changes = State("changes") == NotificationSourceState.Absent ? null : changes ?? previous.Changes, SpecialDigests = specials, Pending = pending,
            Source = State("changes") == NotificationSourceState.Absent ? null : changes is null ? previous.Source : source ?? previous.Source,
            Rules = State("changes") == NotificationSourceState.Absent ? null : changes is null ? previous.Rules : scope?.Rules ?? previous.Rules,
            ArtRevision = State("changes") == NotificationSourceState.Absent ? "" : changes is null ? previous.ArtRevision : scope?.ArtRevision ?? previous.ArtRevision };
    }

    // A parse failure advances the file comparison only. The last readable rows still anchor ordinary updates.
    public static NotificationBaseline NoteUnreadable(NotificationBaseline previous, NotificationBaseline next,
        string kind, NotificationSourceState state, string? digest, IReadOnlyList<ChangeUnresolvedTargets>? rows,
        IReadOnlySet<string> classes, DateOnly today, bool enabled)
    {
        var seen = new Dictionary<string, string>(next.SeenFiles ?? []);
        var pending = next.Pending?.ToDictionary(p => p.Key, p => p.Value) ?? [];
        var key = "unreadable." + kind;
        if (!enabled) pending.Remove(key);
        if (state == NotificationSourceState.Absent)
        {
            pending.Remove(key);
            seen.Remove(kind);
            if (kind == "changes") next = next with { SeenRows = null };
        }
        else if (!string.IsNullOrEmpty(digest))
        {
            var known = previous.SeenFiles?.GetValueOrDefault(kind)
                ?? (kind == "changes" ? previous.Source?.Digest : previous.SpecialDigests?.GetValueOrDefault(kind));
            var updated = !string.IsNullOrEmpty(known) && known != digest;
            var waiting = pending.GetValueOrDefault(key);
            seen[kind] = digest;
            if (state == NotificationSourceState.Available)
            {
                pending.Remove(key);
                if (kind == "changes")
                {
                    var old = (previous.SeenRows ?? []).ToHashSet();
                    var unsent = (waiting?.WaitingRows ?? []).ToHashSet();
                    var current = new HashSet<string>();
                    var relevant = new HashSet<string>();
                    foreach (var row in rows ?? [])
                    {
                        var id = Digest(string.Join('\0', row.Date, row.Period, row.Original));
                        current.Add(id);
                        if (enabled && (unsent.Contains(id) || updated && !old.Contains(id))
                            && SchoolDate.TryParse(row.Date, out var date) && date >= today && classes.Any(row.Scope.Includes))
                            relevant.Add(id);
                    }
                    next = next with { SeenRows = current.ToArray() };
                    if (relevant.Count > 0) pending[key] = new(digest, 1, WaitingRows: relevant.ToArray());
                }
            }
            else if (updated && enabled) pending[key] = new(digest, 1);
            else if (waiting?.Fingerprint != digest) pending.Remove(key);
        }
        return next with { SeenFiles = seen, Pending = pending };
    }
    public static string ChangeRevision(IReadOnlyList<ChangeFingerprint> changes) =>
        Digest(JsonSerializer.SerializeToUtf8Bytes(changes.Select(c => c.Fingerprint).Order(StringComparer.Ordinal)));
    public static string Digest(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    public static string Digest(string text) => Digest(Encoding.UTF8.GetBytes(text));
}
