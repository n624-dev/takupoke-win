namespace Takupoke.Core;

/// <summary>One card of the week: the same lesson or change of a first-year homeroom and department is shown once.</summary>
public sealed record DayCard(IReadOnlyList<ScheduleBlock> Blocks, IReadOnlyList<string> Classes, bool IsInternational)
{
    public ScheduleBlock Block => Blocks[0];
}
/// <summary>Where a card is drawn. The lanes of a day can be shared unevenly, so the start and width are fractions of lanes.</summary>
public sealed record DayPlacement(DayCard Card, int Lane, double Start, double Width)
{
    public double End => Start + Width;
}
public sealed record DayLayout(int LaneCount, IReadOnlyList<DayPlacement> Placements)
{
    public IReadOnlyList<int> EmptyPeriods(int count) => Enumerable.Range(1, count)
        .Where(period => !Placements.Any(item => item.Card.Block.StartPeriod <= period && period <= item.Card.Block.EndPeriod)).ToArray();
}

public sealed partial class TimetableEngine
{
    private static string? Counterpart(string className, IEnumerable<string> classes) => classes.FirstOrDefault(other => ClassSelection.Compatible(className, other));
    /// <summary>What a change replaces: a lesson with its printed names. The two classes of a first-year student can share it.</summary>
    private static HashSet<(MaterialKind Kind, string Subject, string Teacher, string Room)> Lessons(ScheduleSlot slot) =>
        [.. slot.BaseLessons.Select(lesson => (MaterialKind.Timetable, lesson.Names.Subject, lesson.Names.Teacher, lesson.Names.Room)),
         .. slot.SpecialLessons.Select(item => (item.Kind, item.Names.Subject, item.Names.Teacher, item.Names.Room))];
    /// <summary>A change kept from the previous result ends when the other selected class has a confirmed change for every lesson it replaced.</summary>
    private bool Superseded(DateOnly day, int period, string className, string? counterpart)
    {
        if (counterpart is null) return false;
        var slot = Slot(day, period, className);
        if (EffectiveChange(slot.Changes.Where(Visible))?.RetainedFrom is null) return false;
        var lessons = Lessons(slot); var other = Slot(day, period, counterpart);
        return lessons.Count > 0 && EffectiveChange(other.Changes.Where(Visible)) is { RetainedFrom: null } && lessons.IsSubsetOf(Lessons(other));
    }

    /// <summary>The other changes in the same place, with the previous results that the other selected class keeps for the same lesson.</summary>
    public IReadOnlyList<ScheduleChange> RelatedChanges(ScheduleChange change, IReadOnlyCollection<string> classes)
    {
        if (!SchoolDate.TryParse(change.ChangeDate, out var day) || change.DetailPeriods is not { } periods) return [];
        var related = ChangesOn(day, change.DisplayClassName).Where(other => other != change && other.DetailPeriods?.Intersect(periods).Any() == true).ToList();
        if (change.RetainedFrom is not null || data.PendingChanges is not { Count: > 0 }) return related;
        foreach (var period in periods)
        {
            var lessons = Lessons(Slot(day, period, change.DisplayClassName));
            foreach (var other in classes.Where(name => ClassSelection.Compatible(change.DisplayClassName, name)).Select(name => Slot(day, period, name)))
                if (lessons.Overlaps(Lessons(other)))
                    related.AddRange(other.Changes.Where(item => item.RetainedFrom is not null && !related.Contains(item)));
        }
        return related;
    }

    public DayLayout Layout(DateOnly day, IReadOnlyList<string> classes)
    {
        var cards = classes.SelectMany(name => Blocks(day, name, classes).Select(block => new DayCard([block], [name], block.Content switch
        {
            NormalContent { Lesson: var lesson } => IsInternational(name, lesson.Names.Subject, lesson.Names.SubjectFullName ?? ""),
            SpecialContent special => IsInternational(name, special.Names.Subject),
            ChangeContent { Change: var change } => IsInternationalChange(change, internationalRule),
            _ => false
        }))).ToArray();
        return Place(Shared(cards));
    }
    private bool IsInternational(string className, params string[] subjects) =>
        subjects.Any(subject => DisplayText.IsInternational(subject) || internationalRule?.Invoke(subject, className, null) == true);

    /// <summary>The time of a card, only when it is the same for every class on it.</summary>
    public TimeRange? CardTime(DateOnly day, DayCard card) =>
        card.Blocks.Zip(card.Classes, (block, name) => CardTime(day, name, block)).Distinct().ToArray() is [var time] ? time : null;

    private DayCard[] Shared(DayCard[] candidates)
    {
        var used = new HashSet<int>(); var result = new List<DayCard>();
        for (var index = 0; index < candidates.Length; index++)
        {
            if (used.Contains(index)) continue;
            var same = Enumerable.Range(0, candidates.Length).Where(other => SameSource(candidates[index].Block, candidates[other].Block)).ToArray();
            var names = same.SelectMany(other => candidates[other].Classes).ToArray();
            // Repeated records within one class cannot be matched to the other class with certainty.
            if (names.Length < 2 || names.Distinct().Count() != names.Length) { result.Add(candidates[index]); continue; }
            used.UnionWith(same);
            result.Add(new(same.SelectMany(other => candidates[other].Blocks).ToArray(), names, same.All(other => candidates[other].IsInternational)));
        }
        return [.. result];
    }
    /// <summary>Identifies one workbook row for several classes; null for a row with one class.</summary>
    public static (int Row, ChangeEditionProvenance? Previous, int Start, int End)? SharedChange(ScheduleBlock block) =>
        block.Content is ChangeContent { Change: { HasMultipleTargets: true, SourceRow: { } row } change } ? (row, change.RetainedFrom, block.StartPeriod, block.EndPeriod) : null;
    private bool SameSource(ScheduleBlock left, ScheduleBlock right)
    {
        if (left.StartPeriod != right.StartPeriod || left.EndPeriod != right.EndPeriod) return false;
        if (left.Content is ChangeContent { Change: var a } && right.Content is ChangeContent { Change: var b })
        {
            // Only these fields differ between the classes of one row. The target lists are compared by content.
            ScheduleChange Common(ScheduleChange change) => change with { ClassName = "", CanonicalText = "", RetainedPeriods = null, AllTargets = null, ExplicitTargets = null };
            return SharedChange(left) is { } identity && identity == SharedChange(right)
                && a.SourceClasses.Contains(a.DisplayClassName) && a.SourceClasses.Contains(b.DisplayClassName)
                && a.SourceClasses.SequenceEqual(b.SourceClasses) && a.AllTargets?.Pending?.Label == b.AllTargets?.Pending?.Label && Common(a) == Common(b);
        }
        BlockContent[] first = [left.Content, .. left.Continuation], second = [right.Content, .. right.Continuation];
        return first.Length == left.EndPeriod - left.StartPeriod + 1 && first.Length == second.Length && first.Zip(second).All(pair => SameLesson(pair.First, pair.Second));
    }
    private bool SameLesson(BlockContent left, BlockContent right) => (left, right) switch
    {
        (NormalContent { Lesson: var a }, NormalContent { Lesson: var b }) => (a.SourceClassName ?? a.ClassName) == (b.SourceClassName ?? b.ClassName)
            && a.Page == b.Page && a.Weekday == b.Weekday && a.Period == b.Period && a.SourceText.Length > 0 && a.SourceText == b.SourceText && a.Names == b.Names,
        (SpecialContent { Lesson: var a } x, SpecialContent { Lesson: var b } y) => x.Kind == y.Kind && x.Time == y.Time
            && (a.SourceClassName ?? a.ClassName) == (b.SourceClassName ?? b.ClassName) && a.Page == b.Page && a.Date == b.Date && a.Period == b.Period
            && a.SpanStart == b.SpanStart && a.SpanEnd == b.SpanEnd && a.RecordedTime == b.RecordedTime && a.Lines.SequenceEqual(b.Lines)
            && Specials.Any(source => source.Kind == x.Kind && source.Lessons.Contains(a) && source.Lessons.Contains(b)),
        _ => false
    };

    private static bool Overlap(DayCard a, DayCard b) => a.Block.StartPeriod <= b.Block.EndPeriod && b.Block.StartPeriod <= a.Block.EndPeriod;
    private static int Occupancy(IEnumerable<DayCard> cards, int period) => cards.Count(card => card.Block.StartPeriod <= period && period <= card.Block.EndPeriod);
    private static readonly int[] Periods = [.. Enumerable.Range(1, TimetablePeriods.Limit)];

    private static DayLayout Place(DayCard[] cards)
    {
        var lanes = Math.Max(1, Periods.Max(period => Occupancy(cards, period)));
        var placements = new List<DayPlacement>(); var component = new List<DayCard>(); var end = 0;
        // Cards that do not touch each other share the width of the day separately.
        foreach (var card in cards.OrderBy(card => card.Block.StartPeriod).ThenBy(card => card.IsInternational))
        {
            if (card.Block.StartPeriod > end && component.Count > 0) { placements.AddRange(PlaceComponent(component, lanes)); component.Clear(); }
            component.Add(card); end = Math.Max(end, card.Block.EndPeriod);
        }
        if (component.Count > 0) placements.AddRange(PlaceComponent(component, lanes));
        BalancePairs(placements, lanes);
        return new(lanes, placements);
    }
    private static IEnumerable<DayPlacement> PlaceComponent(IReadOnlyList<DayCard> cards, int dayLanes)
    {
        var count = Periods.Max(period => Occupancy(cards, period)); var ends = new int[count];
        // A lane is always free: at most count - 1 earlier cards reach the first period of a card. International lessons go to the right.
        var initial = cards.Select(card =>
        {
            var lane = card.IsInternational ? Array.FindLastIndex(ends, end => end < card.Block.StartPeriod) : Array.FindIndex(ends, end => end < card.Block.StartPeriod);
            ends[lane] = card.Block.EndPeriod; return lane;
        }).ToArray();
        var lanes = OrderedLanes(cards, count, initial);
        var placed = cards.Select((card, index) => new DayPlacement(card, lanes[index], lanes[index], 1)).ToArray();
        for (var index = 0; index < placed.Length; index++)
        {
            double left = 0, right = count;
            for (var other = 0; other < placed.Length; other++)
            {
                if (other == index || !Overlap(cards[other], cards[index])) continue;
                if (placed[other].Lane < placed[index].Lane) left = Math.Max(left, placed[other].End); else right = Math.Min(right, placed[other].Start);
            }
            placed[index] = placed[index] with { Start = left, Width = right - left };
        }
        var ratio = (double)dayLanes / count;
        return placed.Select(item => item with { Start = item.Start * ratio, Width = item.Width * ratio });
    }
    /// <summary>Keeps lessons for everyone left of the overlapping international ones where the number of lanes allows it.</summary>
    private static int[] OrderedLanes(IReadOnlyList<DayCard> cards, int count, int[] initial)
    {
        if (cards.Count > 128 || !Enumerable.Range(0, cards.Count).Any(a => !cards[a].IsInternational
            && Enumerable.Range(0, cards.Count).Any(b => cards[b].IsInternational && initial[a] > initial[b] && Overlap(cards[a], cards[b])))) return initial;
        var bounds = cards.Select(card =>
        {
            var most = Enumerable.Range(card.Block.StartPeriod, card.Block.EndPeriod - card.Block.StartPeriod + 1)
                .Max(period => Occupancy(cards.Where(other => other.IsInternational != card.IsInternational), period));
            return card.IsInternational ? (Lower: most, Upper: count - 1) : (Lower: 0, Upper: count - 1 - most);
        }).ToArray();
        var ends = new int[count]; var lanes = (int[])initial.Clone(); var remaining = 4096;
        bool Place(int index)
        {
            if (index == cards.Count) return true;
            var card = cards[index]; var (lower, upper) = bounds[index];
            for (var earlier = 0; earlier < index; earlier++)
            {
                if (cards[earlier].Block.EndPeriod < card.Block.StartPeriod || cards[earlier].IsInternational == card.IsInternational) continue;
                if (card.IsInternational) lower = Math.Max(lower, lanes[earlier] + 1); else upper = Math.Min(upper, lanes[earlier] - 1);
            }
            for (var step = 0; step <= upper - lower; step++)
            {
                var lane = card.IsInternational ? upper - step : lower + step;
                if (ends[lane] >= card.Block.StartPeriod) continue;
                if (remaining-- <= 0) return false;
                var previous = ends[lane]; ends[lane] = card.Block.EndPeriod; lanes[index] = lane;
                if (Place(index + 1)) return true;
                ends[lane] = previous;
            }
            return false;
        }
        return Place(0) ? lanes : initial;
    }
    /// <summary>Two cards alone in a period share the day evenly when both whole cards still clear every neighbor.</summary>
    private static void BalancePairs(List<DayPlacement> placements, int lanes)
    {
        if (lanes <= 2) return;
        var half = lanes / 2.0;
        foreach (var period in Periods)
        {
            var pair = Enumerable.Range(0, placements.Count).Where(index => placements[index].Card.Block.StartPeriod <= period && period <= placements[index].Card.Block.EndPeriod)
                .OrderBy(index => placements[index].Lane).ToArray();
            if (pair.Length != 2) continue;
            bool Fits(double start, double end, int index) => Enumerable.Range(0, placements.Count).All(other => pair.Contains(other)
                || !Overlap(placements[other].Card, placements[index].Card)
                || (placements[other].Lane < placements[index].Lane ? placements[other].End <= start : placements[other].Start >= end));
            if (!Fits(0, half, pair[0]) || !Fits(half, lanes, pair[1])) continue;
            placements[pair[0]] = placements[pair[0]] with { Start = 0, Width = half };
            placements[pair[1]] = placements[pair[1]] with { Start = half, Width = half };
        }
    }
}
