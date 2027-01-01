using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Takupoke.Core;

public enum MaterialKind { Timetable, Changes, Exam, ExamReturn }
public enum ChangeRange { Today, Week, All }
public enum EventClassification { None, NoClass, WeekdayOverride, Supplementary, SchoolEventNoClass }

public sealed record LessonNames(string Subject, string Teacher = "", string Room = "",
    string? SubjectFullName = null, string? TeacherFullName = null, string? RoomFullName = null)
{
    public string DetailSubject => FullOrOriginal(SubjectFullName, Subject);
    public string DetailTeacher => FullOrOriginal(TeacherFullName, Teacher);
    public string DetailRoom => FullOrOriginal(RoomFullName, Room);
    private static string FullOrOriginal(string? full, string original) => string.IsNullOrWhiteSpace(full) ? original.Trim() : full.Trim();
}

public sealed record NormalLesson(string ClassName, int Weekday, int Period, LessonNames Names, string SourceText, int Page,
    string? SourceClassName = null);

/// <summary>A first-year row whose subject names exactly one department belongs to that department's class.</summary>
public static class ClassAssignment
{
    private static string Destination(string source, string subject)
    {
        if (!source.StartsWith("1_", StringComparison.Ordinal)) return source;
        var departments = ClassCatalog.Departments.Where(name =>
            System.Text.RegularExpressions.Regex.IsMatch(subject, $"(?<![A-Za-z]){name}(?![A-Za-z])")).ToArray();
        return departments.Length == 1 ? "1_" + departments[0] : source;
    }
    public static NormalLesson Assign(NormalLesson lesson)
    {
        var origin = lesson.SourceClassName ?? lesson.ClassName; var target = Destination(origin, lesson.Names.Subject);
        return lesson with { ClassName = target, SourceClassName = target == origin ? null : origin };
    }
    public static SpecialLesson Assign(SpecialLesson lesson)
    {
        var origin = lesson.SourceClassName ?? lesson.ClassName; var target = Destination(origin, lesson.Names.Subject);
        return lesson with { ClassName = target, SourceClassName = target == origin ? null : origin };
    }
}
public sealed record TimetableAnalysis(int SchoolYear, string? Term, IReadOnlyList<NormalLesson> Lessons)
{
    public RoomLegend? Legend { get; init; }
    public SchoolDateRange? ApplicableRange => Term switch
    {
        "前期" when SchoolYear is >= 1 and < 9999 => new(new(SchoolYear, 4, 1), new(SchoolYear, 10, 1)),
        "後期" when SchoolYear is >= 1 and < 9999 => new(new(SchoolYear, 10, 1), new(SchoolYear + 1, 4, 1)),
        _ => null
    };
}

/// <summary>The workbook's 「変更内容」. Kinds are never made from comparing subjects, teachers or rooms.</summary>
public enum ChangeKindValue { Cancellation, Makeup, Change, RoomChange, Unclassified }

public sealed record ScheduleChange(string ChangeDate, string ClassName, string Period, string BeforeSubject,
    string AfterSubject, string Teacher, string Room, string Note, string RawText, string CanonicalText, string? ChangeKind = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? OriginalRowKey { get; init; }
    public int? SourceRow { get; init; }
    public ChangeAllTargets? AllTargets { get; init; }
    public IReadOnlyList<string>? ExplicitTargets { get; init; }
    /// <summary>Set only from the second identical row on, so that a repeated row is a change of its own.</summary>
    public int? NotificationOccurrence { get; init; }
    public string? Reason { get; init; }
    public string? ReasonSource { get; init; }
    public string? RemainingNote { get; init; }
    public ChangeTimestamp? Updated { get; init; }
    public string? ReadableOriginal { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool PersonallyEdited { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool PersonalReason { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool PersonalUpdate { get; init; }
    public ChangeEditionProvenance? RetainedFrom { get; init; }
    public IReadOnlyList<int>? RetainedPeriods { get; init; }

    [JsonIgnore] public string DisplayClassName => ClassSelection.Canonical(ClassName);
    [JsonIgnore] public IReadOnlyList<string> SourceClasses => AllTargets?.Classes ?? ExplicitTargets ?? [DisplayClassName];
    [JsonIgnore] public bool HasMultipleTargets => AllTargets is not null || ExplicitTargets is not null;
    [JsonIgnore] public string OriginalForDisplay => ReadableOriginal ?? RawText;
    private static string KindText(string value) => value.Normalize(NormalizationForm.FormKC).Trim();
    private static bool IsUnclassified(string value) => value is "-" or "ー" or "−" or "―" or "‐" or "－";
    [JsonIgnore]
    public ChangeKindValue Kind => KindText(ChangeKind ?? Note) switch
    {
        "休講" => ChangeKindValue.Cancellation,
        "補講" => ChangeKindValue.Makeup,
        "教室変更" => ChangeKindValue.RoomChange,
        // Older saved results and other wording keep the previous meaning: a change.
        var value => IsUnclassified(value) ? ChangeKindValue.Unclassified : ChangeKindValue.Change
    };
    [JsonIgnore] public bool IsCancellation => Kind == ChangeKindValue.Cancellation;
    [JsonIgnore] public bool IsMakeup => Kind == ChangeKindValue.Makeup;
    [JsonIgnore] public bool IsRoomChange => Kind == ChangeKindValue.RoomChange;
    /// <summary>The kind as written; empty for a 「-」 row, which has no classification.</summary>
    [JsonIgnore]
    public string KindLabel => Kind switch
    {
        ChangeKindValue.Cancellation => "休講", ChangeKindValue.Makeup => "補講", ChangeKindValue.RoomChange => "教室変更",
        ChangeKindValue.Unclassified => "", _ => "変更"
    };
    [JsonIgnore] public string Heading => Tr(KindLabel.Length == 0 ? "授業・行事" : KindLabel);
    /// <summary>The three kinds that saved notification fingerprints distinguish.</summary>
    [JsonIgnore] public string NotificationKind => IsCancellation ? "休講" : IsMakeup ? "補講" : "変更";
    /// <summary>A note that only repeats the kind (the note falls back to 「変更内容」) is not shown again.</summary>
    [JsonIgnore]
    public string DisplayedNote
    {
        get
        {
            var note = RemainingNote ?? Note; var token = KindText(note);
            return token == KindText(ChangeKind ?? "") || token is "休講" or "補講" or "変更" or "教室変更" || IsUnclassified(token) ? "" : note;
        }
    }
    [JsonIgnore]
    public string DisplayPeriod => string.IsNullOrWhiteSpace(Period) && RetainedPeriods is not { Count: > 0 } ? Tr("記載なし")
        : DetailPeriods is { } periods ? Trf($"{string.Join(Tr("・"), periods.Order())}限")
        : Regex.IsMatch(Period.Trim(), "^[0-9]+$") ? Trf($"{Period.Trim()}限") : Period;
    [JsonIgnore] public int FirstPeriodNumber => DetailPeriods?.Min() ?? int.MaxValue;
    /// <summary>The affected periods; null when they cannot be read, so the row stays in the list only.</summary>
    [JsonIgnore]
    public IReadOnlyList<int>? DetailPeriods => RetainedPeriods is { } retained ? retained.Count == 0 ? null : retained : ParsePeriods(Period);

    public static IReadOnlyList<int>? ParsePeriods(string period)
    {
        var value = Regex.Replace(period.Normalize(NormalizationForm.FormKC).Replace('〜', '~').Replace('・', ',').Replace('、', ','), @"\s", "");
        if (value.Contains('~') && !value.Contains(','))
        {
            var bounds = value.Split('~');
            return bounds.Length == 2 && int.TryParse(bounds[0], NumberStyles.None, CultureInfo.InvariantCulture, out var first)
                && int.TryParse(bounds[1], NumberStyles.None, CultureInfo.InvariantCulture, out var last)
                && TimetablePeriods.Contains(first) && TimetablePeriods.Contains(last) && first < last
                ? Enumerable.Range(first, last - first + 1).ToArray() : null;
        }
        var result = new List<int>();
        foreach (var piece in value.Split(','))
        {
            if (!int.TryParse(Regex.Replace(piece, "(時限|限目|限)$", ""), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                || !TimetablePeriods.Contains(number) || result.Contains(number)) return null;
            result.Add(number);
        }
        return result;
    }
    /// <summary>Notations read since before 「・」 and 「限」 were supported keep their saved comparison form.</summary>
    public static string NotificationPeriod(string period) => period.Normalize(NormalizationForm.FormKC).IndexOfAny(['・', '、', '限']) >= 0
        ? period : ParsePeriods(period) is { } periods ? string.Join(",", periods) : period;

    /// <summary>One group per workbook row, however many classes the row was expanded to.</summary>
    public static IReadOnlyList<IReadOnlyList<ScheduleChange>> SourceRowGroups(IEnumerable<ScheduleChange> records)
    {
        var groups = new List<List<ScheduleChange>>();
        var indices = new Dictionary<(int, ChangeEditionProvenance?), int>();
        foreach (var record in records)
        {
            if (record.SourceRow is { } row && record.HasMultipleTargets)
            {
                if (indices.TryGetValue((row, record.RetainedFrom), out var index)) { groups[index].Add(record); continue; }
                indices[(row, record.RetainedFrom)] = groups.Count;
            }
            groups.Add([record]);
        }
        return groups;
    }
}

public sealed record SpecialLesson(string Date, string ClassName, int Period, int SpanStart, int SpanEnd,
    TimeRange? RecordedTime, IReadOnlyList<string> Lines, int Page, string? SourceClassName = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? NoteRoom { get; init; }
    [JsonIgnore] public string CellRoom => Lines.ElementAtOrDefault(2) ?? "";
    public LessonNames Names => new(Lines.ElementAtOrDefault(0) ?? "", Lines.ElementAtOrDefault(1) ?? "",
        CellRoom.Length > 0 ? CellRoom : NoteRoom ?? "");
}

public sealed record SpecialScope(int Page, IReadOnlyList<string> Classes, IReadOnlyList<string> Dates);

public sealed record SpecialAnalysis(MaterialKind Kind, int SchoolYear, IReadOnlyList<string> CoveredDates,
    IReadOnlyList<string> CoveredClasses, IReadOnlyDictionary<int, TimeRange> PeriodTimes, IReadOnlyList<SpecialLesson> Lessons, string? DedicatedTimeDate = null, IReadOnlyList<SpecialScope>? Scopes = null,
    IReadOnlyDictionary<string, TimeRange>? ConsecutiveTimes = null)
{
    public RoomLegend? Legend { get; init; }
    public bool ValidScopes()
    {
        if (Scopes is null || Scopes.Count is < 1 or > 12) return false;
        var pairs=new HashSet<(string Class,string Date)>();
        foreach(var scope in Scopes) {
            if(scope.Page is < 1 or > 12 || scope.Classes.Count is < 1 or > 64 || scope.Dates.Count is < 1 or > 31
                || scope.Classes.Distinct().Count()!=scope.Classes.Count || scope.Dates.Distinct().Count()!=scope.Dates.Count) return false;
            foreach(var cls in scope.Classes) {
                if(!System.Text.RegularExpressions.Regex.IsMatch(cls,"^(?:[1-5]_(?:[1-3]|[A-Z]{2})|AI_[12])$")) return false;
                foreach(var date in scope.Dates)
                    if(!SchoolDate.TryParse(date,out var day) || day.SchoolYear()!=SchoolYear || !pairs.Add((cls,date))) return false;
            }
        }
        return Scopes.SelectMany(s=>s.Classes).ToHashSet().SetEquals(CoveredClasses)
            && Scopes.SelectMany(s=>s.Dates).ToHashSet().SetEquals(CoveredDates)
            && Lessons.All(l => string.IsNullOrEmpty(l.NoteRoom) || Kind == MaterialKind.Exam && l.CellRoom.Length == 0 && l.NoteRoom.Length <= 80)
            && Lessons.All(l=>Scopes.Any(s=>s.Page==l.Page && s.Classes.Contains(l.SourceClassName ?? l.ClassName) && s.Dates.Contains(l.Date)));
    }
    public bool Applies(DateOnly day, string className) => Scopes is null ? CoveredDates.Contains(day.Iso()) && Covers(CoveredClasses, className)
        : Scopes.Any(scope => scope.Dates.Contains(day.Iso()) && Covers(scope.Classes, className));
    // A first-year table also decides the department classes its lessons can be assigned to.
    private static bool Covers(IReadOnlyList<string> classes, string className) => classes.Contains(className)
        || ClassCatalog.FirstYearDepartments.Contains(className) && classes.Any(name => name.StartsWith("1_", StringComparison.Ordinal));

    /// <summary>
    /// The printed 「a・b時限連続」 clock for lessons drawn as separate cells. Only one lesson that fills exactly
    /// these periods has it; a longer run, a different lesson or a merged cell keeps its own clock.
    /// </summary>
    public TimeRange? ContinuousClock(DateOnly day, string className, int start, int end, SpecialLesson? displayed)
    {
        var date = day.Iso();
        if (start >= end || !Applies(day, className) || Kind != MaterialKind.Exam && date != DedicatedTimeDate
            || ConsecutiveTimes?.GetValueOrDefault($"{start}-{end}") is not { } clock) return null;
        var sameDay = Lessons.Where(l => l.Date == date && l.ClassName == className).ToArray();
        var covered = sameDay.Where(l => start <= l.Period && l.Period <= end).ToArray();
        if ((displayed ?? covered.FirstOrDefault()) is not { } anchor || covered.Length != end - start + 1
            || covered.Select(l => l.Period).Distinct().Count() != covered.Length) return null;
        bool Same(SpecialLesson lesson) => lesson.Page == anchor.Page
            && (lesson.SourceClassName ?? lesson.ClassName) == (anchor.SourceClassName ?? anchor.ClassName)
            && lesson.Names.Subject == anchor.Names.Subject && lesson.Names.Teacher == anchor.Names.Teacher && lesson.CellRoom == anchor.CellRoom;
        return covered.All(l => l.SpanStart == l.Period && l.SpanEnd == l.Period && Same(l))
            && !sameDay.Any(l => (l.Period == start - 1 || l.Period == end + 1) && Same(l)) ? clock : null;
    }
    public TimeRange? PeriodTime(DateOnly day, int period)
    {
        if (!CoveredDates.Contains(day.Iso())) return null;
        if (Kind == MaterialKind.ExamReturn)
        {
            if (DedicatedTimeDate is null || !CoveredDates.Contains(DedicatedTimeDate)) return null;
            if (day.Iso() != DedicatedTimeDate) return ScheduleTimes.Normal.GetValueOrDefault(period);
        }
        return PeriodTimes.GetValueOrDefault(period);
    }
    public TimeRange? DisplayTime(SpecialLesson lesson, int start, int end)
    {
        if (lesson.Period < start || lesson.Period > end || !SchoolDate.TryParse(lesson.Date, out var day) || !Applies(day, lesson.ClassName)) return null;
        return start <= lesson.SpanStart && end >= lesson.SpanEnd ? TimeFor(lesson) : PeriodTime(day, lesson.Period);
    }
    public TimeRange? TimeFor(SpecialLesson lesson)
    {
        if (!SchoolDate.TryParse(lesson.Date, out var day) || !Applies(day, lesson.ClassName)) return null;
        if (lesson.RecordedTime is not null) return lesson.RecordedTime;
        var start = PeriodTime(day, lesson.SpanStart);
        var end = PeriodTime(day, lesson.SpanEnd);
        return start is not null && end is not null ? new(start.Start, end.End) : null;
    }
}

public sealed record SchoolEvent(string Date, string Title, string Tag, string? EndDate = null,
    EventClassification Classification = EventClassification.None, int? ScheduleDay = null, bool NeedsReview = false)
{
    public bool Applies(DateOnly day)
    {
        if (!SchoolDate.TryParse(Date, out var start)) return false;
        if (start == day) return true;
        return !NeedsReview && SchoolDate.TryParse(EndDate, out var end) && start < day && day <= end;
    }
}

public sealed record ScheduleData(TimetableAnalysis? Timetable = null, IReadOnlyList<ScheduleChange>? Changes = null,
    IReadOnlyList<SpecialAnalysis>? Specials = null, IReadOnlyList<SchoolEvent>? Events = null, ScheduleTimes? Times = null,
    IReadOnlyList<ChangeUnresolvedTargets>? PendingChanges = null, PersonalChangeNotice? PersonalChanges = null);
