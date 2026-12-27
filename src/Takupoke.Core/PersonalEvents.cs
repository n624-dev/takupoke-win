using System.Text;

namespace Takupoke.Core;

/// <summary>An sRGB color, with components from 0 to 1.</summary>
public sealed record PersonalEventColor(double Red, double Green, double Blue);

/// <summary>An event read from the user's calendars. It is shown over the timetable and never sent
/// or used to judge lessons, cancellations or changes.</summary>
public sealed record PersonalEvent(string Id, string Title, string CalendarTitle, string? Location, PersonalEventSpan Span, PersonalEventColor? Color = null)
{
    // For ordering only. Keep the unabridged value out of public properties and record output.
    internal string OriginalTitle { get; init; } = Title;
}
public abstract record PersonalEventSpan
{
    private PersonalEventSpan() { }
    /// <summary>Calendar days without a time; both ends are included.</summary>
    public sealed record AllDay(DateOnly First, DateOnly Last) : PersonalEventSpan;
    public sealed record Timed(DateTimeOffset Start, DateTimeOffset End) : PersonalEventSpan;
}

/// <summary>Minutes from midnight in Japan. The end is not included.</summary>
public readonly record struct MinuteRange(int Start, int End)
{
    public bool IsEmpty => Start == End;
    public bool Contains(int minute) => Start <= minute && minute < End;
    public bool Overlaps(MinuteRange other) => !IsEmpty && !other.IsEmpty && Start < other.End && other.Start < End;
    public static MinuteRange? From(TimeRange? time) => time is not null && TimeRange.TryMinutes(time.Start, out var start)
        && TimeRange.TryMinutes(time.End, out var end) && start < end ? new(start, end) : null;
}

/// <summary>The part of an event on one day. No minutes means an all-day event.</summary>
public sealed record PersonalEventItem(PersonalEvent Event, MinuteRange? Minutes)
{
    public string Time => Minutes is not { } minutes ? Tr("終日") : minutes.IsEmpty ? Clock(minutes.Start) : Clock(minutes.Start) + (IsEnglish ? "–" : "～") + Clock(minutes.End);
    /// <summary>The end of a day is 24:00.</summary>
    public static string Clock(int minute) => FormattableString.Invariant($"{minute / 60:00}:{minute % 60:00}");
    /// <summary>Without a leading zero, for narrow places.</summary>
    public static string ShortClock(int minute) => FormattableString.Invariant($"{minute / 60}:{minute % 60:00}");
}

public static class PersonalEventDay
{
    public const int Minutes = 24 * 60;

    /// <summary>The part of each event on the day: all-day events first, then by start, end and title.</summary>
    public static IReadOnlyList<PersonalEventItem> Items(IEnumerable<PersonalEvent> events, DateOnly day)
    {
        var midnight = day.AtJapanTime();
        PersonalEventItem? Item(PersonalEvent value)
        {
            if (value.Span is PersonalEventSpan.AllDay days) return days.First <= day && day <= days.Last ? new(value, null) : null;
            var span = (PersonalEventSpan.Timed)value.Span;
            if (span.Start > span.End) return null;
            var lower = Math.Floor((span.Start - midnight).TotalMinutes);
            // Seconds of a started minute still belong to the event.
            var upper = Math.Ceiling((span.End - midnight).TotalMinutes);
            // An event without a length belongs to the minute it starts in.
            if (lower == upper ? lower is < 0 or >= Minutes : lower >= Minutes || upper <= 0) return null;
            return new(value, new((int)Math.Max(0, lower), (int)Math.Min(Minutes, upper)));
        }
        return events.Select(Item).OfType<PersonalEventItem>()
            .OrderBy(item => item.Minutes?.Start ?? -1).ThenBy(item => item.Minutes?.End ?? -1)
            .ThenBy(item => item.Event.OriginalTitle, TextOrder).ThenBy(item => item.Event.Id, TextOrder).ToArray();
    }

    /// <summary>Whether a timed event overlaps any of the minutes a lesson is in session.</summary>
    public static bool Overlaps(PersonalEventItem item, IEnumerable<MinuteRange> lesson) => item.Minutes is { } minutes
        && lesson.Any(range => minutes.IsEmpty ? range.Contains(minutes.Start) : minutes.Overlaps(range));

    /// <summary>Unicode order of the normalized text, independent of the PC's language.</summary>
    private static readonly Comparer<string> TextOrder = Comparer<string>.Create((left, right) =>
        ReferenceEquals(left, right) ? 0 : Encoding.UTF8.GetBytes(Normalized(left)).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(Normalized(right))));
    internal static string Normalized(string value) { try { return value.Normalize(NormalizationForm.FormC); } catch (ArgumentException) { return value; } }
}

/// <summary>How an event from exactly a lesson's start to a lesson's end is drawn.</summary>
public enum PersonalEventExactStyle
{
    /// <summary>A frame with the event's name, so that the lesson stays readable.</summary>
    Frame,
    /// <summary>A box over the lesson, like every other event.</summary>
    Filled
}

/// <summary>The place of one card.</summary>
/// <param name="FirstRow">The first row it covers, from 0.</param>
/// <param name="Minutes">The time its card shows, which on exam days can differ from the rows'; null when it is not confirmed.</param>
public sealed record PersonalEventLesson(int FirstRow, int LastRow, MinuteRange? Minutes);

/// <param name="Periods">The minutes of each row on this day; null when the row has no known time.</param>
public sealed record PersonalEventGridDay(IReadOnlyList<PersonalEventItem> Items, IReadOnlyList<MinuteRange?> Periods, IReadOnlyList<PersonalEventLesson> Lessons)
{
    internal MinuteRange? Minutes(int row) => row >= 0 && row < Periods.Count ? Periods[row] : null;

    /// <summary>The place of the lessons that start and end at exactly this time, from the top of the first one's rows to
    /// the bottom of the last one's. What lies between them does not matter, but a parallel lesson that goes on
    /// beyond several lessons would be cut by the frame.</summary>
    internal (double Top, double Bottom)? Card(MinuteRange time, IReadOnlyList<double> origins, IReadOnlyList<double> heights)
    {
        var starts = Lessons.Where(lesson => lesson.Minutes?.Start == time.Start).Select(lesson => lesson.FirstRow).ToArray();
        var ends = Lessons.Where(lesson => lesson.Minutes?.End == time.End).Select(lesson => lesson.LastRow).ToArray();
        if (starts.Length == 0 || ends.Length == 0) return null;
        if (Lessons.All(lesson => lesson.Minutes != time) && Lessons.Any(lesson => lesson.Minutes is { } minutes
            && minutes.Overlaps(time) && (minutes.Start < time.Start || minutes.End > time.End))) return null;
        var first = starts.Min(); var last = ends.Max();
        if (first > last || first < 0 || last >= heights.Count) return null;
        return (origins[first], origins[last] + heights[last]);
    }
}

public abstract record PersonalEventBoxStyle
{
    private PersonalEventBoxStyle() { }
    /// <summary>Drawn on top. Events that would cover each other share the width.</summary>
    public sealed record Filled(int Lane, int Lanes) : PersonalEventBoxStyle;
    /// <summary>From exactly the start of a lesson to the end of the same or a later one. Events with the same time are nested.</summary>
    public sealed record Frame(int Index, int Count) : PersonalEventBoxStyle;
    /// <summary>While the layer is off: a thin line around the lessons that a frame takes, without its name.</summary>
    public sealed record Outline(int Index) : PersonalEventBoxStyle;
}
public sealed record PersonalEventBox(PersonalEventItem Item, double Y, double Height, PersonalEventBoxStyle Style)
{ public double Bottom => Y + Height; }

/// <summary>
/// Where the timed events of a shown week are drawn over its lesson rows.
/// The rows keep their heights and the lessons their places. Time outside the lessons has no labels: it opens
/// only where an event starts or ends, at a fixed height per hour, and time without an event is folded. Every day
/// shares these openings, so events of different days stay in the order of their times.
/// </summary>
public sealed class PersonalEventGrid
{
    public const double HourHeight = 28;
    /// <summary>An event is as high as its time; only one of a few minutes grows to this, to be seen and touched.</summary>
    public const double MinimumHeight = 6;
    /// <summary>The least of it that is left between two other events.</summary>
    private const double LeastHeight = 3;
    private const double Fold = 6;
    /// <summary>A break shorter than this keeps the ordinary space between two rows.</summary>
    private const int OpenedBreak = 30;

    public IReadOnlyList<double> RowOrigins { get; }
    public double Height { get; }
    /// <summary>The boxes of each day, in the order of the given days.</summary>
    public IReadOnlyList<IReadOnlyList<PersonalEventBox>> Days { get; }

    private readonly record struct Point(int Minute, double Y);
    private readonly record struct Interval(int After, int Before);

    /// <summary>A stretch of time outside the lessons, shared by all days.</summary>
    private sealed record Opening(IReadOnlyList<Point> Points, double End)
    {
        private double Y(int minute) => PersonalEventGrid.Y(minute, Points, startsEvent: true);
        /// <summary>The part between two minutes of one day, whose lessons can end or start at other times than on other days.</summary>
        public IEnumerable<Point> Between(int first, int last) =>
            [new(first, Y(first)), .. Points.Where(point => first < point.Minute && point.Minute < last), new(last, Y(last))];
    }

    /// <param name="rowHeights">Empty for a week without lessons, where the whole day is one opening.</param>
    public PersonalEventGrid(IReadOnlyList<PersonalEventGridDay> days, IReadOnlyList<double> rowHeights, double spacing, double scale,
        PersonalEventExactStyle exactStyle = PersonalEventExactStyle.Frame)
    {
        var timed = days.Select(day => day.Items.Where(item => item.Minutes is not null).ToArray()).ToArray();
        var all = timed.SelectMany(items => items).Select(item => item.Minutes!.Value).ToArray();
        var rows = rowHeights.Count;

        Opening? Open(IReadOnlyList<Interval?> intervals, double top, bool afterRow, bool beforeRow)
        {
            var inner = new SortedSet<int>();
            for (var day = 0; day < days.Count; day++)
            {
                if (intervals[day] is not { } interval) continue;
                foreach (var item in timed[day])
                {
                    var minutes = item.Minutes!.Value;
                    foreach (var minute in new[] { minutes.Start, minutes.End }) if (interval.After < minute && minute < interval.Before) inner.Add(minute);
                    // An event that takes the whole break needs it open, too.
                    if (!minutes.IsEmpty && interval.After <= minutes.Start && minutes.End <= interval.Before) { inner.Add(minutes.Start); inner.Add(minutes.End); }
                }
            }
            if (inner.Count == 0) return null;
            var lower = afterRow ? Math.Min(inner.Min, intervals.Min(interval => interval?.After) ?? inner.Min) : inner.Min;
            var upper = beforeRow ? Math.Max(inner.Max, intervals.Max(interval => interval?.Before) ?? inner.Max) : inner.Max;
            inner.Add(lower); inner.Add(upper);
            var marks = inner.ToArray();
            var points = new List<Point> { new(lower, top) };
            for (var index = 1; index < marks.Length; index++)
            {
                var (start, end) = (marks[index - 1], marks[index]);
                var length = (end - start) / 60.0 * HourHeight;
                if (!all.Any(minutes => minutes.Start <= start && end <= minutes.End))
                {
                    // The space beside a row is part of the fold.
                    var besideRow = afterRow && start == lower || beforeRow && end == upper;
                    length = Math.Min(length, besideRow ? Fold - 2 : Fold);
                }
                points.Add(new(end, points[^1].Y + length * scale));
            }
            // An event of a few minutes is taller than its time. Only the space after the opening grows, not the time itself.
            var bottom = points[^1].Y;
            for (var day = 0; day < days.Count; day++)
            {
                if (intervals[day] is not { } interval) continue;
                foreach (var item in timed[day])
                {
                    var minutes = item.Minutes!.Value;
                    if (interval.After > minutes.Start || minutes.End > upper || minutes.Start >= upper && beforeRow) continue;
                    bottom = Math.Max(bottom, Y(minutes.Start, points, startsEvent: true) + MinimumHeight * scale + (beforeRow ? (Fold - 2) * scale : 0));
                }
            }
            return new(points, bottom);
        }

        var origins = new List<double>();
        double y = 0;
        var openings = new Dictionary<int, Opening>();  // By the row they follow; -1 before the first row.
        const int endOfDay = PersonalEventDay.Minutes + 1;
        var clocked = days.Select(day => Enumerable.Range(0, rows).Where(row => day.Minutes(row) is not null).ToArray()).ToArray();
        var before = days.Select((day, index) => (Interval?)new Interval(-1, clocked[index].Length == 0 ? endOfDay : day.Minutes(clocked[index][0])!.Value.Start)).ToArray();
        if (Open(before, 0, afterRow: false, beforeRow: rows > 0) is { } early)
        {
            openings[-1] = early;
            y = early.End + (rows == 0 ? 0 : spacing);
        }
        for (var row = 0; row < rows; row++)
        {
            origins.Add(y);
            y += rowHeights[row] + spacing;
            var last = row == rows - 1;
            var intervals = days.Select((day, index) =>
            {
                if (last) return clocked[index].Length == 0 ? (Interval?)null : new Interval(day.Minutes(clocked[index][^1])!.Value.End, endOfDay);
                return day.Minutes(row)?.End is { } end && day.Minutes(row + 1)?.Start is { } start && start - end >= OpenedBreak ? new Interval(end, start) : null;
            }).ToArray();
            if (Open(intervals, y, afterRow: true, beforeRow: !last) is { } opening)
            {
                openings[row] = opening;
                y = opening.End + spacing;
            }
        }
        if (rows > 0) y -= spacing;

        IReadOnlyList<PersonalEventBox> Boxes(int day)
        {
            var points = new List<Point>();
            if (openings.TryGetValue(-1, out var early))
            {
                var limit = before[day]!.Value.Before; var first = early.Points[0].Minute;
                points.AddRange(rows == 0 || first >= limit ? early.Points.Where(point => point.Minute < limit)
                    : early.Between(first, Math.Min(early.Points[^1].Minute, limit)));
            }
            foreach (var row in clocked[day])
            {
                var time = days[day].Minutes(row)!.Value;
                if (time.Start < (points.Count == 0 ? 0 : points[^1].Minute)) continue;
                points.Add(new(time.Start, origins[row]));
                points.Add(new(time.End, origins[row] + rowHeights[row]));
                if (row != rows - 1 && openings.TryGetValue(row, out var opening) && days[day].Minutes(row + 1)?.Start is { } next && next - time.End >= OpenedBreak)
                    points.AddRange(opening.Between(time.End, next));
            }
            if (rows > 0 && points.Count > 0 && openings.TryGetValue(rows - 1, out var late))
            {
                var end = points[^1].Minute;
                points.AddRange(late.Between(end, Math.Max(end, late.Points[^1].Minute)));
            }
            if (points.Count == 0) return [];
            var minimum = MinimumHeight * scale;
            (PersonalEventItem Item, MinuteRange Minutes, double Y, double Bottom) Place(PersonalEventItem item)
            {
                var minutes = item.Minutes!.Value;
                var top = Y(minutes.Start, points, startsEvent: true);
                var own = minutes.IsEmpty ? top : Y(minutes.End, points, startsEvent: false);
                var bottom = Math.Max(Math.Max(top, own), top + minimum);
                // What a short event grows by ends at the next event and goes on above its start instead, down to the
                // event before it, so that only events at the same time share the width.
                if (own - top >= minimum) return (item, minutes, top, bottom);
                var others = timed[day].Select(other => other.Minutes!.Value).Where(other => other != minutes).ToArray();
                var next = others.Where(other => other.Start > minutes.Start && other.Start >= minutes.End)
                    .Select(other => Y(other.Start, points, startsEvent: true)).DefaultIfEmpty(double.PositiveInfinity).Min();
                if (next >= bottom) return (item, minutes, top, bottom);
                bottom = Math.Max(own, next);
                var previous = others.Where(other => other.Start < minutes.Start && other.End <= minutes.Start)
                    .Select(other => Math.Max(Y(other.End, points, startsEvent: false), Math.Min(top, Y(other.Start, points, startsEvent: true) + minimum)))
                    .DefaultIfEmpty(0).Max();
                top = Math.Min(top, Math.Max(previous, bottom - minimum));
                return (item, minutes, top, Math.Max(bottom, top + LeastHeight * scale));
            }
            var placed = timed[day].Select(Place).ToArray();
            var styles = new PersonalEventBoxStyle?[placed.Length];
            // Events from exactly the start of a lesson to the end of the same or a later one, with nothing else beside
            // them. One that starts or ends at another time is an ordinary box.
            if (exactStyle == PersonalEventExactStyle.Frame)
                foreach (var group in Enumerable.Range(0, placed.Length).GroupBy(index => placed[index].Minutes))
                {
                    if (days[day].Card(group.Key, origins, rowHeights) is null
                        || placed.Any(other => other.Minutes != group.Key && other.Minutes.Overlaps(group.Key))) continue;
                    var members = group.ToArray();
                    for (var index = 0; index < members.Length; index++) styles[members[index]] = new PersonalEventBoxStyle.Frame(index, members.Length);
                }
            // The others share the width while their boxes touch the same height.
            var touching = new List<(int Index, int Lane)>(); var ends = new List<double>();
            void Close()
            {
                foreach (var (index, lane) in touching) styles[index] = new PersonalEventBoxStyle.Filled(lane, ends.Count);
                touching.Clear(); ends.Clear();
            }
            foreach (var index in Enumerable.Range(0, placed.Length).Where(index => styles[index] is null)
                .OrderBy(index => placed[index].Y).ThenBy(index => placed[index].Bottom).ThenBy(index => index).ToArray())
            {
                var box = placed[index];
                if (ends.Count > 0 && box.Y >= ends.Max() - 0.1) Close();
                var lane = ends.FindIndex(end => end <= box.Y + 0.1);
                if (lane < 0) { lane = ends.Count; ends.Add(box.Bottom); } else ends[lane] = box.Bottom;
                touching.Add((index, lane));
            }
            Close();
            return placed.Select((box, index) => styles[index] is PersonalEventBoxStyle.Frame && days[day].Card(box.Minutes, origins, rowHeights) is { } card
                ? new PersonalEventBox(box.Item, card.Top, card.Bottom - card.Top, styles[index]!)
                : new PersonalEventBox(box.Item, box.Y, box.Bottom - box.Y, styles[index] ?? new PersonalEventBoxStyle.Filled(0, 1))).ToArray();
        }
        Days = Enumerable.Range(0, days.Count).Select(Boxes).ToArray();
        RowOrigins = origins;
        Height = Math.Max(y, Days.SelectMany(boxes => boxes).Select(box => box.Bottom).DefaultIfEmpty(0).Max());
    }

    /// <summary>What stays while the layer is off: a thin outline where the layer shows frames. The rows keep their places. Every event has its own.</summary>
    public static IReadOnlyList<IReadOnlyList<PersonalEventBox>> Outlines(IReadOnlyList<PersonalEventGridDay> days, IReadOnlyList<double> rowHeights,
        double spacing, double scale, PersonalEventExactStyle exactStyle = PersonalEventExactStyle.Frame)
    {
        var origins = new List<double> { 0 };
        foreach (var height in rowHeights) origins.Add(origins[^1] + height + spacing);
        var shown = new PersonalEventGrid(days, rowHeights, spacing, scale, exactStyle).Days;
        return days.Select((day, index) => (IReadOnlyList<PersonalEventBox>)shown[index].Select(box =>
            box.Style is PersonalEventBoxStyle.Frame frame && box.Item.Minutes is { } minutes && day.Card(minutes, origins, rowHeights) is { } card
                ? new PersonalEventBox(box.Item, card.Top, card.Bottom - card.Top, new PersonalEventBoxStyle.Outline(frame.Index)) : null)
            .OfType<PersonalEventBox>().ToArray()).ToArray();
    }

    /// <summary>Two rows can meet at one minute: an event starts at the lower row and ends at the upper one.</summary>
    private static double Y(int minute, IReadOnlyList<Point> points, bool startsEvent)
    {
        double? exact = null; var next = -1;
        for (var index = 0; index < points.Count; index++)
        {
            var point = points[index];
            if (point.Minute == minute) exact = exact is not { } value ? point.Y : startsEvent ? Math.Max(value, point.Y) : Math.Min(value, point.Y);
            if (next < 0 && point.Minute > minute) next = index;
        }
        if (exact is { } found) return found;
        if (next < 0) return points.Count == 0 ? 0 : points[^1].Y;
        if (next == 0) return points[0].Y;
        var from = points[next - 1]; var to = points[next];
        return from.Y + (to.Y - from.Y) * (minute - from.Minute) / (to.Minute - from.Minute);
    }
}
