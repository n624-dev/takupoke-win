using System.Globalization;
using System.Text.RegularExpressions;
using Takupoke.Core;
using Takupoke.Infrastructure.Parsing;

namespace Takupoke.Infrastructure.Recovery;

public sealed partial class RecoveryDocumentBuilder
{
    [GeneratedRegex(@"([1-8](?:[・･][1-8]時限連続|時限目))([0-9]{1,2}:[0-9]{2})[~〜～]([0-9]{1,2}:[0-9]{2})")] private static partial Regex ClockPattern();
    private readonly SortedSet<string> _explicitSpans = new(StringComparer.Ordinal);
    private Dictionary<string, string>? _agreedSpans;
    private sealed record PrintedClock(string Value, string Id, RecoveryClockBinding Binding);

    internal static string ClockText(TimeRange range) => range.Start + "〜" + range.End;
    private static string PrintedTime(string value)
    {
        int[] parts = [.. value.Split(':').Select(p => int.Parse(p, CultureInfo.InvariantCulture))];
        return parts[0] <= 23 && parts[1] <= 59 ? parts[0].ToString("00", CultureInfo.InvariantCulture) + ":" + parts[1].ToString("00", CultureInfo.InvariantCulture) : throw Ambiguous();
    }

    /// <summary>The clock chart of an exam or return page, and the note that gives the other return days their ordinary times.</summary>
    private void ReadClocks(Sheet sheet)
    {
        var remaining = PdfGrid.Rows(sheet.Remaining);
        string[] days = _kind == RecoveryKind.Return ? [.. sheet.Horizontal.Select(a => a.Value)]
            : [.. sheet.Vertical.Select(a => a.Value).Order(StringComparer.Ordinal)];
        var first = DateOnly.ParseExact(days[0], "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var heading = _kind == RecoveryKind.Exam ? "試験時間割" : $"{first.Month}月{first.Day}日の時間割は以下のとおりです。";
        var headingRow = remaining.FirstOrDefault(row => _kind == RecoveryKind.Return
            ? PdfScheduleParser.HasReturnNote(PdfScheduleParser.ReturnNoteKey(RecoveryText.Joined(row)), heading)
            : RecoveryText.Joined(row).Contains(heading, StringComparison.Ordinal)) ?? throw Unsupported("P05");
        var headingGlyphs = Extract(heading, headingRow); var headingId = Add(sheet, headingGlyphs);
        _commonClockEvidence.Add(headingId); _commonClockRegions[sheet.Number] = Above(sheet, RecoveryBox.Of(headingGlyphs));

        var clocks = new Dictionary<int, PrintedClock>(); var spans = new Dictionary<string, PrintedClock>();
        foreach (var row in remaining)
        {
            var raw = RecoveryText.Joined(row); var matches = ClockPattern().Matches(raw).ToArray();
            var key = RecoveryText.Key(raw); var bounded = key == raw ? matches : ClockPattern().Matches(key).ToArray();
            // 「1・2・3時限連続」 must not be read as 「2・3時限連続」.
            if (PdfScheduleParser.WholeNumericHeadings(key, bounded, []).Count != bounded.Length) throw Ambiguous("P05");
            foreach (var match in matches) ReadClock(sheet, row, match, clocks, spans);
        }
        if (clocks.Count != _count) throw Unsupported("P05");
        var printed = spans.ToDictionary(p => p.Key, p => p.Value.Value);
        if (_agreedSpans is not null && (_agreedSpans.Count != printed.Count || printed.Any(p => _agreedSpans.GetValueOrDefault(p.Key) != p.Value))) throw Ambiguous("P05");
        _agreedSpans = printed;
        string[] notes = [];
        if (_kind == RecoveryKind.Return)
        {
            var rows = remaining.Where(row => RecoveryText.Joined(row).Contains("通常の授業日どおりの授業時間", StringComparison.Ordinal)).ToArray();
            if (rows.Length != 1) throw Ambiguous();
            notes = [headingId, Add(sheet, rows[0])]; _noteEvidence.AddRange(notes);
        }
        foreach (var day in days)
        {
            var ordinary = _kind == RecoveryKind.Return && day != days[0];
            for (var period = 1; period <= _count; period++)
            {
                var key = $"{day}:{period}";
                if (!ordinary) { Bind(_times, key, day, clocks[period]); continue; }
                _times[key] = ClockText(ScheduleTimes.Normal[period]);
                if (!_clockEvidence.ContainsKey(key)) _clockEvidence[key] = [.. notes];
            }
            if (ordinary) continue;
            foreach (var (span, clock) in spans.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                Bind(_spanTimes, $"{day}:{span}", day, clock); _explicitSpans.Add($"{day}:{span}");
                if (!_timeEvidence.Contains(clock.Id)) _timeEvidence.Add(clock.Id);
            }
        }
        foreach (var cell in _cells.Where(c => c.Page == sheet.Number && c.Slots.Count > 1)) DeriveSpan(cell);
    }
    private void ReadClock(Sheet sheet, IReadOnlyList<PdfGlyph> row, Match match, Dictionary<int, PrintedClock> clocks, Dictionary<string, PrintedClock> spans)
    {
        var label = match.Groups[1].Value; var time = match.Value[label.Length..];
        var labelGlyphs = Extract(label, row); var timeGlyphs = Extract(time, row);
        var labelId = Add(sheet, labelGlyphs); var timeId = Add(sheet, timeGlyphs);
        var first = label[0] - '0'; var last = label.Contains("連続", StringComparison.Ordinal) ? label[2] - '0' : first;
        if (first > last || last > _count) throw Ambiguous();
        var clock = new PrintedClock(PrintedTime(match.Groups[2].Value) + "〜" + PrintedTime(match.Groups[3].Value), timeId,
            new(sheet.Number, RecoveryBox.Of(timeGlyphs), "", first, last, [labelId], Left(sheet, RecoveryBox.Of(labelGlyphs)), CommonScope: true));
        if (first < last) { if (!spans.TryAdd($"{first}-{last}", clock)) throw Ambiguous(); return; }
        if (!clocks.TryAdd(first, clock)) throw Ambiguous();
        Append(_periodEvidence, first, labelId); _timeEvidence.Add(timeId);
    }
    /// <summary>Every page repeats the chart; all of them must agree before one is used.</summary>
    private void Bind(Dictionary<string, string> times, string key, string day, PrintedClock clock)
    {
        if (times.TryGetValue(key, out var known) && known != clock.Value) throw Ambiguous();
        times[key] = clock.Value; Append(_clockEvidence, key, clock.Id);
        var binding = clock.Binding with { Day = day };
        if (_clockBindings.TryAdd(key, binding)) return;
        if (!_clockReplicas.TryGetValue(key, out var replicas)) _clockReplicas[key] = replicas = [];
        replicas.Add(binding);
    }
    /// <summary>A merged cell without its own printed clock runs from its first period's start to its last period's end.</summary>
    private void DeriveSpan(RecoveryCell cell)
    {
        var day = cell.Slots[0].Day; var first = cell.Slots.Min(s => s.Period); var last = cell.Slots.Max(s => s.Period); var key = $"{day}:{first}-{last}";
        if (_explicitSpans.Contains(key)) return;
        if (!_times.TryGetValue($"{day}:{first}", out var start) || !_times.TryGetValue($"{day}:{last}", out var end)) throw Ambiguous();
        RecoverySource[] evidence = [.. _clockEvidence[$"{day}:{first}"].Concat(_clockEvidence[$"{day}:{last}"]).Distinct().Select(id => _positions[id]).Order().Select(i => _sources[i])];
        if (evidence.Length == 0) throw Ambiguous();
        var page = _clockBindings.GetValueOrDefault($"{day}:{first}")?.Page ?? evidence[0].Page;
        evidence = [.. evidence.Where(s => s.Page == page)];
        if (evidence.Length == 0) throw Ambiguous();
        var x = evidence.Min(s => s.Box.X); var y = evidence.Min(s => s.Box.Y);
        var box = new RecoveryBox(x, y, evidence.Max(s => s.Box.Right) - x, evidence.Max(s => s.Box.Bottom) - y);
        _spanTimes[key] = start.Split('〜')[0] + "〜" + end.Split('〜')[^1];
        _clockEvidence[key] = [.. evidence.Select(s => s.Id)];
        _clockBindings[key] = new(page, box, day, first, last, [], new(page, box, RecoveryHeaderAxis.Above), DerivedSpan: true);
    }
}
