using System.Globalization;
using Takupoke.Core;
using Takupoke.Infrastructure.Materials;
using Takupoke.Infrastructure.Storage;

namespace Takupoke.Infrastructure.Recovery;

/// <summary>Turns a confirmed result into the same saved analysis the ordinary parser makes.</summary>
public static class RecoveryConversion
{
    /// <summary>A recovered table belongs to one half year, as the stored school data does.</summary>
    public static bool MatchesPeriod(RecoveryDocument document, SchoolDataPeriod period) => document.SchoolYear == period.SchoolYear
        && (document.Kind == RecoveryKind.Timetable ? document.Term == (period.Half == 1 ? "前期" : "後期")
            : document.Days.Count > 0 && document.Days.All(day => SchoolDate.TryParse(day, out var date) && SchoolDataPeriod.FromInstant(date.AtJapanTime()) == period));

    public static MaterialAnalysis Analysis(SourceRecord source, RecoveryAdopted adopted)
    {
        var document = adopted.Document;
        var analysis = new MaterialAnalysis(source.Id, source.Kind, MaterialCoordinator.ParserVersion(source.Kind), source.Digest, source.OriginalName, adopted.Acceptance.AcceptedAt, document.SchoolYear) { Recovery = adopted };
        return document.Kind == RecoveryKind.Timetable ? analysis with { Timetable = Timetable(document, adopted.Result) } : analysis with { Special = Special(document, adopted.Result) };
    }
    /// <summary>The saved analysis for the present app version, only if it is still exactly what the confirmed result gives.</summary>
    public static MaterialAnalysis? Renew(MaterialAnalysis saved, SourceRecord source, CancellationToken token = default)
    {
        if (saved.Recovery is not { } adopted || saved.SourceDigest != source.Digest || saved.Kind != source.Kind || adopted.Document?.Kind != RecoveryRules.KindOf(source.Kind)
            || !RecoveryValidator.CanReuse(adopted, source.Digest, token)) return null;
        var current = Analysis(source, adopted);
        return saved.ParsedAt == current.ParsedAt && saved.SchoolYear == current.SchoolYear && Same(saved.Timetable, current.Timetable) && Same(saved.Special, current.Special) ? current : null;
    }
    public static bool VerifiedSpecial(MaterialAnalysis saved, CancellationToken token)
    {
        if (saved.Recovery is not { } adopted || saved.Special is null) return true;
        return adopted.Document.Kind == RecoveryRules.KindOf(saved.Kind)
            && RecoveryValidator.Verified(adopted, saved.SourceDigest, true, token)
            && Same(saved.Special, Special(adopted.Document, adopted.Result));
    }
    private static bool Same<T>(T first, T second) => DataCodec.Encode(first).AsSpan().SequenceEqual(DataCodec.Encode(second));

    private static IEnumerable<(RecoveryCell Cell, RecoverySlot Slot, string[] Lines)> Lessons(RecoveryDocument document, RecoveryResult result)
    {
        var cells = document.Cells.ToDictionary(c => c.Id);
        return result.Cells.Where(c => c.State == RecoveryValueState.Present).SelectMany(output => cells[output.CellId].Slots.SelectMany(slot =>
            output.Lessons.Select(lesson => (cells[output.CellId], slot, lesson.Fields.Select(f => f.Value).ToArray()))));
    }
    public static TimetableAnalysis Timetable(RecoveryDocument document, RecoveryResult result) => new(document.SchoolYear, document.Term,
        [.. Lessons(document, result).Select(l => ClassAssignment.Assign(new NormalLesson(l.Slot.ClassName, int.Parse(l.Slot.Day, CultureInfo.InvariantCulture), l.Slot.Period,
            new(l.Lines[0], l.Lines[1], l.Lines[2]), string.Join("\n", l.Lines), l.Cell.Page)))]);
    public static SpecialAnalysis Special(RecoveryDocument document, RecoveryResult result)
    {
        TimeRange? Clock(string? value) => value is null ? null : TimeRange.Parse(value);
        string[] days = [.. document.Days.Order(StringComparer.Ordinal)];
        var lessons = Lessons(document, result).Select(l =>
        {
            var first = l.Cell.Slots.Min(s => s.Period); var last = l.Cell.Slots.Max(s => s.Period);
            var clock = first == last ? document.Times.GetValueOrDefault($"{l.Slot.Day}:{first}") : document.SpanTimes.GetValueOrDefault($"{l.Slot.Day}:{first}-{last}");
            return ClassAssignment.Assign(new SpecialLesson(l.Slot.Day, l.Slot.ClassName, l.Slot.Period, first, last, Clock(clock), l.Lines, l.Cell.Page));
        });
        var firstDay = document.ClockDays()[0];
        var times = Enumerable.Range(1, document.Kind == RecoveryKind.Exam ? 6 : 8).ToDictionary(p => p, p => Clock(document.Times[$"{firstDay}:{p}"])!);
        var scopes = document.Cells.GroupBy(c => c.Page).OrderBy(g => g.Key).Select(page => new SpecialScope(page.Key,
            [.. page.SelectMany(c => c.Slots).Select(s => s.ClassName).Distinct().Order(StringComparer.Ordinal)], [.. page.SelectMany(c => c.Slots).Select(s => s.Day).Distinct().Order(StringComparer.Ordinal)]));
        var spans = new Dictionary<string, TimeRange>();
        foreach (var key in document.ExplicitSpanTimeKeys ?? []) { var binding = document.ClockBindings[key]; spans[$"{binding.SpanStart}-{binding.SpanEnd}"] = Clock(document.SpanTimes[key])!; }
        return new(document.Kind == RecoveryKind.Exam ? MaterialKind.Exam : MaterialKind.ExamReturn, document.SchoolYear, days, [.. document.Classes.Order(StringComparer.Ordinal)], times,
            [.. lessons], document.Kind == RecoveryKind.Return ? firstDay : null, [.. scopes], spans);
    }
}
