namespace Takupoke.Core;

/// <summary>Names and originals for native views, without changing persisted source fields.</summary>
public sealed class SchedulePresentation(ScheduleData data, MappingRules? mappings, LessonVisibility? visibility = null)
{
    public TimetableEngine Engine(UserPreferences preferences, bool home = false) => new(data,
        home || preferences.IncludesChanges, preferences.International,
        mappings is null ? null : (source, cls, year) => mappings.IsInternationalChangeField(source, cls, year), new LessonVisibility(preferences));

    public LessonNames Names(string cls, ScheduleBlock block, bool home = false) => block.Content switch
    {
        ChangeContent c => ChangeNames(c.Change).After,
        SpecialContent s when !home => s.Names,
        SpecialContent s => mappings?.Apply(s.Names, cls, s.Kind) ?? s.Names,
        NormalContent n => Weekly(n.Lesson),
        _ => block.Content.Names
    };

    public LessonNames Weekly(NormalLesson lesson) => mappings?.Weekly(lesson, visibility?.Art(lesson.ClassName)) ?? lesson.Names;

    public ChangePresentation ChangeNames(ScheduleChange change) => mappings?.Present(change)
        ?? ChangePresentation.Source(change);

    private readonly TimetableEngine _original = new(data, false, true);
    /// <summary>The change next to the lesson it replaces, one group per different comparison.</summary>
    public ChangeComparison Comparison(ScheduleChange change)
    {
        var candidates = new Dictionary<int, IReadOnlyList<ChangeBaseCandidate>>();
        if (SchoolDate.TryParse(change.ChangeDate, out var day))
            foreach (var period in change.DetailPeriods ?? [])
            {
                var slot = _original.Slot(day, period, change.DisplayClassName);
                candidates[period] = slot.BaseLessons.Select(lesson => new ChangeBaseCandidate(Weekly(lesson), Tr("通常時間割")))
                    .Concat(slot.SpecialLessons.Select(item => new ChangeBaseCandidate(mappings?.Apply(item.Names, change.DisplayClassName, item.Kind) ?? item.Names,
                        item.Kind == MaterialKind.Exam ? Tr("試験時間割") : Tr("試験返却時間割")))).ToArray();
            }
        return ChangeComparison.Create(change, ChangeNames(change), candidates);
    }
    public IReadOnlyList<ChangeListRow> ChangeRows(IEnumerable<ScheduleChange> changes) => ChangeListRow.Create(changes, Comparison);

    public IReadOnlyList<NormalLesson> NormalOriginals(ScheduleChange change) => OriginalSlots(change).SelectMany(s => s.BaseLessons).ToArray();
    public IReadOnlyList<SpecialContent> SpecialOriginals(ScheduleChange change) => OriginalSlots(change).SelectMany(s => s.SpecialLessons).ToArray();
    private IEnumerable<ScheduleSlot> OriginalSlots(ScheduleChange change)
    {
        if (!SchoolDate.TryParse(change.ChangeDate, out var day)) return [];
        return (change.DetailPeriods ?? []).Select(p => _original.Slot(day, p, change.DisplayClassName));
    }
    public string BeforeSubject(ScheduleChange change, bool detail = false)
    {
        if (!string.IsNullOrEmpty(change.BeforeSubject))
        {
            var names = ChangeNames(change).Before;
            return detail ? names.DetailSubject : names.Subject.Trim();
        }
        var namesFromNormal = NormalOriginals(change).Select(l => l.Names.Subject.Trim()).Where(n => n.Length > 0).Distinct().ToArray();
        return namesFromNormal.Length == 0 ? Tr("記載なし") : string.Join(Tr("・"), namesFromNormal);
    }
}
