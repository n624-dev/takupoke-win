using Takupoke.Core;

namespace Takupoke.Infrastructure.Parsing;

public static partial class PdfScheduleParser
{
    public static RoomLegend? ReadLegend(IEnumerable<PdfPageLayout> pages, CancellationToken token = default)
    {
        var rooms = new List<RoomLegend.Room>();
        var electives = new List<RoomLegend.Elective>();
        foreach (var page in pages)
        {
            token.ThrowIfCancellationRequested();
            var marks = page.Glyphs.Where(g => g.Text.Trim() is "*" or "＊").ToArray();
            if (marks.Length > 100) continue;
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
                    var colon = item.IndexOf(':');
                    if (colon == 0) continue;
                    var alias = colon < 0 ? null : item[..colon];
                    var name = item[(colon + 1)..];
                    string? place = null;
                    var open = name.LastIndexOf('(');
                    if (name.EndsWith(')') && open >= 0 && open < name.Length - 2)
                    {
                        place = name[(open + 1)..^1];
                        name = name[..open];
                    }
                    if (alias is null && (place is null || name.Length == 0) || name.Length == 0 && place is null) continue;
                    var room = new RoomLegend.Room(alias, name.Length == 0 ? alias! : name, place);
                    if (!rooms.Contains(room)) rooms.Add(room);
                    if (rooms.Count > 200) return null;
                }
            }
        }
        var legend = new RoomLegend(rooms, electives);
        return legend.Valid() ? legend : null;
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
