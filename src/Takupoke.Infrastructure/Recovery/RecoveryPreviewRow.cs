using Takupoke.Core;

namespace Takupoke.Infrastructure.Recovery;

public sealed record RecoveryPreviewLesson(string Subject, string Teacher, string Room, string? SavedClass);
/// <summary>One printed cell as the user checks it. An empty cell has no lessons.</summary>
public sealed record RecoveryPreviewRow(string Day, int First, int Last, IReadOnlyList<RecoveryPreviewLesson> Lessons, TimeRange? Time)
{
    /// <summary>Every cell of a class in day and period order, so that nothing adopted stays unseen.</summary>
    public static IReadOnlyList<RecoveryPreviewRow> Of(RecoveryDocument document, RecoveryResult result, string className)
    {
        var results = result.Cells.ToDictionary(c => c.CellId);
        return [.. document.Cells.Where(c => c.Slots.Any(slot => slot.ClassName == className)).Select(cell =>
        {
            var day = cell.Slots[0].Day; int first = cell.Slots.Min(s => s.Period), last = cell.Slots.Max(s => s.Period);
            var clock = first == last ? document.Times.GetValueOrDefault($"{day}:{first}") : document.SpanTimes.GetValueOrDefault($"{day}:{first}-{last}");
            var lessons = results[cell.Id].Lessons.Select(l =>
            {
                var saved = ClassAssignment.Assign(new NormalLesson(className, 1, first, new(l.Subject.Value, l.Teacher.Value, l.Room.Value), "", cell.Page)).ClassName;
                return new RecoveryPreviewLesson(l.Subject.Value, l.Teacher.Value, l.Room.Value, saved == className ? null : saved);
            });
            return new RecoveryPreviewRow(day, first, last, [.. lessons], clock is null ? null : TimeRange.Parse(clock));
        }).OrderBy(r => r.Day, StringComparer.Ordinal).ThenBy(r => r.First)];
    }
}
