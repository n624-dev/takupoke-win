using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Takupoke.Core;
using Takupoke.Infrastructure.Parsing;
using Takupoke.Infrastructure.Storage;

namespace Takupoke.Infrastructure.Recovery;

/// <summary>
/// Proves a result against the printed page, independently of how it was built. A result can be shown, adopted or used
/// again only while this returns no error. The codes are fixed words and never contain text from the file.
/// </summary>
public static class RecoveryValidator
{
    public const int SchemaVersion = 3;
    public const int Version = 12;

    public static IReadOnlyList<string> Validate(RecoveryDocument document, RecoveryResult result, CancellationToken token = default) =>
        Validate(document, result, new RecoveryWork(token));
    internal static IReadOnlyList<string> Validate(RecoveryDocument document, RecoveryResult result, RecoveryWork work) =>
        new Check(document, result, null, work).Run();
    /// <summary>Checks the table alone, before any lesson is taken from it.</summary>
    internal static IReadOnlyList<string> InputErrors(RecoveryDocument document, IReadOnlySet<string> unresolved, RecoveryWork work) =>
        new Check(document, new(document.PdfHash, document.Kind, document.SchoolYear, document.Term,
            [.. document.Cells.Select(c => new RecoveredCell(c.Id, RecoveryValueState.Missing, []))], RecoveryMetadata.Rules), unresolved, work).Run();

    public static string Fingerprint<T>(T value) => Convert.ToHexStringLower(SHA256.HashData(DataCodec.Encode(value)));
    public static RecoveryAcceptance Accept(RecoveryDocument document, RecoveryResult result, DateTimeOffset at) =>
        new(document.PdfHash, Fingerprint(result), Fingerprint(document), result.Metadata, at);
    /// <summary>An adoption stays valid only for the same file, unchanged saved data and the present checks.</summary>
    public static bool CanReuse(RecoveryAdopted adopted, string hash, CancellationToken token = default) =>
        Verified(adopted, hash, false, token);

    // A previous result may still be shown during migration. It cannot become
    // the current result without passing the version check as well.
    internal static bool Verified(RecoveryAdopted adopted, string hash, bool previous, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var (document, result, acceptance) = adopted;
        if (document is null || result is null || acceptance is null || !previous && result.Metadata != RecoveryMetadata.Rules
            || document.PdfHash != hash || acceptance.PdfHash != hash || acceptance.Metadata != result.Metadata
            || acceptance.ResultHash != Fingerprint(result) || acceptance.ScopeHash != Fingerprint(document)) return false;
        try { return Validate(document, result, token).All(code => previous && code == "versions"); }
        catch (RecoveryException) { return false; }
    }

    private sealed class Check(RecoveryDocument doc, RecoveryResult result, IReadOnlySet<string>? unresolved, RecoveryWork work)
    {
        private const string Clock = @"\A(?:[01][0-9]|2[0-3]):[0-5][0-9]〜(?:[01][0-9]|2[0-3]):[0-5][0-9]\z";
        private readonly List<string> _errors = [];
        private readonly int _periods = doc.Kind == RecoveryKind.Exam ? 6 : 8;
        private readonly string[] _days = doc.ClockDays();
        private readonly HashSet<string> _times = [.. doc.TimeEvidence], _notes = [.. doc.NormalTimeNoteEvidence];
        private RecoverySourceIndex _index = null!;
        private Dictionary<int, HashSet<string>> _periodIds = [];
        private Dictionary<int, List<RecoveryCell>> _pageCells = [];
        private bool _noteValid;

        private void Require(bool ok, string code) { work.Charge(); if (!ok && !_errors.Contains(code)) _errors.Add(code); }
        private static string Text(string value) => RecoveryText.Key(value);
        private static bool Same(IEnumerable<string> first, IEnumerable<string> second) => first.ToHashSet().SetEquals(second);
        private static bool Unique<T>(IReadOnlyCollection<T> values) => values.Distinct().Count() == values.Count;
        private bool At(string id, Func<RecoverySource, bool> accept) => _index.ById.TryGetValue(id, out var source) && accept(source);
        private int PageOf(string id) => _index.ById.TryGetValue(id, out var source) ? source.Page : 0;
        private string Original(IReadOnlyList<string> ids) => _index.Original(ids) ?? "";

        public IReadOnlyList<string> Run()
        {
            if (doc.SchoolYear is < 1900 or > 9998 || doc.Classes.Count is < 1 or > 64 || doc.Days.Count is < 1 or > 31 || doc.Cells.Count is < 1 or > 20000
                || doc.Sources.Count > 100000 || result.Cells.Count > 20000 || doc.Annotations.Count > 20000 || doc.ClockBindings.Count > 20000 || doc.ClockReplicas.Count > 20000
                || doc.Cells.Any(c => c.ClassParts is { Count: > 64 } || c.RoleScopes.Count > 12 || c.LessonBindings.Count > 4) || result.Cells.Any(c => c.Lessons.Count > 4)) return ["inputLimit"];
            if (result.Cells.SelectMany(c => c.Lessons).SelectMany(l => l.Fields).Any(f => f.Value.Length > 1024)) return ["fieldLimit"];
            ChargeReferences();
            _index = new(doc.Sources, work);
            _pageCells = doc.Cells.GroupBy(c => c.Page).ToDictionary(g => g.Key, g => g.ToList());
            _periodIds = Enumerable.Range(1, _periods).ToDictionary(p => p, p => (doc.PeriodEvidence.GetValueOrDefault(p) ?? []).ToHashSet());
            CheckIdentity(); CheckScope(); CheckHeadings(); CheckCoverage(); CheckPositions();
            if (doc.Kind == RecoveryKind.Timetable) Require(doc.ExplicitSpanTimeKeys is null, "clockScope"); else CheckClocks();
            var recovered = new Dictionary<string, RecoveredCell>(); foreach (var cell in result.Cells) recovered[cell.CellId] = cell;
            foreach (var cell in doc.Cells)
            {
                CheckCell(cell);
                if (unresolved is null && recovered.TryGetValue(cell.Id, out var output)) CheckLessons(cell, output);
            }
            return _errors;
        }
        private void ChargeReferences()
        {
            work.Charge(doc.Cells.Sum(c => 1L + c.SourceIds.Count + c.Slots.Count + (c.ClassParts?.Sum(p => 1L + p.HeaderIds.Count) ?? 0L) + c.ClassHeaderIds.Count + c.DayHeaderIds.Count + c.PeriodHeaderIds.Count
                + c.RoleScopes.Sum(s => s.LabelSourceIds.Count) + c.LessonBindings.Sum(b => b.Subject.Count + b.Teacher.Count + b.Room.Count)));
            work.Charge(doc.DayEvidence.Values.Concat(doc.ClassEvidence.Values).Concat(doc.PeriodEvidence.Values).Concat(doc.ClockEvidence.Values).Sum(ids => 1L + ids.Count)
                + doc.Annotations.Sum(a => 1L + a.SourceIds.Count) + doc.ClockBindings.Values.Concat(doc.ClockReplicas.Values.SelectMany(b => b)).Sum(b => 1L + b.PeriodHeaderIds.Count)
                + doc.YearEvidence.Count + doc.TermEvidence.Count + doc.TimeEvidence.Count + doc.NormalTimeNoteEvidence.Count + doc.CommonClockEvidence.Count);
            work.Charge(result.Cells.Sum(c => 1L + c.Lessons.Sum(l => l.Fields.Sum(f => f.Evidence.Count) + l.DateEvidence.Count + l.PeriodEvidence.Count)));
        }

        private void CheckIdentity()
        {
            Require(unresolved is null || unresolved.IsSubsetOf(doc.Cells.Where(c => !c.ConfirmedEmpty && c.SourceIds.Count > 0).Select(c => c.Id)), "unresolvedStructure");
            Require(Enum.IsDefined(doc.Kind), "documentKind");
            Require(Regex.IsMatch(doc.PdfHash, @"\A[a-f0-9]{64}\z") && result.PdfHash == doc.PdfHash, "sourceHash");
            Require(result.Kind == doc.Kind && result.SchoolYear == doc.SchoolYear && result.Term == doc.Term, "documentIdentity");
            Require(doc.Kind != RecoveryKind.Timetable || doc.Term is "前期" or "後期", "yearTerm");
            Require(result.Metadata == RecoveryMetadata.Rules, "versions");
        }
        private IEnumerable<RecoverySlot> Slots(IEnumerable<string> classes, IReadOnlyList<string> days) =>
            classes.SelectMany(cls => days.SelectMany(day => Enumerable.Range(1, _periods).Select(period => new RecoverySlot(cls, day, period))));
        private void CheckScope()
        {
            Require(Unique(doc.Classes) && doc.Classes.All(RecoveryText.KnownClasses.Contains) && Unique(doc.Days), "scope");
            if (doc.Kind == RecoveryKind.Return) Require(Same(doc.Classes, RecoveryText.SpecialClasses) && doc.Days.Count == 5, "specialScope");
            if (doc.Kind == RecoveryKind.Exam) Require(doc.Classes.All(RecoveryText.SpecialClasses.Contains), "specialScope");
            if (doc.Kind == RecoveryKind.Timetable) Require(_days.SequenceEqual(["1", "2", "3", "4", "5"]), "weekdays");
            else
                foreach (var day in doc.Days)
                    Require(DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                        && date >= new DateOnly(doc.SchoolYear, 4, 1) && date < new DateOnly(doc.SchoolYear + 1, 4, 1), "dates");
            RecoverySlot[] expected = [.. Slots(doc.Classes, doc.Days)];
            if (doc.Kind == RecoveryKind.Exam)
            {
                int[] pages = [.. doc.Sources.Select(s => s.Page).Distinct().Order()];
                Require(pages.Length <= 12 && pages.All(p => p is >= 1 and <= 12), "specialPages");
                bool On(Dictionary<string, List<string>> evidence, string key, int page) => evidence.TryGetValue(key, out var ids) && ids.Any(id => PageOf(id) == page);
                var output = new List<RecoverySlot>();
                foreach (var page in pages)
                {
                    string[] classes = [.. doc.Classes.Where(c => On(doc.ClassEvidence, c, page))], days = [.. doc.Days.Where(d => On(doc.DayEvidence, d, page))];
                    Require(classes.Length > 0 && days.Length > 0, "specialPageScope");
                    output.AddRange(Slots(classes, days));
                }
                expected = [.. output];
            }
            var required = expected.ToHashSet(); RecoverySlot[] slots = [.. doc.Cells.SelectMany(c => c.Slots)];
            Require(required.Count == expected.Length, "duplicatePageScope");
            Require(doc.RequiredSlots.Count == required.Count && required.SetEquals(doc.RequiredSlots), "requiredScope");
            Require(required.SetEquals(slots) && (doc.Cells.Any(c => c.ClassParts is not null)
                ? doc.Kind == RecoveryKind.Timetable && CompleteParts() : slots.Length == required.Count), "coverage");
            Require(Unique([.. doc.Cells.Select(c => c.Id)]) && _index.ById.Count == doc.Sources.Count, "duplicateIds");
            Require(Unique([.. result.Cells.Select(c => c.CellId)]), "duplicateCells");
            Require(Same(result.Cells.Select(c => c.CellId), doc.Cells.Select(c => c.Id)), "resultCoverage");
        }

        // A shared cell owns its text once. Repeated slots are legal only
        // for contiguous physical parts of the same proven column and class.
        private bool CompleteParts()
        {
            foreach (var group in doc.Cells.SelectMany(cell => cell.Slots.Select(slot => (Slot: slot, Cell: cell))).GroupBy(pair => pair.Slot))
            {
                var cells = group.Select(p => p.Cell).OrderBy(c => c.Box.Y).ToArray();
                if (cells.Length == 1 && cells[0].ClassParts is null) continue;
                var previous = cells[0].Box.Y;
                foreach (var cell in cells)
                {
                    work.Charge(1 + (cell.ClassParts?.Count ?? 0));
                    var part = cell.ClassParts?.FirstOrDefault(p => p.ClassName == group.Key.ClassName);
                    if (part is null || cell.Page != cells[0].Page || part.Top != cells[0].Box.Y
                        || Math.Abs(part.Bottom - cells[^1].Box.Bottom) > 0.001 || Math.Abs(previous - cell.Box.Y) > 0.001
                        || !cell.PeriodRegions.TryGetValue(group.Key.Period, out var region)
                        || region != cells[0].PeriodRegions.GetValueOrDefault(group.Key.Period)) return false;
                    previous = cell.Box.Bottom;
                }
            }
            return true;
        }

        /// <summary>Different, existing and allowed sources whose text is the given value.</summary>
        private bool Evidence(IReadOnlyList<string> ids, IReadOnlyCollection<string>? allowed = null, string? value = null)
        {
            work.Charge(ids.Count + (allowed is HashSet<string> ? 0 : allowed?.Count ?? 0));
            if (ids.Count == 0 || !Unique(ids) || ids.Any(id => !_index.ById.ContainsKey(id))) return false;
            if (allowed is not null) { var set = allowed as HashSet<string> ?? [.. allowed]; if (!ids.All(set.Contains)) return false; }
            return value is null || Text(value).Length > 0 && Text(Original(ids)) == Text(value);
        }
        private bool Ordered(IReadOnlyList<string> ids)
        {
            work.Charge(ids.Count);
            return ids.All(_index.Order.ContainsKey) && ids.Zip(ids.Skip(1)).All(p => _index.Order[p.First] < _index.Order[p.Second]);
        }
        private bool Heading(IReadOnlyList<string> ids, IReadOnlyCollection<string>? allowed, IReadOnlyList<string> labels, bool each = true)
        {
            if (!Evidence(ids, allowed) || !Ordered(ids)) return false;
            string[] texts = [.. labels.Select(Text)];
            return texts.Contains(Text(Original(ids))) || each && ids.All(id => texts.Contains(Text(_index.ById[id].Text)));
        }
        /// <summary>A heading that is also printed directly above or to the left of what it names.</summary>
        private bool Heading(IReadOnlyList<string> ids, IReadOnlyCollection<string>? allowed, IReadOnlyList<string> labels, int page, RecoveryBox box, RecoveryHeaderRegion? region)
        {
            if (!Heading(ids, allowed, labels, each: false) || region is null || region.Page != page || !region.Box.Valid) return false;
            var aligned = region.Axis == RecoveryHeaderAxis.Above ? region.Box.Bottom <= box.Y && region.Box.OverlapsColumns(box) : region.Box.Right <= box.X && region.Box.OverlapsRows(box);
            return aligned && ids.All(id => At(id, s => s.Page == region.Page && region.Box.Contains(s.Box)));
        }
        private static string[] PeriodLabels(int p) => [$"{p}", $"{p}限", $"{p}時限", $"{p}時限目", $"第{p}時限"];
        private static string[] ClassLabels(string name) =>
            [name, name.Replace('_', '-'), name.Replace("_", ""), .. name.StartsWith("AI_", StringComparison.Ordinal) ? [name[3..] + "年"] : Array.Empty<string>()];
        private string[] DayLabels(string day)
        {
            if (doc.Kind == RecoveryKind.Timetable) { var label = day is "1" or "2" or "3" or "4" or "5" ? "月火水木金"[day[0] - '1'].ToString() : "?"; return [label, label + "曜", label + "曜日"]; }
            if (!DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return [];
            static IEnumerable<string> Numbers(int value) => value < 10 ? [value.ToString(), $"0{value}"] : [value.ToString()];
            var labels = new List<string> { day, $"{date.Year}/{date.Month}/{date.Day}" };
            foreach (var month in Numbers(date.Month))
            foreach (var number in Numbers(date.Day))
            {
                var text = $"{month}月{number}日";
                labels.Add($"{month}/{number}"); labels.Add(text);
                if (doc.Kind != RecoveryKind.Exam) continue;
                var weekday = RecoveryText.WeekdayName(date);
                foreach (var suffix in new[] { weekday, weekday + "曜", weekday + "曜日" })
                    labels.AddRange([text + suffix, text + "(" + suffix + ")"]);
            }
            return [.. labels];
        }

        private void CheckHeadings()
        {
            Require(doc.Sources.All(s => s.Page > 0 && s.Box.Valid && s.Text.Length <= 4096), "sourceLimit");
            Require(Evidence(doc.YearEvidence), "yearEvidence");
            Require(Heading(doc.YearEvidence, null, [$"{doc.SchoolYear}年度", $"令和{doc.SchoolYear - 2018}年度"]), "yearEvidenceText");
            if (doc.Term is { } term) Require(Heading(doc.TermEvidence, null, [term]), "termEvidence");
            foreach (var cls in doc.Classes) Require(doc.ClassEvidence.TryGetValue(cls, out var ids) && Evidence(ids), "classEvidence");
            foreach (var day in doc.Days) Require(doc.DayEvidence.TryGetValue(day, out var ids) && Heading(ids, null, DayLabels(day)), "dayEvidence");
            for (var p = 1; p <= _periods; p++) Require(doc.PeriodEvidence.TryGetValue(p, out var ids) && Heading(ids, null, PeriodLabels(p)), "periodEvidence");
            _noteValid = NoteValid();
        }
        /// <summary>「…日の時間割は以下のとおり…日〜…日は通常の授業日どおりの授業時間」, naming exactly the printed days.</summary>
        private bool NoteValid()
        {
            if (doc.Kind != RecoveryKind.Return || !Evidence(doc.NormalTimeNoteEvidence) || _days.Length != 5) return false;
            var dates = new List<DateOnly>();
            foreach (var day in _days) { if (!DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return false; dates.Add(date); }
            if (dates[1].Month != dates[4].Month) return false;
            var expected = $"{dates[0].Month}月{dates[0].Day}日の時間割は以下のとおり{dates[1].Month}月{dates[1].Day}日〜{dates[4].Day}日は通常の授業日どおりの授業時間";
            return doc.NormalTimeNoteEvidence.GroupBy(PageOf).All(page => _pageCells.ContainsKey(page.Key)
                && PdfScheduleParser.ReturnNoteKey(Original([.. page])).Replace('~', '〜').Replace("です。", "").Replace("。", "") == expected);
        }

        private void CheckCoverage()
        {
            foreach (var cls in doc.Classes) Require(Same(doc.ClassEvidence.GetValueOrDefault(cls) ?? [], doc.Cells.Where(c => c.Slots.Any(slot => slot.ClassName == cls))
                .SelectMany(c => c.ClassParts?.FirstOrDefault(p => p.ClassName == cls)?.HeaderIds ?? c.ClassHeaderIds)), "classEvidence");
            foreach (var day in doc.Days) Require(Same(doc.DayEvidence.GetValueOrDefault(day) ?? [], doc.Cells.Where(c => c.Slots.Count > 0 && c.Slots[0].Day == day).SelectMany(c => c.DayHeaderIds)), "dayHeaderCoverage");
            var clocks = doc.ClockBindings.Where(p => (p.Value.SpanStart == p.Value.SpanEnd ? doc.Times : doc.SpanTimes).TryGetValue(p.Key, out var clock) && ClockBound(p.Value.Day, p.Value.SpanStart, p.Value.SpanEnd, clock))
                .SelectMany(p => (doc.ClockReplicas.GetValueOrDefault(p.Key) ?? []).Prepend(p.Value)).ToArray();
            for (var period = 1; period <= _periods; period++)
                Require(_periodIds[period].SetEquals(doc.Cells.Where(c => c.Slots.Any(s => s.Period == period)).SelectMany(c => c.PeriodHeaderIds).Where(_periodIds[period].Contains)
                    .Concat(clocks.Where(b => b.SpanStart == period && b.SpanEnd == period).SelectMany(b => b.PeriodHeaderIds))), "periodHeaderCoverage");
        }
        private void CheckPositions()
        {
            foreach (var cells in _pageCells.Values)
            {
                var active = new List<RecoveryCell>();
                foreach (var cell in cells.OrderBy(c => c.Box.X))
                {
                    work.Charge(active.Count * 2L + 2); active.RemoveAll(c => c.Box.Right <= cell.Box.X);
                    Require(!active.Any(c => c.Box.OverlapsRows(cell.Box)), "cellOverlap"); active.Add(cell);
                }
            }
            foreach (var note in doc.Annotations)
            {
                var cells = _pageCells.GetValueOrDefault(note.Page) ?? []; work.Charge(cells.Count + note.SourceIds.Count); var table = note.TableBox;
                Require(note.Page > 0 && note.Box.Valid && table.Valid && Evidence(note.SourceIds)
                    && (note.Box.Right <= table.X || note.Box.X >= table.Right || note.Box.Bottom <= table.Y || note.Box.Y >= table.Bottom)
                    && note.SourceIds.All(id => At(id, s => s.Page == note.Page && note.Box.Contains(s.Box))) && cells.All(c => table.Contains(c.Box)), "annotationEvidence");
            }
            var classified = doc.Cells.SelectMany(c => c.SourceIds.Concat(c.RoleScopes.SelectMany(s => s.LabelSourceIds))).Concat(doc.YearEvidence).Concat(doc.Term is null ? [] : doc.TermEvidence)
                .Concat(doc.Annotations.SelectMany(a => a.SourceIds)).Concat(doc.CommonClockEvidence)
                .Concat(doc.Classes.SelectMany(c => doc.ClassEvidence.GetValueOrDefault(c) ?? [])).Concat(doc.Days.SelectMany(d => doc.DayEvidence.GetValueOrDefault(d) ?? []))
                .Concat(_periodIds.Values.SelectMany(ids => ids)).ToHashSet();
            if (doc.Kind != RecoveryKind.Timetable)
                foreach (var key in doc.Times.Keys.Union(doc.SpanTimes.Keys))
                {
                    classified.UnionWith(doc.ClockEvidence.GetValueOrDefault(key) ?? []);
                    if (doc.ClockBindings.TryGetValue(key, out var binding)) classified.UnionWith(binding.PeriodHeaderIds);
                    classified.UnionWith((doc.ClockReplicas.GetValueOrDefault(key) ?? []).SelectMany(b => b.PeriodHeaderIds));
                }
            if (doc.Kind == RecoveryKind.Return) classified.UnionWith(doc.NormalTimeNoteEvidence);
            Require(classified.SetEquals(_index.ById.Keys), "unclassifiedSource");
        }

        private static string? PrintedClock(string raw)
        {
            var match = Regex.Match(Text(raw).Replace('~', '〜'), @"\A([0-9]{1,2}):([0-9]{1,2})〜([0-9]{1,2}):([0-9]{1,2})\z");
            if (!match.Success) return null;
            int[] n = [.. match.Groups.Values.Skip(1).Select(g => int.Parse(g.Value, CultureInfo.InvariantCulture))];
            return n[0] > 23 || n[2] > 23 || n[1] > 59 || n[3] > 59 ? null : FormattableString.Invariant($"{n[0]:00}:{n[1]:00}〜{n[2]:00}:{n[3]:00}");
        }
        private static string NormalClock(int first, int last) => ScheduleTimes.Normal[first].Start + "〜" + ScheduleTimes.Normal[last].End;
        /// <summary>A return day after the first, which the printed note gives its ordinary time.</summary>
        private bool NormalClockBound(string day, int period, string clock) => doc.Kind == RecoveryKind.Return && day != _days[0] && _noteValid
            && clock == NormalClock(period, period) && Evidence(doc.ClockEvidence.GetValueOrDefault($"{day}:{period}") ?? [], _notes);
        /// <summary>The clock is printed beside its own period label, under the heading of the chart, on every page that repeats it.</summary>
        private bool ClockBound(string day, int first, int last, string clock)
        {
            if (first < 1 || last > _periods || first > last) return false;
            var key = first == last ? $"{day}:{first}" : $"{day}:{first}-{last}"; IReadOnlyList<string> ids = doc.ClockEvidence.GetValueOrDefault(key) ?? [];
            if (!doc.ClockBindings.TryGetValue(key, out var primary)) return false;
            var replicas = doc.ClockReplicas.GetValueOrDefault(key) ?? [];
            if (primary.DerivedSpan)
            {
                string firstKey = $"{day}:{first}", lastKey = $"{day}:{last}";
                return first < last && Evidence(ids) && ids.All(id => _times.Contains(id) || _notes.Contains(id)) && primary.Day == day && primary.SpanStart == first && primary.SpanEnd == last
                    && primary.PeriodHeaderIds.Count == 0 && !primary.CommonScope && replicas.Count == 0
                    && doc.Times.TryGetValue(firstKey, out var start) && doc.Times.TryGetValue(lastKey, out var end) && start.Split('〜')[0] + "〜" + end.Split('〜')[^1] == clock
                    && Same(ids, (doc.ClockEvidence.GetValueOrDefault(firstKey) ?? []).Concat(doc.ClockEvidence.GetValueOrDefault(lastKey) ?? []).Where(id => PageOf(id) == primary.Page))
                    && ids.All(id => At(id, s => s.Page == primary.Page && primary.Box.Contains(s.Box)))
                    && (ClockBound(day, first, first, start) || NormalClockBound(day, first, start)) && (ClockBound(day, last, last, end) || NormalClockBound(day, last, end));
            }
            if (!Evidence(ids, _times)) return false;
            RecoveryClockBinding[] bindings = [primary, .. replicas];
            if (!Unique([.. bindings.Select(b => b.Page)]) || ids.Any(id => bindings.All(b => b.Page != PageOf(id)))) return false;
            return bindings.All(b => PrintedBinding(b, day, first, last, clock, [.. ids.Where(id => PageOf(id) == b.Page)]));
        }
        private bool PrintedBinding(RecoveryClockBinding b, string day, int first, int last, string clock, string[] ids)
        {
            var parts = clock.Split('〜');
            string[] labels = first == last ? PeriodLabels(first) : [$"{first}・{last}時限連続", $"{first}〜{last}時限連続", $"{first}〜{last}限", $"{first}-{last}限"];
            string[] heading = [.. doc.CommonClockEvidence.Where(id => PageOf(id) == b.Page)];
            if (b.Day != day || b.SpanStart != first || b.SpanEnd != last || b.Page <= 0 || !b.Box.Valid || !b.CommonScope || !Evidence(ids, _times)
                || PrintedClock(Original(ids)) != clock || !ids.All(id => At(id, s => b.Box.Contains(s.Box))) || parts.Length != 2 || string.CompareOrdinal(parts[0], parts[1]) >= 0
                || !Heading(b.PeriodHeaderIds, first == last ? _periodIds[first] : null, labels, b.Page, b.Box, b.PeriodRegion)
                || !doc.CommonClockRegions.TryGetValue(b.Page, out var region) || region.Page != b.Page || region.Axis != RecoveryHeaderAxis.Above || region.Box.Bottom > b.Box.Y
                || !Evidence(heading) || !heading.All(id => At(id, s => region.Box.Contains(s.Box)))) return false;
            if (doc.Kind == RecoveryKind.Exam)
                return Heading(heading, null, ["試験時間割", "試験時間", "試験時刻"]) && Same((_pageCells.GetValueOrDefault(b.Page) ?? []).SelectMany(c => c.Slots.Select(s => s.Day)),
                    doc.Days.Where(d => (doc.DayEvidence.GetValueOrDefault(d) ?? []).Any(id => PageOf(id) == b.Page)));
            return doc.Kind == RecoveryKind.Return && day == _days[0] && DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                && Heading(heading, null, [$"{date.Month}月{date.Day}日の時間割は以下のとおりです。", $"{date.Month}月{date.Day}日の時間割は以下のとおり"]);
        }

        private void CheckClocks()
        {
            var merged = doc.Cells.Where(c => c.Slots.Count > 1).Select(c => $"{c.Slots[0].Day}:{c.Slots.Min(s => s.Period)}-{c.Slots.Max(s => s.Period)}");
            var printed = doc.ExplicitSpanTimeKeys ?? []; var spans = merged.Concat(printed).ToHashSet(); var keys = doc.Times.Keys.Concat(spans).ToHashSet();
            Require(spans.SetEquals(doc.SpanTimes.Keys) && keys.SetEquals(doc.ClockEvidence.Keys) && doc.ClockBindings.Keys.All(keys.Contains) && doc.ClockReplicas.Keys.All(doc.ClockBindings.ContainsKey), "clockScope");
            Require(doc.ExplicitSpanTimeKeys is not null, "clockScope");
            CheckPrintedSpans(printed);
            Require(doc.ClockEvidence.Values.SelectMany(ids => ids).ToHashSet().IsSupersetOf(_times), "clockCoverage");
            Require(doc.Times.Count == doc.Days.Count * _periods && Evidence(doc.TimeEvidence), "times");
            foreach (var day in doc.Days)
            {
                var previous = "00:00";
                for (var p = 1; p <= _periods; p++)
                {
                    var key = $"{day}:{p}"; var clock = doc.Times.GetValueOrDefault(key) ?? ""; var valid = Regex.IsMatch(clock, Clock);
                    Require(valid, "clock");
                    var bound = ClockBound(day, p, p, clock);
                    Require(bound || NormalClockBound(day, p, clock), "clockEvidence");
                    Require(bound || !doc.ClockBindings.ContainsKey(key), "clockBinding");
                    if (doc.Kind == RecoveryKind.Return && day != _days[0]) Require(_noteValid && clock == NormalClock(p, p), "normalTimeCondition");
                    if (!valid) continue;
                    Require(string.CompareOrdinal(clock[..5], previous) >= 0 && string.CompareOrdinal(clock[6..], clock[..5]) > 0, "clockOrder"); previous = clock[6..];
                }
            }
            if (doc.Kind == RecoveryKind.Return) Require(_noteValid, "normalTimeNote");
        }
        private void CheckPrintedSpans(IReadOnlyList<string> printed)
        {
            Require(Unique(printed) && printed.SequenceEqual(printed.Order(StringComparer.Ordinal)), "explicitSpanScope");
            var eligible = doc.Kind == RecoveryKind.Exam ? doc.Days : _days.Take(1).ToArray();
            var pages = doc.Cells.Where(c => c.Slots.Count > 0).ToLookup(c => c.Slots[0].Day, c => c.Page);
            var found = new List<(string Range, string Day, string Time)>();
            foreach (var key in printed)
            {
                work.Charge();
                if (!doc.SpanTimes.TryGetValue(key, out var time) || !doc.ClockBindings.TryGetValue(key, out var primary) || !eligible.Contains(primary.Day) || primary.SpanStart >= primary.SpanEnd)
                { Require(false, "explicitSpanBinding"); continue; }
                var range = $"{primary.SpanStart}-{primary.SpanEnd}"; RecoveryClockBinding[] bindings = [primary, .. doc.ClockReplicas.GetValueOrDefault(key) ?? []];
                Require(key == $"{primary.Day}:{range}" && bindings.All(b => b.CommonScope && !b.DerivedSpan) && bindings.Select(b => b.Page).ToHashSet().SetEquals(pages[primary.Day])
                    && ClockBound(primary.Day, primary.SpanStart, primary.SpanEnd, time), "explicitSpanBinding");
                found.Add((range, primary.Day, time));
            }
            Require(found.GroupBy(f => f.Range).All(g => Same(g.Select(f => f.Day), eligible) && g.Select(f => f.Time).Distinct().Count() == 1), "explicitSpanScope");
        }

        private void CheckCell(RecoveryCell cell)
        {
            var owned = _index.OfCell(cell.Id); work.Charge(cell.SourceIds.Count + owned.Count + 1); var ids = cell.SourceIds.ToHashSet();
            Require(ids.SetEquals(owned.Select(s => s.Id)), "sourceInventory");
            Require(_index.AllInside(cell.Page, cell.Box, s => s.CellId == cell.Id && ids.Contains(s.Id)), "unassignedCellText");
            Require(cell.Box.Valid && cell.Page > 0, "incompleteCell");
            Require(ids.Count == cell.SourceIds.Count && ids.All(id => At(id, s => s.CellId == cell.Id && s.Page == cell.Page && cell.Box.Contains(s.Box))), "sourcePosition");
            if (cell.Slots.Count > 0)
            {
                var slot = cell.Slots[0];
                if (cell.ClassParts is null)
                    Require(Heading(cell.ClassHeaderIds, doc.ClassEvidence.GetValueOrDefault(slot.ClassName) ?? [], ClassLabels(slot.ClassName), cell.Page, cell.Box, cell.ClassRegion), "classBinding");
                Require(Heading(cell.DayHeaderIds, doc.DayEvidence.GetValueOrDefault(slot.Day) ?? [], DayLabels(slot.Day), cell.Page, cell.Box, cell.DayRegion), "dayBinding");
                Require(cell.Slots.All(s => Heading(Members(cell.PeriodHeaderIds, s.Period), _periodIds.GetValueOrDefault(s.Period) ?? [], PeriodLabels(s.Period), cell.Page, cell.Box, cell.PeriodRegions.GetValueOrDefault(s.Period))), "periodBinding");
            }
            int[] periods = [.. cell.Slots.Select(s => s.Period).Distinct().Order()];
            if (cell.ClassParts is { } classes)
            {
                Require(doc.Kind == RecoveryKind.Timetable && classes.Count > 0 && cell.Slots.Count > 0
                    && classes[0].ClassName == cell.Slots[0].ClassName && classes[0].Region == cell.ClassRegion
                    && classes[0].HeaderIds.SequenceEqual(cell.ClassHeaderIds) && classes.Select(p => p.ClassName).Distinct().Count() == classes.Count
                    && cell.Slots.SequenceEqual(classes.SelectMany(p => periods.Select(period => new RecoverySlot(p.ClassName, cell.Slots[0].Day, period))))
                    && classes.All(p => double.IsFinite(p.Top) && double.IsFinite(p.Bottom) && p.Top < p.Bottom
                        && p.Region is { Axis: RecoveryHeaderAxis.Left } && Heading(p.HeaderIds, doc.ClassEvidence.GetValueOrDefault(p.ClassName) ?? [],
                            ClassLabels(p.ClassName), cell.Page, new(cell.Box.X, p.Top, cell.Box.Width, p.Bottom - p.Top), p.Region)), "classBinding");
            }
            else Require(cell.Slots.Count == periods.Length && cell.Slots.Select(s => (s.ClassName, s.Day)).Distinct().Count() == 1, "span");
            Require(periods.Length > 0 && periods.Zip(periods.Skip(1)).All(p => p.Second == p.First + 1), "span");
            if (doc.Kind != RecoveryKind.Timetable && periods.Length > 1)
            {
                var day = cell.Slots[0].Day; var known = doc.SpanTimes.TryGetValue($"{day}:{periods[0]}-{periods[^1]}", out var clock);
                Require(known && ClockBound(day, periods[0], periods[^1], clock!) && Regex.IsMatch(clock!, Clock), "spanTimeEvidence");
                if (doc.Kind == RecoveryKind.Return && day != _days[0])
                    Require(_noteValid && known && periods[0] >= 1 && periods[^1] <= 8 && clock == NormalClock(periods[0], periods[^1]), "normalSpanTimeCondition");
            }
            CheckBinding(cell, ids);
        }
        private string[] Members(IReadOnlyList<string> ids, int period)
        { work.Charge(ids.Count); return _periodIds.TryGetValue(period, out var allowed) ? [.. ids.Where(allowed.Contains)] : []; }

        private void CheckBinding(RecoveryCell cell, HashSet<string> sourceIds)
        {
            var incomplete = unresolved?.Contains(cell.Id) == true;
            string[] bound = [.. cell.LessonBindings.SelectMany(b => b.Subject.Concat(b.Teacher).Concat(b.Room))], labels = [.. cell.RoleScopes.SelectMany(s => s.LabelSourceIds)];
            if (cell.ParallelSeparators.Count > 0) CheckParallel(cell, sourceIds, bound);
            if (cell.BindingMode == RecoveryBindingMode.Fixed)
            {
                Require(!cell.LessonBindings.Any(b => RecoveryText.Roles.Any(role => RecoveryText.HasLabelPrefix(Original(b.Of(role))))), "unboundRoleLabel");
                Require(cell.RoleScopes.Count == 0 && (cell.ConfirmedEmpty ? cell.LessonBindings.Count == 0 : incomplete || cell.LessonBindings.Count == cell.ParallelCount && Unique(bound)
                    && Same(bound, sourceIds.Except(cell.ParallelSeparators.Values))), "lessonBinding");
            }
            else CheckRoleScopes(cell, sourceIds, labels, incomplete);
            var single = cell.BindingMode == RecoveryBindingMode.Fixed && cell.ParallelCount == 1 && cell.LessonBindings.Count == 1;
            var full = doc.Kind == RecoveryKind.Timetable && doc.Classes.Count == 17 && doc.Days.Count == 5 && doc.RequiredSlots.Count == 680;
            if (full && single && RecoveryText.Roles.All(role => cell.LessonBindings[0].Of(role).Count == 1))
            {
                RecoverySource[] rows = [.. bound.Where(_index.ById.ContainsKey).Select(id => _index.ById[id])];
                Require(rows.Length == 3 && rows.Zip(rows.Skip(1)).All(p => p.First.Box.Bottom < p.Second.Box.Y), "orderedRowEvidence");
            }
            if (cell.OrderedRows is { } proof)
            {
                work.Charge(proof.SourceIds.Count + proof.Rows.Sum(r => (long)r.Count) + 1);
                Require(proof.Version == 1 && full && Same(doc.Classes, RecoveryText.SpecialClasses) && !incomplete && single && !cell.ConfirmedEmpty && cell.Slots.Count == 1 && cell.ParallelSeparators.Count == 0
                    && cell.BlankFields.Count == 0 && proof.SourceIds.Count == 3 && proof.SourceIds.SequenceEqual(bound) && proof.SourceIds.SequenceEqual(cell.SourceIds), "orderedRowContract");
                RecoverySource[] rows = [.. proof.SourceIds.Where(_index.ById.ContainsKey).Select(id => _index.ById[id])];
                Require(rows.Length == 3 && proof.Rows.Count == 3 && rows.All(s => !string.IsNullOrWhiteSpace(s.Text) && !RecoveryText.HasLabelPrefix(s.Text) && s.Text.IndexOfAny(['・', '･', '/', '／']) < 0
                        && s.CellId == cell.Id && s.Page == cell.Page && cell.Box.Contains(s.Box))
                    && rows.Zip(rows.Skip(1)).All(p => p.First.Box.Bottom < p.Second.Box.Y) && proof.Rows.Zip(rows).All(p => RecoveryRowProof.SingleRow(p.First, p.Second)), "orderedRowEvidence");
            }
            if (incomplete || cell.ConfirmedEmpty) return;
            // Two roles that each name two people or rooms cannot be one lesson.
            var excluded = labels.ToHashSet();
            var lessons = cell.BindingMode == RecoveryBindingMode.Fixed ? cell.LessonBindings.Select(b => RecoveryText.Roles.Select(role => Original(b.Of(role))))
                : Enumerable.Range(0, Math.Clamp(cell.ParallelCount, 0, 4)).Select(lesson => RecoveryText.Roles.Select(role =>
                {
                    var scope = cell.RoleScopes.FirstOrDefault(s => s.LessonIndex == lesson && s.Role == role); var owned = _index.OfCell(cell.Id); work.Charge(cell.RoleScopes.Count + owned.Count + 1);
                    return Original([.. owned.Where(s => !excluded.Contains(s.Id) && scope?.Box.Contains(s.Box) == true).Select(s => s.Id)]);
                }));
            foreach (var values in lessons) Require(values.Count(v => RecoveryText.Parts(v).Length > 1) < 2, "parallelLessons");
        }
        private void CheckParallel(RecoveryCell cell, HashSet<string> sourceIds, string[] bound)
        {
            Require(cell.BindingMode == RecoveryBindingMode.Fixed && cell.ParallelCount == 2 && cell.LessonBindings.Count == 2 && cell.ParallelSeparators.Count == 3 && cell.ParallelSeparators.Values.Distinct().Count() == 3, "parallelEvidence");
            if (cell.LessonBindings.Count != 2) return;
            foreach (var role in RecoveryText.Roles)
            {
                if (!cell.ParallelSeparators.TryGetValue(role, out var id) || !_index.ById.TryGetValue(id, out var mark)) { Require(false, "parallelEvidence"); continue; }
                bool Row(RecoverySource s) => Math.Abs(s.Box.Y + s.Box.Height / 2 - mark.Box.Y - mark.Box.Height / 2) <= 2;
                Require(mark.Text is "・" or "･" && sourceIds.Contains(id) && !bound.Contains(id) && cell.LessonBindings[0].Of(role).All(left => At(left, s => s.Box.Right <= mark.Box.X && Row(s)))
                    && cell.LessonBindings[1].Of(role).All(right => At(right, s => s.Box.X >= mark.Box.Right && Row(s))), "parallelEvidence");
            }
        }
        private void CheckRoleScopes(RecoveryCell cell, HashSet<string> sourceIds, string[] labels, bool incomplete)
        {
            var scopes = cell.RoleScopes; (int, RecoveryRole)[] keys = [.. scopes.Select(s => (s.LessonIndex, s.Role))];
            Require(cell.ParallelSeparators.Count == 0 && !cell.ConfirmedEmpty && cell.LessonBindings.Count == 0 && cell.ParallelCount is >= 1 and <= 4
                && (incomplete || scopes.Count == cell.ParallelCount * 3) && Unique(labels), "roleScope");
            Require(Unique(keys) && (incomplete || keys.ToHashSet().SetEquals(Enumerable.Range(0, Math.Clamp(cell.ParallelCount, 0, 4)).SelectMany(i => RecoveryText.Roles.Select(role => (i, role))))), "roleScope");
            var excluded = labels.ToHashSet();
            for (var i = 0; i < scopes.Count; i++)
            {
                var scope = scopes[i];
                Require(scope.Page == cell.Page && cell.Box.Contains(scope.Box) && scope.LabelSourceIds.All(sourceIds.Contains) && cell.Box.Contains(scope.LabelRegion.Box)
                    && Heading(scope.LabelSourceIds, sourceIds, [.. RecoveryText.LabelsOf(scope.Role).SelectMany(l => new[] { l, l + ":" })], cell.Page, scope.Box, scope.LabelRegion), "roleEvidence");
                Require(!scope.EmptyVerified || !cell.SourceIds.Any(id => !excluded.Contains(id) && At(id, s => scope.Box.Contains(s.Box))), "falseBlankField");
                Require(!scopes.Take(i).Any(s => s.Box.OverlapsColumns(scope.Box) && s.Box.OverlapsRows(scope.Box)), "roleScopeOverlap");
            }
        }

        private void CheckLessons(RecoveryCell cell, RecoveredCell output)
        {
            if (output.State == RecoveryValueState.Empty) { Require(cell.ConfirmedEmpty && cell.SourceIds.Count == 0 && output.Lessons.Count == 0, "falseEmpty"); return; }
            Require(!cell.ConfirmedEmpty && output.State == RecoveryValueState.Present && cell.ParallelCount is >= 1 and <= 4 && output.Lessons.Count == cell.ParallelCount, "cellState");
            var labels = cell.RoleScopes.SelectMany(s => s.LabelSourceIds).ToHashSet(); string[] body = [.. cell.SourceIds.Where(id => !labels.Contains(id))];
            for (var lesson = 0; lesson < output.Lessons.Count; lesson++)
            {
                foreach (var (role, field) in RecoveryText.Roles.Zip(output.Lessons[lesson].Fields)) CheckField(cell, lesson, role, field, body);
                Require(cell.Slots.Count > 0 && doc.DayEvidence.ContainsKey(cell.Slots[0].Day) && Evidence(output.Lessons[lesson].DateEvidence, cell.DayHeaderIds), "lessonDateEvidence");
                Require(Evidence(output.Lessons[lesson].PeriodEvidence, cell.PeriodHeaderIds) && cell.Slots.All(s => Members(output.Lessons[lesson].PeriodEvidence, s.Period).Length > 0), "lessonPeriodEvidence");
                Require(!output.Lessons.Take(lesson).Any(output.Lessons[lesson].Same), "parallelDuplicate");
            }
            if (cell.BindingMode != RecoveryBindingMode.RoleProposal) return;
            string[] used = [.. output.Lessons.SelectMany(l => l.Fields).SelectMany(f => f.Evidence)];
            Require(Unique(used) && Same(used, body), "rolePartition");
        }
        private void CheckField(RecoveryCell cell, int lesson, RecoveryRole role, RecoveryField field, string[] body)
        {
            var empty = field.Value.Length == 0 && field.Evidence.Count == 0 && role != RecoveryRole.Subject;
            if (cell.BindingMode == RecoveryBindingMode.Fixed)
            {
                var ids = lesson < cell.LessonBindings.Count ? cell.LessonBindings[lesson].Of(role) : [];
                if (field.State == RecoveryValueState.Empty) Require(ids.Count == 0 && empty && cell.BlankFields.Contains(role), "falseBlankField");
                else Require(field.State == RecoveryValueState.Present && field.Evidence.SequenceEqual(ids) && Ordered(field.Evidence) && Evidence(field.Evidence, ids, field.Value), "fieldEvidence");
                return;
            }
            if (cell.RoleScopes.FirstOrDefault(s => s.LessonIndex == lesson && s.Role == role) is not { } scope) { Require(false, "roleScope"); return; }
            if (field.State == RecoveryValueState.Empty) Require(empty && scope.EmptyVerified, "falseBlankField");
            else Require(field.State == RecoveryValueState.Present && Ordered(field.Evidence) && Evidence(field.Evidence, body, field.Value) && field.Evidence.All(id => At(id, s => scope.Box.Contains(s.Box))), "fieldEvidence");
        }
    }
}
