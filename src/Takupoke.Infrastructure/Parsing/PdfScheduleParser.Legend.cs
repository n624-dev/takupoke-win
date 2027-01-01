using System.Text.RegularExpressions;
using Takupoke.Core;

namespace Takupoke.Infrastructure.Parsing;

public static partial class PdfScheduleParser
{
    public static RoomLegend? ReadLegend(IEnumerable<PdfPageLayout> pages, CancellationToken token = default, bool unmarked = false)
    {
        var rooms = new List<RoomLegend.Room>();
        var electives = new List<RoomLegend.Elective>();
        foreach (var page in pages)
        {
            token.ThrowIfCancellationRequested();
            var marks = page.Glyphs.Where(g => g.Text.Trim() is "*" or "＊").ToArray();
            if (marks.Length > 100) marks = [];
            foreach (var mark in marks.OrderBy(g => g.Cy))
            {
                token.ThrowIfCancellationRequested();
                var row = page.Glyphs.Where(g => Math.Abs(g.Cy - mark.Cy) <= Math.Max(mark.Height * .4, 1)).ToArray();
                if (row.Any(g => g.Cx < mark.Cx && !string.IsNullOrWhiteSpace(g.Text))) continue;
                string text;
                try { text = PdfGrid.Key(Joined(LegendOrder(row))); }
                catch (ArgumentException) { continue; }
                if (!text.StartsWith('*')) continue;
                foreach (var item in text[1..].Split('/', StringSplitOptions.RemoveEmptyEntries))
                {
                    var pairs = item.Split(',', StringSplitOptions.RemoveEmptyEntries);
                    if (pairs.Length > 1)
                    {
                        var parts = pairs.Select(p => p.Split(':')).ToArray();
                        if (parts.All(p => p is [{ Length: > 0 }, { Length: > 0 }]))
                            foreach (var pair in parts)
                                if (!electives.Any(e => e.Option == pair[0])) {
                                    electives.Add(new(pair[0], pair[1]));
                                    if (electives.Count > 200) return null;
                                }
                        continue;
                    }
                    if (ParseRoom(item) is not { } room) continue;
                    if (!rooms.Contains(room)) rooms.Add(room);
                    if (rooms.Count > 200) return null;
                }
            }
            if (!unmarked) continue;
            foreach (var lines in NoteReadings(page))
            {
                var found = false;
                foreach (var line in lines)
                {
                    var items = line.Split('/', StringSplitOptions.RemoveEmptyEntries);
                    if (items.Length == 0 || items.Any(item => item.Contains(','))) continue;
                    var parsed = items.Select(ParseRoom).OfType<RoomLegend.Room>().ToArray();
                    if (parsed.Length != items.Length || parsed.Any(r => r.Alias is null || r.Place?.IndexOfAny(['棟', '階']) is not >= 0)) continue;
                    found = true;
                    foreach (var room in parsed)
                        if (!rooms.Contains(room)) rooms.Add(room);
                    if (rooms.Count > 200) return null;
                }
                if (found) break;
            }
        }
        var legend = new RoomLegend(rooms, electives);
        return legend.Valid() ? legend : null;
    }

    private static RoomLegend.Room? ParseRoom(string item)
    {
        var colon = item.IndexOf(':');
        if (colon == 0) return null;
        var alias = colon < 0 ? null : item[..colon];
        var name = item[(colon + 1)..];
        string? place = null;
        var open = name.LastIndexOf('(');
        if (name.EndsWith(')') && open >= 0 && open < name.Length - 2)
        {
            place = name[(open + 1)..^1];
            name = name[..open];
        }
        if (alias is null && (place is null || name.Length == 0) || name.Length == 0 && place is null) return null;
        return new(alias, name.Length == 0 ? alias! : name, place);
    }

    private static IEnumerable<string[]> NoteReadings(PdfPageLayout page)
    {
        string[]? content = null;
        try { content = PdfGrid.ContentRows(page.Glyphs).Select(row => PdfGrid.Key(Joined(row))).ToArray(); }
        catch (Exception error) when (error is PdfParseException or ArgumentException) { }
        if (content is not null) yield return content;
        string[] rows;
        try { rows = PdfGrid.Rows(page.Glyphs).Select(row => PdfGrid.Key(Joined(LegendOrder(row.ToArray())))).ToArray(); }
        catch (ArgumentException) { yield break; }
        yield return rows;
    }

    internal static IReadOnlyList<SpecialLesson> ApplyExamRooms(PdfPageLayout page, IReadOnlyList<SpecialLesson> lessons)
    {
        const string remark = @"(?<![0-9])([0-9]{1,2})月([0-9]{1,2})日(?:\([月火水木金土日]\))?の([^。、,]{1,40}?)の試験(?:会場)?は[、,]?([^。]{1,200})。";
        const string single = "^([1-5]年[1-9]組)(?:教室)?で(?:[^0-9、,。]{1,30}のみ)?(?:実施します|実施する|行います|行う)$";
        var pair = "(" + string.Join("|", ClassCatalog.Departments) + ")が([1-5]年[1-9]組)(?:教室)?";
        static string Subject(string text) => Regex.Replace(PdfGrid.Key(text), "[()・]", "");
        var notes = new Dictionary<(int, int, string), HashSet<string>>();
        foreach (var lines in NoteReadings(page))
        foreach (Match match in Regex.Matches(string.Concat(lines), remark))
        {
            var subject = Subject(match.Groups[3].Value);
            void Record(string name, string room)
            {
                var key = (int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value), name);
                if (!notes.TryGetValue(key, out var rooms)) notes[key] = rooms = [];
                rooms.Add(room);
            }
            var body = match.Groups[4].Value;
            if (Regex.Match(body, single) is { Success: true } direct) Record(subject, direct.Groups[1].Value);
            else if (Regex.IsMatch(body, "^" + pair + "(?:[、,]" + pair + ")*です$"))
                foreach (Match item in Regex.Matches(body, pair)) Record(subject + item.Groups[1].Value, item.Groups[2].Value);
        }
        return lessons.Select(lesson => lesson.CellRoom.Length == 0 && SchoolDate.TryParse(lesson.Date, out var day)
            && notes.TryGetValue((day.Month, day.Day, Subject(lesson.Names.Subject)), out var rooms) && rooms.Count == 1
                ? lesson with { NoteRoom = rooms.Single() } : lesson).ToArray();
    }

    // Keep overlapping voicing marks in drawing order within each left-to-right run.
    private static IEnumerable<PdfGlyph> LegendOrder(PdfGlyph[] row)
    {
        if (row.Any(g => g.SourceOrder is null) || row.DistinctBy(g => g.SourceOrder).Count() != row.Length)
            return row.OrderBy(g => g.Cx);
        var runs = new List<List<PdfGlyph>>();
        foreach (var glyph in row.OrderBy(g => g.SourceOrder))
        {
            var last = runs.LastOrDefault()?.Last();
            if (last is null || glyph.Cx < last.Cx - Math.Max(last.Height, glyph.Height) * .6) runs.Add([]);
            runs[^1].Add(glyph);
        }
        return runs.OrderBy(run => run.Min(g => g.Cx)).SelectMany(run => run);
    }
}
