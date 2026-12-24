using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Takupoke.Core;
using Takupoke.Infrastructure.Recovery;
using Takupoke.Infrastructure.Storage;
using Xunit;

namespace Takupoke.Integration.Tests;

/// <summary>Fictional pages the ordinary parser refuses, compared with the original app's rule-based recovery.</summary>
public sealed class RecoveryParityTests
{
    private static readonly string Digest = new('a', 64);
    private static readonly Lazy<Dictionary<string, JsonNode>> Reference = new(() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "ios-parity.json")))!["recovery"]!.AsArray().ToDictionary(n => n!["id"]!.GetValue<string>(), n => n!));

    public static TheoryData<string> Cases() => [.. Reference.Value.Keys];
    public static TheoryData<string> DamagedCases() => [.. Reference.Value.Where(p => p.Value["expected"]!["damaged"] is not null).Select(p => p.Key)];

    private static RecoveryKind Kind(JsonNode item) => item["kind"]!.GetValue<string>() switch { "timetable" => RecoveryKind.Timetable, "exam" => RecoveryKind.Exam, _ => RecoveryKind.Return };
    private static (RecoveryDocument Document, RecoveryResult Result) Read(JsonNode item) =>
        RecoveryRules.Recover([.. item["pages"]!.AsArray().Select(p => FictionalPdfPages.Page(p!))], Kind(item), Digest);

    [Theory]
    [MemberData(nameof(Cases))]
    public void ReadsOrRefusesAPageLikeTheOriginal(string id)
    {
        var item = Reference.Value[id]; var expected = item["expected"]!; var refusal = expected["error"]?.GetValue<string>();
        (RecoveryDocument Document, RecoveryResult Result) read;
        try { read = Read(item); }
        catch (RecoveryException error)
        {
            var actual = error.Code == RecoveryCode.Unresolved ? "unresolved" : $"{error.Code.ToString().ToLowerInvariant()} {error.Stage ?? "none"}";
            // Text outside the page: the original names the reading stage, this app the position itself.
            Assert.Equal(refusal ?? "accepted", actual == "unsupported P24" ? "unsupported P22" : actual);
            return;
        }
        Assert.Equal(refusal, "accepted" == (refusal ?? "accepted") ? refusal : "accepted");
        var (document, result) = read; var text = Text(document, result);
        if (Environment.GetEnvironmentVariable("RECOVERY_TEXT") is { Length: > 0 } folder) File.WriteAllText(Path.Combine(folder, id.Replace('/', '_') + ".txt"), text);
        Assert.Equal((expected["cells"]!.GetValue<int>(), expected["sources"]!.GetValue<int>()), (document.Cells.Count, document.Sources.Count));
        Assert.Equal(expected["hash"]!.GetValue<string>(), Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))));

        Assert.Equal(expected["periods"]!.AsArray().Select(p => p!.GetValue<bool>()), new[] { "2026-04-06", "2026-10-05" }.Select(day => RecoveryConversion.MatchesPeriod(document, SchoolDataPeriod.FromInstant(DateOnly.Parse(day, CultureInfo.InvariantCulture).AtJapanTime()))));
        if (expected["lessons"] is null) return;
        string[] Lines(string name) => [.. expected[name]!.AsArray().Select(n => n!.GetValue<string>())];
        if (document.Kind == RecoveryKind.Timetable)
        {
            var analysis = RecoveryConversion.Timetable(document, result);
            Assert.Equal(expected["term"]!.GetValue<string>(), analysis.Term);
            Assert.Equal(Lines("lessons"), analysis.Lessons.Select(l => $"{l.ClassName} {l.SourceClassName ?? "-"} {l.Weekday} {l.Period} {l.Page} [{l.SourceText.Replace('\n', '|')}]"));
            return;
        }
        static string Clock(TimeRange? time) => time is null ? "-" : time.Start + "〜" + time.End;
        var special = RecoveryConversion.Special(document, result);
        Assert.Equal(expected["dedicated"]!.GetValue<string>(), special.DedicatedTimeDate ?? "-");
        Assert.Equal(Lines("times"), special.PeriodTimes.OrderBy(p => p.Key).Select(p => $"{p.Key}={Clock(p.Value)}"));
        Assert.Equal(Lines("spans"), special.ConsecutiveTimes!.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={Clock(p.Value)}"));
        Assert.Equal(Lines("scopes"), special.Scopes!.Select(s => $"{s.Page} {string.Join(',', s.Classes)} {string.Join(',', s.Dates)}"));
        Assert.Equal(Lines("lessons"), special.Lessons.Select(l => $"{l.Date} {l.ClassName} {l.SourceClassName ?? "-"} {l.Period} {l.SpanStart}-{l.SpanEnd} {Clock(l.RecordedTime)} {l.Page} [{string.Join('|', l.Lines)}]"));
    }

    [Theory]
    [MemberData(nameof(DamagedCases))]
    public void RejectsEveryDamagedFactForTheSameReasons(string id)
    {
        var item = Reference.Value[id]; var (document, result) = Read(item); var expected = item["expected"]!["damaged"]!.AsObject(); var differences = new List<string>();
        Assert.Equal(expected.Select(p => p.Key).Order(StringComparer.Ordinal), Changes.Keys.Order(StringComparer.Ordinal));
        foreach (var (name, change) in Changes)
        {
            // The stored form is what is checked again later, so the change is made to a decoded copy.
            var damage = new Damage(DataCodec.Decode<RecoveryDocument>(DataCodec.Encode(document))!, DataCodec.Decode<RecoveryResult>(DataCodec.Encode(result))!);
            change(damage);
            var errors = string.Join(',', RecoveryValidator.Validate(damage.Document, damage.Result).Order(StringComparer.Ordinal));
            var original = string.Join(',', expected[name]!.AsArray().Select(e => e!.GetValue<string>()).Order(StringComparer.Ordinal));
            if (errors != original) differences.Add($"{name}: Swift [{original}], C# [{errors}]");
        }
        Assert.True(differences.Count == 0, string.Join("\n", differences));
    }

    private sealed class Damage(RecoveryDocument document, RecoveryResult result)
    {
        public RecoveryDocument Document = document; public RecoveryResult Result = result;
        public int Index => Document.Cells.ToList().FindIndex(c => !c.ConfirmedEmpty);
        public RecoveryCell Cell { get => Document.Cells[Index]; set => Document = Document with { Cells = Replace(Document.Cells, Index, value) }; }
        private int Output => Result.Cells.ToList().FindIndex(c => c.Lessons.Count > 0);
        public RecoveredCell Recovered { get => Result.Cells[Output]; set => Result = Result with { Cells = Replace(Result.Cells, Output, value) }; }
        public RecoveryLesson Lesson { get => Recovered.Lessons[0]; set => Recovered = Recovered with { Lessons = Replace(Recovered.Lessons, 0, value) }; }
        public int FirstSource => Document.Sources.ToList().FindIndex(s => s.Id == Cell.SourceIds[0]);
        public RecoverySource Source { get => Document.Sources[FirstSource]; set => Document = Document with { Sources = Replace(Document.Sources, FirstSource, value) }; }
        public string? First(Dictionary<string, string> clocks) => clocks.Keys.Order(StringComparer.Ordinal).FirstOrDefault();
        public string? Last(Dictionary<string, string> clocks) => clocks.Keys.Order(StringComparer.Ordinal).LastOrDefault();
    }
    private static IReadOnlyList<T> Replace<T>(IReadOnlyList<T> values, int index, T value) => [.. values.Take(index), value, .. values.Skip(index + 1)];
    private static IReadOnlyList<T> WithoutLast<T>(IReadOnlyList<T> values) => [.. values.SkipLast(1)];
    private static readonly RecoveryField None = new(RecoveryValueState.Empty, "", []);

    /// <summary>One damaged fact at a time, under the names of the exporter's mutations.</summary>
    private static readonly Dictionary<string, Action<Damage>> Changes = new()
    {
        ["none"] = _ => { },
        ["year"] = x => x.Document = x.Document with { SchoolYear = x.Document.SchoolYear + 1 },
        ["year-both"] = x => { x.Document = x.Document with { SchoolYear = x.Document.SchoolYear + 1 }; x.Result = x.Result with { SchoolYear = x.Result.SchoolYear + 1 }; },
        ["term"] = x => { x.Document = x.Document with { Term = "後期" }; x.Result = x.Result with { Term = "後期" }; },
        ["hash"] = x => x.Document = x.Document with { PdfHash = "A" },
        ["result-hash"] = x => x.Result = x.Result with { PdfHash = new('b', 64) },
        ["version"] = x => x.Result = x.Result with { Metadata = x.Result.Metadata with { ValidatorVersion = 8 } },
        ["class-removed"] = x => x.Document = x.Document with { Classes = WithoutLast(x.Document.Classes) },
        ["day-removed"] = x => x.Document = x.Document with { Days = WithoutLast(x.Document.Days) },
        ["slot-removed"] = x => x.Document = x.Document with { RequiredSlots = WithoutLast(x.Document.RequiredSlots) },
        ["cell-removed"] = x => { var id = x.Document.Cells[^1].Id; x.Document = x.Document with { Cells = WithoutLast(x.Document.Cells) }; x.Result = x.Result with { Cells = [.. x.Result.Cells.Where(c => c.CellId != id)] }; },
        ["cell-repeated"] = x => x.Document = x.Document with { Cells = [.. x.Document.Cells, x.Document.Cells[0]] },
        ["result-removed"] = x => x.Result = x.Result with { Cells = WithoutLast(x.Result.Cells) },
        ["result-repeated"] = x => x.Result = x.Result with { Cells = [.. x.Result.Cells, x.Result.Cells[0]] },
        ["source-text"] = x => x.Source = x.Source with { Text = "別" },
        ["source-moved"] = x => x.Source = x.Source with { Box = x.Source.Box with { X = 1 } },
        ["source-removed"] = x => { var id = x.Cell.SourceIds[0]; x.Document = x.Document with { Sources = [.. x.Document.Sources.Where(s => s.Id != id)] }; },
        ["source-owner"] = x => x.Source = x.Source with { CellId = "" },
        ["source-order"] = x => x.Document = x.Document with { Sources = [.. x.Document.Sources.Reverse()] },
        ["source-added"] = x => x.Document = x.Document with { Sources = [.. x.Document.Sources, new("new", "", 1, "架空", x.Document.Sources[0].Box)] },
        ["source-id"] = x => x.Document = x.Document with { Sources = [.. x.Document.Sources, x.Document.Sources[0]] },
        ["empty-false"] = x => x.Cell = x.Cell with { ConfirmedEmpty = true },
        ["empty-text"] = x => { var i = x.Document.Cells.ToList().FindIndex(c => c.ConfirmedEmpty); x.Result = x.Result with { Cells = Replace(x.Result.Cells, i, new(x.Document.Cells[i].Id, RecoveryValueState.Present, x.Recovered.Lessons)) }; },
        ["lesson-empty"] = x => x.Recovered = x.Recovered with { State = RecoveryValueState.Empty, Lessons = [] },
        ["lesson-text"] = x => x.Lesson = x.Lesson with { Subject = x.Lesson.Subject with { Value = "別" } },
        ["lesson-space"] = x => x.Lesson = x.Lesson with { Subject = x.Lesson.Subject with { Value = x.Lesson.Subject.Value + " " } },
        ["lesson-swapped"] = x => x.Lesson = x.Lesson with { Subject = x.Lesson.Teacher, Teacher = x.Lesson.Subject },
        ["lesson-room"] = x => x.Lesson = x.Lesson with { Room = None },
        ["lesson-repeated"] = x => x.Recovered = x.Recovered with { Lessons = [.. x.Recovered.Lessons, x.Recovered.Lessons[0]] },
        ["lesson-long"] = x => x.Lesson = x.Lesson with { Subject = x.Lesson.Subject with { Value = new('別', 1025) } },
        ["lesson-date"] = x => x.Lesson = x.Lesson with { DateEvidence = [] },
        ["lesson-period"] = x => x.Lesson = x.Lesson with { PeriodEvidence = x.Lesson.DateEvidence },
        ["cell-box"] = x => x.Cell = x.Cell with { Box = x.Cell.Box with { Width = x.Cell.Box.Width + 60 } },
        ["cell-page"] = x => x.Cell = x.Cell with { Page = 2 },
        ["cell-class"] = x => x.Cell = x.Cell with { ClassRegion = null },
        ["cell-day-region"] = x => x.Cell = x.Cell with { DayRegion = x.Cell.DayRegion! with { Box = x.Cell.DayRegion.Box with { X = x.Cell.DayRegion.Box.X + 9000 } } },
        ["cell-period"] = x => x.Cell = x.Cell with { PeriodHeaderIds = [] },
        ["cell-slot"] = x => x.Cell = x.Cell with { Slots = Replace(x.Cell.Slots, 0, x.Cell.Slots[0] with { Period = 7 }) },
        ["parallel-count"] = x => x.Cell = x.Cell with { ParallelCount = 2 },
        ["bindings-removed"] = x => x.Cell = x.Cell with { LessonBindings = [] },
        ["scope-removed"] = x => x.Cell = x.Cell with { RoleScopes = WithoutLast(x.Cell.RoleScopes) },
        ["scope-role"] = x => { if (x.Cell.RoleScopes.Count > 0) x.Cell = x.Cell with { RoleScopes = Replace(x.Cell.RoleScopes, 0, x.Cell.RoleScopes[0] with { Role = RecoveryRole.Room }) }; },
        ["scope-box"] = x => { if (x.Cell.RoleScopes.Count > 0) x.Cell = x.Cell with { RoleScopes = Replace(x.Cell.RoleScopes, 0, x.Cell.RoleScopes[0] with { Box = x.Cell.RoleScopes[1].Box }) }; },
        ["separator-removed"] = x => x.Cell.ParallelSeparators.Remove(RecoveryRole.Room),
        ["proof-version"] = x => { if (x.Cell.OrderedRows is { } proof) x.Cell = x.Cell with { OrderedRows = proof with { Version = 2 } }; },
        ["proof-row"] = x => { if (x.Cell.OrderedRows is { } proof) x.Cell = x.Cell with { OrderedRows = proof with { Rows = Replace(proof.Rows, 0, WithoutLast(proof.Rows[0])) } }; },
        ["year-evidence"] = x => x.Document = x.Document with { YearEvidence = [] },
        ["term-evidence"] = x => x.Document = x.Document with { TermEvidence = x.Document.YearEvidence },
        ["day-evidence"] = x => x.Document.DayEvidence[x.Document.Days[0]] = x.Document.DayEvidence[x.Document.Days[1]],
        ["class-evidence"] = x => x.Document.ClassEvidence.Remove(x.Document.Classes[0]),
        ["period-evidence"] = x => x.Document.PeriodEvidence[1] = x.Document.PeriodEvidence[2],
        ["annotation-removed"] = x => x.Document = x.Document with { Annotations = WithoutLast(x.Document.Annotations) },
        ["annotation-inside"] = x => { if (x.Document.Annotations.Count > 0) x.Document = x.Document with { Annotations = Replace(x.Document.Annotations, 0, x.Document.Annotations[0] with { Box = x.Document.Cells[0].Box }) }; },
        ["span-keys"] = x => x.Document = x.Document with { ExplicitSpanTimeKeys = ["x"] },
        ["time-changed"] = x => { if (x.First(x.Document.Times) is { } key) x.Document.Times[key] = "06:00〜06:30"; },
        ["time-removed"] = x => { if (x.Last(x.Document.Times) is { } key) x.Document.Times.Remove(key); },
        ["time-order"] = x => { if (x.First(x.Document.Times) is { } key) x.Document.Times[key] = "09:00〜08:00"; },
        ["clock-evidence"] = x => { if (x.First(x.Document.Times) is { } key) x.Document.ClockEvidence[key] = []; },
        ["clock-binding"] = x => { if (x.First(x.Document.Times) is { } key) x.Document.ClockBindings.Remove(key); },
        ["clock-day"] = x => { if (x.First(x.Document.Times) is { } key) x.Document.ClockBindings[key] = x.Document.ClockBindings[key] with { Day = "2026-04-09" }; },
        ["clock-region"] = x => x.Document.CommonClockRegions.Remove(1),
        ["span-time"] = x => { if (x.First(x.Document.SpanTimes) is { } key) x.Document.SpanTimes[key] = "06:00〜09:00"; },
        ["span-removed"] = x => { if (x.First(x.Document.SpanTimes) is { } key) x.Document.SpanTimes.Remove(key); },
        ["span-binding"] = x => { if (x.First(x.Document.SpanTimes) is { } key) x.Document.ClockBindings[key] = x.Document.ClockBindings[key] with { DerivedSpan = !x.Document.ClockBindings[key].DerivedSpan }; },
        ["note-removed"] = x => x.Document = x.Document with { NormalTimeNoteEvidence = [] },
        ["time-evidence"] = x => x.Document = x.Document with { TimeEvidence = [] },
        ["replica-removed"] = x => { if (x.Document.ClockReplicas.Keys.Order(StringComparer.Ordinal).FirstOrDefault() is { } key) x.Document.ClockReplicas.Remove(key); },
    };

    // The exporter's canonical text, rebuilt from this app's result.
    private static string Number(double value) => ((long)Math.Round(value * 1000, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture);
    private static string Box(RecoveryBox b) => string.Join(',', new[] { b.X, b.Y, b.Width, b.Height }.Select(Number));
    private static string Word<T>(T value) where T : struct, Enum { var text = value.ToString(); return char.ToLowerInvariant(text[0]) + text[1..]; }
    private static string Yes(bool value) => value ? "true" : "false";
    private static string Region(RecoveryHeaderRegion? r) => r is null ? "-" : $"{r.Page}/{Box(r.Box)}/{Word(r.Axis)}";
    private static string Ids(IEnumerable<string> ids) => string.Join(',', ids);
    private static string Clock(RecoveryClockBinding b) => $"{b.Page}/{Box(b.Box)}/{b.Day}/{b.SpanStart}-{b.SpanEnd}/{Ids(b.PeriodHeaderIds)}/{(b.DerivedSpan ? "-" : Region(b.PeriodRegion))}/{Yes(b.CommonScope)}/{Yes(b.DerivedSpan)}";
    private static string Text(RecoveryDocument d, RecoveryResult r)
    {
        var lines = new List<string> { $"D {Word(d.Kind)} {d.SchoolYear} {d.Term ?? "-"} {Ids(d.Classes)} {Ids(d.Days)} {d.RequiredSlots.Count}" };
        IEnumerable<KeyValuePair<string, T>> Sorted<T>(Dictionary<string, T> map) => map.OrderBy(p => p.Key, StringComparer.Ordinal);
        lines.AddRange(d.Sources.Select(s => $"S {s.Id} {s.CellId} {s.Page} [{s.Text}] {Box(s.Box)} {s.SourceLine ?? -1} {s.SourceOrder ?? -1}"));
        foreach (var c in d.Cells)
        {
            lines.Add($"C {c.Id} {c.Page} {Box(c.Box)} {string.Join(',', c.Slots.Select(s => $"{s.ClassName}/{s.Day}/{s.Period}"))} {Ids(c.SourceIds)} {Ids(c.BlankFields.Select(Word))} {Yes(c.ConfirmedEmpty)} {c.ParallelCount} {Word(c.BindingMode)}");
            lines.Add($"H {Ids(c.ClassHeaderIds)} {Ids(c.DayHeaderIds)} {Ids(c.PeriodHeaderIds)} {Region(c.ClassRegion)} {Region(c.DayRegion)} {string.Join(';', c.PeriodRegions.OrderBy(p => p.Key).Select(p => $"{p.Key}={Region(p.Value)}"))}");
            lines.AddRange(c.LessonBindings.Select(b => $"B {Ids(b.Subject)} {Ids(b.Teacher)} {Ids(b.Room)}"));
            lines.AddRange(c.RoleScopes.Select(s => $"L {s.LessonIndex} {Word(s.Role)} {s.Page} {Box(s.Box)} {Ids(s.LabelSourceIds)} {Region(s.LabelRegion)} {Yes(s.EmptyVerified)}"));
            lines.AddRange(c.ParallelSeparators.OrderBy(p => Word(p.Key), StringComparer.Ordinal).Select(p => $"P {Word(p.Key)}={p.Value}"));
            if (c.OrderedRows is { } proof) lines.Add($"O {proof.Version} {Ids(proof.SourceIds)} {string.Join('|', proof.Rows.Select(row => string.Join(';', row.Select(p => $"{p.Text}@{Box(p.Box)}/{p.SourceLine ?? -1}/{p.SourceOrder ?? -1}"))))}");
        }
        lines.Add($"Y {Ids(d.YearEvidence)} {Ids(d.TermEvidence)} {Ids(d.TimeEvidence)} {Ids(d.NormalTimeNoteEvidence)} {Ids(d.CommonClockEvidence)} {(d.ExplicitSpanTimeKeys is null ? "-" : Ids(d.ExplicitSpanTimeKeys))}");
        lines.AddRange(Sorted(d.DayEvidence).Select(p => $"day {p.Key}={Ids(p.Value)}")); lines.AddRange(Sorted(d.ClassEvidence).Select(p => $"class {p.Key}={Ids(p.Value)}"));
        lines.AddRange(d.PeriodEvidence.OrderBy(p => p.Key).Select(p => $"period {p.Key}={Ids(p.Value)}")); lines.AddRange(Sorted(d.ClockEvidence).Select(p => $"clock {p.Key}={Ids(p.Value)}"));
        lines.AddRange(Sorted(d.Times).Concat(Sorted(d.SpanTimes)).Select(p => $"T {p.Key}={p.Value}"));
        lines.AddRange(Sorted(d.ClockBindings).Select(p => $"K {p.Key}={Clock(p.Value)}")); lines.AddRange(Sorted(d.ClockReplicas).Select(p => $"M {p.Key}={string.Join(';', p.Value.Select(Clock))}"));
        lines.AddRange(d.CommonClockRegions.OrderBy(p => p.Key).Select(p => $"G {p.Key}={Region(p.Value)}"));
        lines.AddRange(d.Annotations.Select(a => $"A {a.Page} {Box(a.Box)} {Ids(a.SourceIds)} {Box(a.TableBox)}"));
        foreach (var c in r.Cells)
        {
            lines.Add($"R {c.CellId} {Word(c.State)}");
            lines.AddRange(c.Lessons.Select(l => $"{string.Join(' ', l.Fields.Select(f => $"{Word(f.State)}[{f.Value}]{Ids(f.Evidence)}"))} {Ids(l.DateEvidence)} {Ids(l.PeriodEvidence)}"));
        }
        return string.Join('\n', lines) + "\n";
    }
}
