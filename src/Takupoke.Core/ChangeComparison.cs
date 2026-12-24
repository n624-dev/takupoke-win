namespace Takupoke.Core;

/// <summary>A lesson of the timetable or an exam PDF in the place of a change, with the name of its source.</summary>
public sealed record ChangeBaseCandidate(LessonNames Names, string Source);
public enum ChangeField { Subject, Teacher, Room }
public sealed record ChangePair(ChangeField Field, string Before, string After, string? Source)
{
    public string Title => Field switch { ChangeField.Subject => Tr("科目"), ChangeField.Teacher => Tr("教員"), _ => Tr("教室") };
    public bool Changed => Before.Length > 0 && After.Length > 0 && Before != After;
}
public sealed record ChangeComparisonGroup(IReadOnlyList<int> Periods, IReadOnlyList<ChangePair> Pairs, IReadOnlyList<ChangeBaseCandidate> Unresolved);
/// <summary>One piece of a list row; Emphasized marks what the row is about (the lesson after a change, the new room).</summary>
public sealed record ChangeSummaryPart(string Text, bool Emphasized = false, bool LeadsToNext = false)
{
    public string Separator => LeadsToNext ? " " : Tr("　");
    public static string Join(IReadOnlyList<ChangeSummaryPart> parts) =>
        string.Concat(parts.Select((part, index) => part.Text + (index + 1 < parts.Count ? part.Separator : "")));
}

public sealed record ChangeComparison(ScheduleChange Change, IReadOnlyList<ChangeComparisonGroup> Groups)
{
    private static string Value(LessonNames names, ChangeField field) => field switch
    { ChangeField.Subject => names.DetailSubject, ChangeField.Teacher => names.DetailTeacher, _ => names.DetailRoom };

    public static ChangeComparison Create(ScheduleChange change, ChangePresentation names, IReadOnlyDictionary<int, IReadOnlyList<ChangeBaseCandidate>> candidates)
    {
        var groups = new List<(List<int> Periods, ChangePair[] Pairs, IReadOnlyList<ChangeBaseCandidate> Unresolved)>();
        foreach (var period in change.DetailPeriods is { Count: > 0 } periods ? periods : [0])
        {
            var available = candidates.GetValueOrDefault(period) ?? [];
            var compatible = available.Where(candidate => Enum.GetValues<ChangeField>().All(field =>
            {
                var printed = Value(names.Before, field); var known = Value(candidate.Names, field);
                return printed.Length == 0 || known.Length == 0 || printed == known;
            })).ToArray();
            var original = compatible.Length == 1 ? compatible[0] : null;
            var pairs = Enum.GetValues<ChangeField>().Select(field =>
            {
                var printed = Value(names.Before, field);
                var inferred = printed.Length == 0 ? original : null;
                var before = inferred is null ? printed : Value(inferred.Names, field);
                // A room change keeps the lesson's subject and teacher.
                var written = Value(names.After, field);
                var after = change.IsRoomChange && field != ChangeField.Room && written.Length == 0 ? before : written;
                return new ChangePair(field, before, after, before.Length == 0 ? null : inferred?.Source);
            }).ToArray();
            var unresolved = original is null ? available : [];
            var index = groups.FindIndex(group => group.Pairs.SequenceEqual(pairs) && group.Unresolved.SequenceEqual(unresolved));
            if (index >= 0) groups[index].Periods.Add(period);
            else groups.Add((period == 0 ? [] : [period], pairs, unresolved));
        }
        return new(change, groups.Select(group => new ChangeComparisonGroup(group.Periods, group.Pairs, group.Unresolved)).ToArray());
    }

    private string Joined(ChangeField field, bool after) => string.Join(Tr("　"), Groups.Select(group => group.Pairs.Single(pair => pair.Field == field))
        .Select(pair => after ? pair.After : pair.Before).Where(value => value.Length > 0).Distinct());

    /// <summary>
    /// 休講 = the cancelled lesson, 補講 = the lesson held, 変更 = the lesson after the change (and before it when known),
    /// 教室変更 = the lesson and its new room, 「-」 = the name only.
    /// </summary>
    public IReadOnlyList<ChangeSummaryPart> SummaryParts
    {
        get
        {
            var before = Joined(ChangeField.Subject, false); var after = Joined(ChangeField.Subject, true);
            var parts = new List<ChangeSummaryPart>();
            if (Change.KindLabel.Length > 0) parts.Add(new(Tr(Change.KindLabel)));
            void Add(string text, bool emphasized = false) { if (text.Length > 0) parts.Add(new(text, emphasized)); }
            switch (Change.Kind)
            {
                case ChangeKindValue.Cancellation: Add(before); break;
                case ChangeKindValue.Makeup: Add(after); break;
                case ChangeKindValue.RoomChange:
                    Add(after);
                    if (Joined(ChangeField.Room, true) is { Length: > 0 } room) Add(Trf($"教室：{room}"), true);
                    break;
                case ChangeKindValue.Unclassified:
                    Add(new[] { after, before, Change.AfterSubject, Change.BeforeSubject, Change.Heading }.First(value => value.Length > 0));
                    break;
                default:
                    if (after.Length > 0 && before.Length > 0 && before != after) parts.AddRange(Replacement(before, after));
                    else if (after.Length > 0) Add(after, true);
                    else Add(before);
                    break;
            }
            return parts;
        }
    }
    public string Summary => ChangeSummaryPart.Join(SummaryParts);
    private static ChangeSummaryPart[] Replacement(string before, string after) => [new(before + " →", LeadsToNext: true), new(after, true)];

    /// <summary>
    /// 「休講・補講　A → B」, or null when either lesson is unknown or differs between periods or classes, or when both
    /// are the same lesson (probably a mistake in the source, which one row would hide).
    /// </summary>
    public static IReadOnlyList<ChangeSummaryPart>? ReplacementParts(IEnumerable<ChangeComparison> cancelled, IEnumerable<ChangeComparison> makeup)
    {
        static string? Subject(IEnumerable<ChangeComparison> comparisons, bool after)
        {
            var names = comparisons.SelectMany(comparison => comparison.Groups).Select(group => group.Pairs.Single(pair => pair.Field == ChangeField.Subject))
                .Select(pair => after ? pair.After : pair.Before).Distinct().ToArray();
            return names.Length == 1 && names[0].Length > 0 ? names[0] : null;
        }
        return Subject(cancelled, false) is { } before && Subject(makeup, true) is { } held
            && DisplayText.FullWidthKana(before) != DisplayText.FullWidthKana(held) ? [new(Tr("休講・補講")), .. Replacement(before, held)] : null;
    }
}

/// <summary>
/// A row of the changes list: one workbook row for its classes, or a cancelled lesson together with the make-up
/// lesson in the same place. The changes themselves stay as in the source.
/// </summary>
public sealed record ChangeListRow(IReadOnlyList<ScheduleChange> Group, IReadOnlyList<ChangeSummaryPart> Parts, ScheduleChange? Cancelled = null)
{
    public ScheduleChange Change => Group[0];
    public IReadOnlyList<string> Notes => new[] { Cancelled, Change }.OfType<ScheduleChange>().Select(change => change.DisplayedNote)
        .Where(note => note.Length > 0).Distinct().ToArray();

    private sealed record Place(int Index, ScheduleChange Change, IReadOnlyDictionary<string, HashSet<int>> Periods)
    {
        public bool Touches(Place other) => Periods.Any(own => other.Periods.TryGetValue(own.Key, out var periods) && own.Value.Overlaps(periods));
        public bool SamePlace(Place other) => Periods.Count == other.Periods.Count && Periods.All(own => own.Value.Count > 0
            && other.Periods.TryGetValue(own.Key, out var periods) && own.Value.SetEquals(periods));
    }

    /// <summary>
    /// Combines a cancellation and a make-up lesson only when they have the same classes, date and periods and no
    /// other cancellation or make-up lesson touches them, so that a pair is never guessed.
    /// </summary>
    public static IReadOnlyList<ChangeListRow> Create(IEnumerable<ScheduleChange> records, Func<ScheduleChange, ChangeComparison> comparison)
    {
        var groups = ScheduleChange.SourceRowGroups(records);
        var combined = new Dictionary<int, ChangeListRow>(); var hidden = new HashSet<int>();
        var places = groups.Select((group, index) => (Group: group, Index: index)).Where(item => item.Group[0].IsCancellation || item.Group[0].IsMakeup)
            .Select(item => new Place(item.Index, item.Group[0], item.Group.GroupBy(change => change.DisplayClassName)
                .ToDictionary(same => same.Key, same => same.SelectMany(change => change.DetailPeriods ?? []).ToHashSet())));
        foreach (var day in places.GroupBy(place => place.Change.ChangeDate).Select(day => day.ToArray()))
            foreach (var cancelled in day.Where(place => place.Change.IsCancellation))
            {
                var touching = day.Where(place => place.Index != cancelled.Index && place.Touches(cancelled)).ToArray();
                if (touching.Length != 1 || !touching[0].Change.IsMakeup) continue;
                var makeup = touching[0];
                if (!makeup.SamePlace(cancelled) || makeup.Change.RetainedFrom != cancelled.Change.RetainedFrom
                    || day.Count(place => place.Index != makeup.Index && place.Touches(makeup)) != 1
                    || ChangeComparison.ReplacementParts(groups[cancelled.Index].Select(comparison), groups[makeup.Index].Select(comparison)) is not { } parts) continue;
                combined[Math.Min(cancelled.Index, makeup.Index)] = new(groups[makeup.Index], parts, cancelled.Change);
                hidden.Add(Math.Max(cancelled.Index, makeup.Index));
            }
        return Enumerable.Range(0, groups.Count).Where(index => !hidden.Contains(index))
            .Select(index => combined.GetValueOrDefault(index) ?? new(groups[index], comparison(groups[index][0]).SummaryParts)).ToArray();
    }
}
