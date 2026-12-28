namespace Takupoke.Core;

public abstract record BlockContent
{
    public abstract LessonNames Names { get; }
}
public sealed record NormalContent(NormalLesson Lesson) : BlockContent
{
    public override LessonNames Names => Lesson.Names;
}
public sealed record SpecialContent(MaterialKind Kind, SpecialLesson Lesson, TimeRange? Time) : BlockContent
{
    public override LessonNames Names => Lesson.Names;
}
public sealed record ChangeContent(ScheduleChange Change) : BlockContent
{
    public override LessonNames Names => new(Change.AfterSubject, Change.Teacher, Change.Room);
}
public sealed record ScheduleBlock(int StartPeriod, int EndPeriod, BlockContent Content)
{
    /// <summary>The lessons of the later periods that were joined to this card, one per period.</summary>
    public IReadOnlyList<BlockContent> Continuation { get; init; } = [];
    public string SourceText
    {
        get
        {
            static string Source(BlockContent item) => item switch
            {
                NormalContent normal => normal.Lesson.SourceText,
                SpecialContent special => string.Join("\n", special.Lesson.Lines),
                _ => ""
            };
            var first = Source(Content);
            if (Continuation.Count == 0) return first;
            var texts = Continuation.Select(Source).Prepend(first).ToArray();
            if (texts.All(text => text == first)) return first;
            return string.Join("\n\n", texts.Select((text, index) => Trf($"{StartPeriod + index}限") + "\n" + text));
        }
    }
    public bool Equals(ScheduleBlock? other) => other is not null && StartPeriod == other.StartPeriod && EndPeriod == other.EndPeriod
        && Content == other.Content && Continuation.SequenceEqual(other.Continuation);
    public override int GetHashCode() => HashCode.Combine(StartPeriod, EndPeriod, Content);
}
public sealed record PositionedBlock(ScheduleBlock Block, int Lane);
public sealed record ScheduleSlot(IReadOnlyList<NormalLesson> BaseLessons, IReadOnlyList<SpecialContent> SpecialLessons,
    IReadOnlyList<ScheduleChange> Changes);
public sealed record DayPlan(IReadOnlyList<SchoolEvent> Events, bool IsNoClass, bool IsSupplementary,
    int? WeekdayOverride, bool ApiNoClass, bool ApiTest, bool ApiTestReturn, IReadOnlyList<string> WeekendEventLabels, bool WeekdayOverrideConflict = false)
{
    public string? EmptyLessonMessage(bool changesAvailable, bool eventsAvailable, bool missing, bool pending)
    {
        if (!changesAvailable || !eventsAvailable || missing || pending) return null;
        if (IsSupplementary && !IsNoClass) return Tr("補講の登録はありません。");
        return WeekdayOverrideConflict || Events.Any(item => item.NeedsReview) ? null : Tr("授業はありません。");
    }
    public string? WeekdayOverrideWarning => WeekdayOverrideConflict ? Tr("曜日振替を確定できません") : null;
    public IReadOnlyList<string> FullDayLabels => Events.Where(e =>
        (!e.NeedsReview && e.Classification is EventClassification.NoClass or EventClassification.SchoolEventNoClass) || e.Tag == "補講日")
        .Select(e => e.Title.Trim()).Where(t => t.Length > 0).Distinct().Order(StringComparer.Ordinal).ToArray();
    public IEnumerable<SchoolEvent> HeaderEvents(bool hasFullDayCard) => Events.Where(e => e.Tag != "行事メモ"
        && (!hasFullDayCard || !FullDayLabels.Contains(e.Title.Trim())));
}

/// <summary>Read-only projection shared by the home page, timetable and details.</summary>
public sealed partial class TimetableEngine(ScheduleData data, bool includesChanges = true, bool international = false,
    Func<string, string, int?, bool>? internationalRule = null, LessonVisibility? visibility = null)
{
    private readonly Memo<DateOnly, DayPlan> _plans = new(512);
    private readonly Memo<(DateOnly Day, int Period, string Class), ScheduleSlot> _slots = new(4096);
    private readonly Memo<(DateOnly Day, string Class, string? Counterpart), IReadOnlyList<ScheduleBlock>> _blocks = new(1024);
    private IEnumerable<SpecialAnalysis> Specials => data.Specials ?? [];
    public DayPlan Plan(DateOnly day) => _plans.Get(day, () => ResolvePlan(day));
    private DayPlan ResolvePlan(DateOnly day)
    {
        var events = (data.Events ?? []).Where(e => e.Applies(day)).ToArray();
        var reliable = events.Where(e => !e.NeedsReview).ToArray();
        var overrides = reliable.Where(e => e.Classification == EventClassification.WeekdayOverride)
            .Select(e => e.ScheduleDay).Where(d => d is not null).Distinct().ToArray();
        return new(events, reliable.Any(e => e.Classification is EventClassification.NoClass or EventClassification.SchoolEventNoClass),
            reliable.Any(e => e.Classification == EventClassification.Supplementary), overrides.Length == 1 ? overrides[0] : null,
            events.Any(e => e.Tag is "授業なし" or "行事（授業なし）"), events.Any(e => e.Tag == "テスト"), events.Any(e => e.Tag == "テスト返却"),
            day.SchoolWeekday() > 5 ? events.Where(e => e.Tag is "行事（授業なし）" or "補講日").Select(e => e.Title).Distinct().Order(StringComparer.Ordinal).ToArray() : [], overrides.Length > 1);
    }

    public ScheduleSlot Slot(DateOnly day, int period, string className)
    {
        if (!TimetablePeriods.Contains(period)) throw new ArgumentOutOfRangeException(nameof(period));
        return _slots.Get((day, period, className), () => ResolveSlot(day, period, className));
    }
    private ScheduleSlot ResolveSlot(DateOnly day, int period, string className)
    {
        var plan = Plan(day);
        if (plan.IsNoClass && !plan.ApiNoClass) return new([], [], []);
        var applies = Specials.Any(s => s.Applies(day, className));
        var specials = Specials.SelectMany(s => s.Lessons.Where(l => l.Date == day.Iso() && l.ClassName == className && l.Period == period)
            .Select(l => new SpecialContent(s.Kind, l, s.TimeFor(l)))).ToArray();
        var baseLessons = !(plan.IsNoClass || plan.IsSupplementary || plan.ApiTest || plan.ApiTestReturn || applies)
            && data.Timetable?.ApplicableRange?.Contains(day) == true
            ? data.Timetable.Lessons.Where(l => l.ClassName == className && l.Weekday == (plan.WeekdayOverride ?? day.SchoolWeekday()) && l.Period == period).ToArray()
            : [];
        var changes = includesChanges ? ChangesOn(day, className).Where(c => c.DetailPeriods?.Contains(period) == true).ToArray() : [];
        return new(baseLessons, specials, changes);
    }

    private readonly Lazy<ILookup<(string Date, string Class), ScheduleChange>> _changes = new(() =>
        (data.Changes ?? []).ToLookup(change => (change.ChangeDate, change.DisplayClassName)));
    public IEnumerable<ScheduleChange> ChangesOn(DateOnly day, string className) => _changes.Value[(day.Iso(), className)];

    /// <summary>「全」 rows of these classes whose target classes are not confirmed, for a warning next to the lessons.</summary>
    public IReadOnlyList<ChangeUnresolvedTargets> PendingTargets(IReadOnlyCollection<string> classes, DateOnly start, DateOnly endExclusive) =>
        (data.PendingChanges ?? []).Where(target => classes.Any(target.Scope.Includes) && SchoolDate.TryParse(target.Date, out var day)
            && day >= start && day < endExclusive).ToArray();
    public IReadOnlyList<ChangeUnresolvedTargets> PendingTargets(IReadOnlyCollection<string> classes, DateOnly day) =>
        (data.PendingChanges ?? []).Where(target => target.Date == day.Iso() && classes.Any(target.Scope.Includes)).ToArray();
    public IReadOnlyList<ChangeUnresolvedTargets> PendingTargets(IReadOnlyCollection<string> classes, ChangeRange range, DateOnly today, DateOnly weekStart) =>
        range switch
        {
            ChangeRange.Today => PendingTargets(classes, today, DateOnly.MaxValue),
            ChangeRange.Week => PendingTargets(classes, weekStart, weekStart.AddDays(7)),
            _ => PendingTargets(classes, DateOnly.MinValue, DateOnly.MaxValue)
        };

    public IEnumerable<ScheduleChange> Changes(IReadOnlySet<string> classes, ChangeRange range, DateOnly today, DateOnly weekStart) =>
        (data.Changes ?? []).Where(c => classes.Contains(c.DisplayClassName) && SchoolDate.TryParse(c.ChangeDate, out var day)
            && Visible(c)
            && (range == ChangeRange.All || range == ChangeRange.Today && day >= today || range == ChangeRange.Week && day >= weekStart && day < weekStart.AddDays(7)))
            .OrderBy(c => c.ChangeDate, StringComparer.Ordinal).ThenBy(c => c.FirstPeriodNumber)
            .ThenBy(c => c.Period, StringComparer.Ordinal).ThenBy(c => c.DisplayClassName, StringComparer.Ordinal);

    public static ScheduleChange? EffectiveChange(IEnumerable<ScheduleChange> changes)
    {
        var rows = changes.ToArray();
        // A confirmed change always wins over a retained one, and only the newest retained edition applies.
        var confirmed = rows.Where(c => c.RetainedFrom is null).ToArray();
        if (confirmed.Length > 0) rows = confirmed;
        else if (rows.Length > 0) rows = rows.Where(c => c.RetainedFrom == rows[^1].RetainedFrom).ToArray();
        return rows.LastOrDefault(c => c.IsMakeup) ?? rows.LastOrDefault();
    }

    public IEnumerable<string> VisibleSpecialDates(MaterialKind kind, IReadOnlyList<string> classes) =>
        Specials.Where(source => source.Kind == kind).SelectMany(source => source.Lessons)
            .Where(lesson => classes.Contains(lesson.ClassName)).Select(lesson => (lesson.Date, lesson.ClassName)).Distinct()
            .Where(pair => SchoolDate.TryParse(pair.Date, out var day) && Blocks(day, pair.ClassName, classes)
                .Any(block => block.Content is SpecialContent special && special.Kind == kind)).Select(pair => pair.Date);

    private bool Visible(string className, string subject, string? full = null) =>
        visibility?.Hides(className, subject) != true && (international || !IsInternational(className, subject, full ?? ""));
    private bool Visible(ScheduleChange change) => visibility?.Hides(change) != true
        && (international || !IsInternationalChange(change, internationalRule));
    /// <summary>Whether the row is only for international students, by its own marking or by the name rules.</summary>
    public static bool IsInternationalChange(ScheduleChange change, Func<string, string, int?, bool>? rule = null)
    {
        int? year = SchoolDate.TryParse(change.ChangeDate, out var day) ? day.SchoolYear() : null;
        return new[] { change.BeforeSubject, change.AfterSubject }.Any(s =>
            DisplayText.IsInternational(s) || rule?.Invoke(s, change.DisplayClassName, year) == true);
    }

    /// <summary>The exams these classes really take on a day, in class and period order, with accepted changes applied.</summary>
    public IReadOnlyList<string> ExamSubjects(DateOnly day, IEnumerable<string> classes)
    {
        var subjects = new List<string>(); var selected = classes.ToArray();
        foreach (var className in selected)
            for (var period = 1; period <= TimetablePeriods.Limit; period++)
            {
                var slot = Slot(day, period, className);
                if (Superseded(day, period, className, Counterpart(className, selected))) continue;
                var change = EffectiveChange(slot.Changes.Where(Visible));
                foreach (var exam in slot.SpecialLessons.Where(item => item.Kind == MaterialKind.Exam && Visible(className, item.Names.Subject)))
                {
                    if (change?.IsCancellation == true) continue;
                    var after = change?.AfterSubject.Trim() ?? "";
                    var subject = after.Length == 0 ? exam.Names.Subject : after;
                    if (!subjects.Contains(subject)) subjects.Add(subject);
                }
            }
        return subjects;
    }

    public IReadOnlyList<ScheduleBlock> Blocks(DateOnly day, string className) => Blocks(day, className, [className]);
    /// <summary>The cards of one of the selected classes. The other class of a first-year pair can confirm a change that is still kept from the previous result here.</summary>
    public IReadOnlyList<ScheduleBlock> Blocks(DateOnly day, string className, IReadOnlyCollection<string> classes)
    {
        var counterpart = Counterpart(className, classes);
        return _blocks.Get((day, className, counterpart), () => ResolveBlocks(day, className, counterpart));
    }
    private IReadOnlyList<ScheduleBlock> ResolveBlocks(DateOnly day, string className, string? counterpart)
    {
        var result = new List<ScheduleBlock>();
        for (var period = 1; period <= TimetablePeriods.Limit; period++)
        {
            var slot = Slot(day, period, className);
            var visibleChanges = slot.Changes.Where(Visible).ToArray();
            if (visibleChanges.Length == 0)
            {
                foreach (var lesson in slot.BaseLessons.Where(l => Visible(className, l.Names.Subject, l.Names.SubjectFullName ?? "")))
                {
                    var index = result.FindLastIndex(block => block.EndPeriod == period - 1 && block.Content is NormalContent old
                        && SameNames(old.Names, lesson.Names));
                    if (index >= 0) result[index] = result[index] with { EndPeriod = period, Continuation = [.. result[index].Continuation, new NormalContent(lesson)] };
                    else result.Add(new(period, period, new NormalContent(lesson)));
                }
                foreach (var special in slot.SpecialLessons.Where(l => Visible(className, l.Names.Subject)))
                {
                    var index = result.FindLastIndex(block => block.EndPeriod == period - 1 && block.Content is SpecialContent old
                        && old.Kind == special.Kind && SameNames(old.Names, special.Names));
                    if (index >= 0) result[index] = result[index] with { EndPeriod = period, Continuation = [.. result[index].Continuation, special] };
                    else result.Add(new(period, period, special));
                }
            }
            var change = EffectiveChange(visibleChanges);
            if (change is not null && !Superseded(day, period, className, counterpart))
            {
                var index = result.FindLastIndex(block => block.EndPeriod == period - 1 && block.Content is ChangeContent old && old.Change == change);
                if (index >= 0) result[index] = result[index] with { EndPeriod = period };
                else result.Add(new(period, period, new ChangeContent(change)));
            }
        }
        return result;
    }
    private static bool SameNames(LessonNames a, LessonNames b) => a.Subject == b.Subject && a.Teacher == b.Teacher && a.Room == b.Room;

    public static IReadOnlyList<PositionedBlock> Positioned(IEnumerable<ScheduleBlock> blocks)
    {
        var result = new List<PositionedBlock>();
        var ends = new List<int>();
        foreach (var block in blocks.OrderBy(b => b.StartPeriod))
        {
            var lane = ends.FindIndex(end => end < block.StartPeriod);
            if (lane < 0) { lane = ends.Count; ends.Add(block.EndPeriod); }
            else ends[lane] = block.EndPeriod;
            result.Add(new(block, lane));
        }
        return result;
    }

    public IReadOnlyList<DateOnly> DisplayedDays(DateOnly weekStart, IReadOnlyList<string> classes) => Enumerable.Range(0, 7)
        .Select(weekStart.AddDays).Where(day => day.SchoolWeekday() <= 5 || Plan(day).WeekendEventLabels.Count > 0
            || HasPendingTargets(day, classes) || classes.Any(c => Blocks(day, c, classes).Count > 0)).ToArray();
    private bool HasPendingTargets(DateOnly day, IReadOnlyCollection<string> classes) => includesChanges && data.PendingChanges is { Count: > 0 }
        && PendingTargets(classes, day).Count > 0;

    /// <summary>Keep late unconfirmed periods visible even when they have no lesson card yet.</summary>
    public int WeekPeriodCount(DateOnly start, IReadOnlyList<string> classes, IEnumerable<DayLayout> layouts)
    {
        var ends = layouts.SelectMany(layout => layout.Placements).Select(place => place.Card.Block.EndPeriod);
        if (includesChanges)
            ends = ends.Concat(PendingTargets(classes, start, start.AddDays(7))
                .SelectMany(target => ScheduleChange.ParsePeriods(target.Period) ?? []));
        return TimetablePeriods.Shown(ends);
    }

    public string? FullDayEventTitle(DateOnly day, IReadOnlyList<string> classes)
    {
        var plan = Plan(day);
        if ((!plan.IsNoClass && plan.FullDayLabels.Count == 0) || HasPendingTargets(day, classes)
            || classes.Any(c => MissingDocuments(day, c).Count > 0 || Blocks(day, c, classes).Count > 0)) return null;
        return plan.FullDayLabels.Count == 0 ? Tr("授業なし") : string.Join(Tr("・"), plan.FullDayLabels);
    }

    public TimeRange? SlotTime(DateOnly day, string className, int period)
    {
        var slot = Slot(day, period, className);
        if (slot.Changes.Any(Visible))
        {
            if (!HasRequiredSpecialSources(day, className)) return null;
            // A change belongs to no material, so every one that covers the day has to agree on its time.
            var covering = Specials.Where(source => source.Applies(day, className)).ToArray();
            if (covering.Length > 0) return ChangeTime(day, className, period, period, covering);
        }
        var visibleSpecials = slot.SpecialLessons.Where(item => Visible(className, item.Names.Subject)).ToArray();
        return visibleSpecials.Length > 0 ? SpecialTime(visibleSpecials, period) : SourceTime(day, className, period);
    }
    private TimeRange? SpecialTime(IEnumerable<SpecialContent> items, int period) => UniqueTime(items.Select(item =>
        UniqueTime(Specials.Where(s => s.Kind == item.Kind && s.Lessons.Contains(item.Lesson))
            .Select(s => s.DisplayTime(item.Lesson, period, period)))));
    private TimeRange? SourceTime(DateOnly day, string className, int period)
    {
        var sourceTimes = Specials.SelectMany(s => s.Lessons.Where(l => l.Date == day.Iso() && l.ClassName == className && l.Period == period)
            .Select(l => s.DisplayTime(l, period, period))).OfType<TimeRange>().Distinct().ToArray();
        if (sourceTimes.Length > 0) return sourceTimes.Length == 1 ? sourceTimes[0] : null;
        var applicable = Specials.Where(s => s.Applies(day, className)).ToArray();
        if (applicable.Length > 0) return UniqueTime(applicable.Select(s => s.PeriodTime(day, period)));
        var plan = Plan(day);
        return plan.ApiTest || plan.ApiTestReturn ? null : data.Times?.Time(day, period) ?? ScheduleTimes.Normal.GetValueOrDefault(period);
    }
    private static TimeRange? UniqueTime(IEnumerable<TimeRange?> values)
    {
        var times = values.ToArray();
        var distinct = times.OfType<TimeRange>().Distinct().ToArray();
        return times.All(t => t is not null) && distinct.Length == 1 ? distinct[0] : null;
    }

    private bool HasRequiredSpecialSources(DateOnly day, string className)
    {
        var plan = Plan(day);
        return (!plan.ApiTest || Specials.Any(source => source.Kind == MaterialKind.Exam && source.Applies(day, className)))
            && (!plan.ApiTestReturn || Specials.Any(source => source.Kind == MaterialKind.ExamReturn && source.Applies(day, className)));
    }

    public TimeRange? CardTime(DateOnly day, string className, ScheduleBlock block) =>
        ContinuousClock(day, className, block) ?? OrdinaryCardTime(day, className, block);
    /// <summary>A clock printed for this exact run of periods, when every material that covers the day agrees on it.</summary>
    private TimeRange? ContinuousClock(DateOnly day, string className, ScheduleBlock block)
    {
        if (block.StartPeriod >= block.EndPeriod || block.Content is NormalContent
            || block.Content is ChangeContent { Change: var change } && (change.IsCancellation || !HasRequiredSpecialSources(day, className))) return null;
        return UniqueTime(Specials.Where(source => source.Applies(day, className)).Select(source =>
            source.ContinuousClock(day, className, block.StartPeriod, block.EndPeriod, (block.Content as SpecialContent)?.Lesson)));
    }
    private TimeRange? OrdinaryCardTime(DateOnly day, string className, ScheduleBlock block)
    {
        if (block.Content is SpecialContent item)
        {
            if (block.StartPeriod == block.EndPeriod && item.Lesson.SpanStart == item.Lesson.SpanEnd) return item.Time;
            var ranges = Specials.Where(s => s.Kind == item.Kind && s.Lessons.Contains(item.Lesson)).Select(source =>
            {
                var clocks = Enumerable.Range(block.StartPeriod, block.EndPeriod - block.StartPeriod + 1).Select(period =>
                    UniqueTime(source.Lessons.Where(l => l.Date == day.Iso() && l.ClassName == className && l.Period == period
                        && SameNames(l.Names, item.Names)).Select(l => source.DisplayTime(l, block.StartPeriod, block.EndPeriod)))).ToArray();
                return clocks.Length > 0 && clocks.All(t => t is not null) ? new TimeRange(clocks[0]!.Start, clocks[^1]!.End) : null;
            });
            return UniqueTime(ranges);
        }
        if (block.Content is ChangeContent)
        {
            if (!HasRequiredSpecialSources(day, className)) return null;
            var applicable = Specials.Where(source => source.Applies(day, className)).ToArray();
            if (applicable.Length > 0) return ChangeTime(day, className, block.StartPeriod, block.EndPeriod, applicable);
        }
        var first = SlotTime(day, className, block.StartPeriod);
        var last = SlotTime(day, className, block.EndPeriod);
        return first is not null && last is not null ? new(first.Start, last.End) : null;
    }
    private static TimeRange? ChangeTime(DateOnly day, string className, int start, int end, IEnumerable<SpecialAnalysis> sources) =>
        UniqueTime(sources.Select(source =>
        {
            var clocks = Enumerable.Range(start, end - start + 1).Select(period =>
            {
                var lessons = source.Lessons.Where(lesson => lesson.Date == day.Iso() && lesson.ClassName == className && lesson.Period == period).ToArray();
                return lessons.Length == 0 ? source.PeriodTime(day, period)
                    : UniqueTime(lessons.Select(lesson => source.DisplayTime(lesson, start, end)));
            }).ToArray();
            return clocks.All(clock => clock is not null) ? new TimeRange(clocks[0]!.Start, clocks[^1]!.End) : null;
        }));
    /// <summary>Fill free rows only after placing the day's lessons, so a borrowed clock cannot displace them.</summary>
    public MinuteRange?[] PersonalPeriodTimes(DateOnly day, IReadOnlyList<DateOnly> days, IReadOnlyList<string> classes, int periodCount)
    {
        var periods = Enumerable.Range(1, periodCount).ToArray();
        var times = periods.Select(period => MinuteRange.From(CommonPeriodTime(period, [day], classes))).ToArray();
        var sources = Specials.Where(source => classes.Any(name => source.Applies(day, name))).ToArray();
        foreach (var period in periods)
        {
            var row = period - 1;
            if (times[row] is not null) continue;
            var local = UniqueTime(sources.Select(source => source.PeriodTime(day, period))) ?? data.Times?.Time(day, period);
            var fallback = ScheduleTimes.Normal.GetValueOrDefault(period);
            var time = MinuteRange.From(local ?? fallback ?? CommonPeriodTime(period, days, classes));
            if (time is null || times.Take(row).Any(before => before?.End > time.Value.Start)
                || times.Skip(period).Any(after => after?.Start < time.Value.End)) continue;
            times[row] = time;
        }
        return times;
    }

    public TimeRange? CommonPeriodTime(int period, IReadOnlyList<DateOnly> days, IReadOnlyList<string> classes)
    {
        var times = new List<TimeRange?>();
        foreach (var day in days)
            foreach (var className in classes)
                if (Blocks(day, className, classes).Any(b => b.StartPeriod <= period && b.EndPeriod >= period)) times.Add(SlotTime(day, className, period));
        return UniqueTime(times);
    }
    public IReadOnlyList<TimeRange?> ChangeTimes(ScheduleChange change)
    {
        if (!SchoolDate.TryParse(change.ChangeDate, out var day) || change.DetailPeriods is not { } periods) return [];
        var ranges = new List<(int Start, int End)>();
        foreach (var period in periods.Order())
        {
            if (ranges.Count > 0 && ranges[^1].End + 1 == period) ranges[^1] = (ranges[^1].Start, period);
            else ranges.Add((period, period));
        }
        return ranges.Select(range => CardTime(day, change.DisplayClassName, new(range.Start, range.End, new ChangeContent(change)))).ToArray();
    }
    private IReadOnlyList<TimeRange?> ActivityTimes(DateOnly day, string className, ScheduleBlock block)
    {
        var item = block.Content as SpecialContent;
        var sources = (item is null ? Specials.Where(source => source.Applies(day, className))
            : Specials.Where(source => source.Kind == item.Kind && source.Lessons.Contains(item.Lesson))).ToArray();
        if (sources.Length == 0) return item is not null ? [] :
            Enumerable.Range(block.StartPeriod, block.EndPeriod - block.StartPeriod + 1)
                .Select(period => data.Times?.Time(day, period) ?? ScheduleTimes.Normal.GetValueOrDefault(period)).ToArray();
        HashSet<TimeRange>? agreed = null;
        foreach (var source in sources)
        {
            var intervals = new HashSet<TimeRange>();
            foreach (var period in Enumerable.Range(block.StartPeriod, block.EndPeriod - block.StartPeriod + 1))
            {
                var lessons = source.Lessons.Where(lesson => lesson.Date == day.Iso() && lesson.ClassName == className && lesson.Period == period
                    && (item is null || SameNames(lesson.Names, item.Names))).ToArray();
                var values = lessons.Length == 0 && item is null ? new[] { source.PeriodTime(day, period) }
                    : lessons.Select(lesson => lesson.RecordedTime is null ? source.PeriodTime(day, period)
                        : source.DisplayTime(lesson, block.StartPeriod, block.EndPeriod)).ToArray();
                if (values.Length == 0 || values.Any(value => value is null)) return [];
                intervals.UnionWith(values.OfType<TimeRange>());
            }
            if (agreed is not null && !agreed.SetEquals(intervals)) return [];
            agreed = intervals;
        }
        return agreed?.Cast<TimeRange?>().ToArray() ?? [];
    }

    public IReadOnlyList<(int Start, int End)> ActivityMinuteRanges(DateOnly day, string className, ScheduleBlock block)
    {
        if (block.Content is ChangeContent { Change.IsCancellation: true }) return [];
        var clocks = block.Content is NormalContent
            ? Enumerable.Range(block.StartPeriod, block.EndPeriod - block.StartPeriod + 1)
                .Select(period => data.Times?.Time(day, period) ?? ScheduleTimes.Normal.GetValueOrDefault(period))
            : ContinuousClock(day, className, block) is { } printed ? [printed]
            : OrdinaryCardTime(day, className, block) is null ? [] : ActivityTimes(day, className, block);
        var ranges = new List<(int Start, int End)>();
        foreach (var time in clocks)
            if (time is not null && TimeRange.TryMinutes(time.Start, out var start) &&
                TimeRange.TryMinutes(time.End, out var end) && start < end) ranges.Add((start, end));
        return ranges;
    }
    public bool IsInProgress(DateOnly day, string className, ScheduleBlock block, DateTimeOffset now)
    {
        if (day != SchoolDate.InJapan(now)) return false;
        var japan = now.ToOffset(TimeSpan.FromHours(9));
        var minute = japan.Hour * 60 + japan.Minute;
        return ActivityMinuteRanges(day, className, block).Any(range => range.Start <= minute && minute < range.End);
    }

    // An engine belongs to one accepted data/mapping/options snapshot. Keep
    // memoized projections bounded even when the user browses many weeks.
    private sealed class Memo<TKey, TValue>(int capacity) where TKey : notnull
    {
        private readonly object _lock = new();
        private readonly Dictionary<TKey, TValue> _values = [];
        public TValue Get(TKey key, Func<TValue> resolve)
        {
            lock (_lock)
            {
                if (_values.TryGetValue(key, out var existing)) return existing;
                var value = resolve();
                if (_values.Count >= capacity) _values.Clear();
                _values[key] = value;
                return value;
            }
        }
    }

    public IReadOnlyList<string> MissingMessages(DateOnly day, string className) => MissingDocuments(day, className).Select(item => item.Message).ToArray();
    /// <summary>The documents this day needs but cannot use.</summary>
    public IReadOnlyList<(MaterialKind Kind, string Message)> MissingDocuments(DateOnly day, string className)
    {
        var plan = Plan(day);
        var result = new List<(MaterialKind Kind, string Message)>();
        if (plan.ApiTest && !Specials.Any(s => s.Kind == MaterialKind.Exam && s.Applies(day, className))) result.Add((MaterialKind.Exam, Tr("試験時間割：未公開または未解析です")));
        if (plan.ApiTestReturn && !Specials.Any(s => s.Kind == MaterialKind.ExamReturn && s.Applies(day, className))) result.Add((MaterialKind.ExamReturn, Tr("試験返却時間割：未公開または未解析です")));
        if (!(plan.IsNoClass || plan.IsSupplementary || plan.ApiTest || plan.ApiTestReturn || Specials.Any(s => s.Applies(day, className))))
        {
            if (data.Timetable is null) result.Add((MaterialKind.Timetable, Tr("通常時間割の解析結果がありません。")));
            else if (data.Timetable.ApplicableRange is not { } range) result.Add((MaterialKind.Timetable, Tr("通常時間割の学期を確認できません。再解析してください。")));
            else if (!range.Contains(day)) result.Add((MaterialKind.Timetable, Tr("この日に適用できる通常時間割がありません。")));
            else if (!data.Timetable.Lessons.Any(l => l.ClassName == className)) result.Add((MaterialKind.Timetable, Tr("このクラスの通常時間割がありません。")));
        }
        return result;
    }
    public (DateOnly Lower, DateOnly Upper) ReachableWeeks(DateOnly reference, IReadOnlyList<string> classes)
    {
        var first = reference.Month is >= 4 and <= 9;
        var year = first ? reference.Year : reference.Month >= 10 ? reference.Year : reference.Year - 1;
        var start = new DateOnly(year, first ? 4 : 10, 1);
        var end = new DateOnly(year + (first ? 0 : 1), first ? 10 : 4, 1).AddDays(-1);
        var upper = end.Monday() > reference.DisplayWeekStart() ? end.Monday() : reference.DisplayWeekStart();
        while (upper.Year < 9999 && upper <= DateOnly.MaxValue.AddDays(-13) && HasWeekData(upper.AddDays(7), classes)) upper = upper.AddDays(7);
        return (start.Monday(), upper);
    }
    private bool HasWeekData(DateOnly start, IReadOnlyList<string> classes) => classes.Count > 0 && Enumerable.Range(0, 7).Select(start.AddDays)
        .Any(day => Plan(day).Events.Count > 0 || HasPendingTargets(day, classes) || classes.Any(c => Enumerable.Range(1, TimetablePeriods.Limit).Any(p =>
        {
            var slot = Slot(day, p, c);
            return slot.Changes.Count > 0 || slot.SpecialLessons.Count > 0 || slot.BaseLessons.Count > 0;
        })));
}
