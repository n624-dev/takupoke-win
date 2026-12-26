using System.Text.RegularExpressions;
using Takupoke.Core;

namespace Takupoke.Infrastructure.Parsing;

public static partial class PdfScheduleParser
{
    private sealed record ParsedSpecialPage(IReadOnlyList<string> Dates, IReadOnlyList<string> Classes, IReadOnlyList<SpecialLesson> Lessons);
    public static SpecialAnalysis Special(IReadOnlyList<PdfPageLayout> pages, MaterialKind kind, CancellationToken token = default)
    {
        if (kind is not MaterialKind.Exam and not MaterialKind.ExamReturn || pages.Count is < 1 or > 12 || kind == MaterialKind.ExamReturn && pages.Count != 1) throw new PdfParseException("P04");
        string? dedicatedTimeDate = null;
        int? year = null; string[]? expectedDates = null; PdfTimes? expectedTimes = null;
        var scopes = new List<SpecialScope>(); var pairs = new HashSet<(string Class, string Date)>();
        var classes = new HashSet<string>(); var lessons = new List<SpecialLesson>();
        for (var index = 0; index < pages.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var page = pages[index]; page.Validate(index + 1);
            var heading = Heading(page, 0.25); var currentYear = Year(heading, index + 1);
            if (!heading.Contains("試験") || heading.Contains("返却") != (kind == MaterialKind.ExamReturn)) throw new PdfParseException("P04", index + 1);
            if (year is not null && year != currentYear) throw new PdfParseException("P03", index + 1);
            year = currentYear;
            if (kind == MaterialKind.Exam) {
                var declarations=PdfGrid.Rows(page.Glyphs.Where(g=>g.Cy<page.Height/4 || g.Cy>page.Height*0.9))
                    .SelectMany(row=>Regex.Matches(PdfGrid.Key(Joined(row)),"全([0-9]{1,2})ページ").Cast<Match>());
                if(declarations.Any(m=>int.Parse(m.Groups[1].Value)!=pages.Count)) throw new PdfParseException("P04",index+1);
            }
            var times = ReadTimes(page, kind == MaterialKind.Exam ? 6 : 8);
            if (expectedTimes is not null && !expectedTimes.Same(times)) throw new PdfParseException("P05", index + 1);
            expectedTimes = times;
            var parsed = kind == MaterialKind.Exam ? ExamPage(page, currentYear, index + 1, times, token) : ReturnPage(page, currentYear, times, token);
            if (kind == MaterialKind.ExamReturn) dedicatedTimeDate = parsed.Dates.FirstOrDefault();
            var dates = parsed.Dates.Order(StringComparer.Ordinal).ToArray();
            if (kind == MaterialKind.ExamReturn && expectedDates is not null && !expectedDates.SequenceEqual(dates)) throw new PdfParseException("P10", index + 1);
            expectedDates = (expectedDates ?? []).Concat(dates).Distinct().Order(StringComparer.Ordinal).ToArray();
            foreach (var cls in parsed.Classes)
                foreach (var date in dates)
                    if (!pairs.Add((cls, date))) throw new PdfParseException("P16", index + 1);
            scopes.Add(new(index + 1, parsed.Classes, dates));
            classes.UnionWith(parsed.Classes); lessons.AddRange(parsed.Lessons);
            if (lessons.Count > MaximumRecords) throw new PdfParseException("limit", index + 1);
        }
        if (year is null || expectedDates is null || expectedTimes is null || classes.Count == 0 || kind == MaterialKind.ExamReturn && classes.Count != 17 || lessons.Count == 0) throw new PdfParseException("P04");
        var analysis = new SpecialAnalysis(kind, year.Value, expectedDates, classes.Order(StringComparer.Ordinal).ToArray(), expectedTimes.Single,
            lessons.OrderBy(l => l.Date, StringComparer.Ordinal).ThenBy(l => l.ClassName, StringComparer.Ordinal).ThenBy(l => l.Period).ThenBy(l => l.Page)
                .Select(ClassAssignment.Assign).ToArray(), dedicatedTimeDate, scopes, expectedTimes.Consecutive);
        if (!analysis.ValidScopes()) throw new PdfParseException("P16");
        return analysis;
    }
    private static double? ExamBodyTop(PdfGrid grid, IReadOnlyList<PdfGlyph> periods, double below)
    {
        var rules = grid.Horizontal.Where(l => l.Y1 > below).ToArray();
        for(var start=0;start<rules.Length;) {
            grid.Charge(1);
            var y=rules[start].Y1;var end=start+1;
            while(end<rules.Length && rules[end].Y1-y<=0.8)end++;
            var column=0;
            foreach(var rule in rules[start..end].OrderBy(l=>l.X1)) {
                if(column==periods.Count || rule.X1-0.8>periods[column].Cx)break;
                while(column<periods.Count && rule.X1-0.8<=periods[column].Cx && periods[column].Cx<=rule.X2+0.8)column++;
            }
            if(column==periods.Count)return y;
            start=end;
        }
        return null;
    }

    internal static void CheckExamRows(PdfPageLayout page, PdfGrid grid, IReadOnlyList<PdfGlyph> periods, IReadOnlyList<PdfBox> rows, int number)
    {
        var first = rows[0];
        var top = ExamBodyTop(grid, periods, periods[0].Cy) ?? throw new PdfParseException("P07", number);
        var bottom = first.Top;
        foreach (var rule in grid.Vertical.Where(l => Math.Abs(l.X1 - first.Right) < 0.8).OrderBy(l => l.Y1))
            if (rule.Y1 <= bottom + 0.8 && rule.Y2 > bottom) bottom = rule.Y2;
        var right = periods[^1].Cx + (periods[^1].Cx - periods[^2].Cx) / 2;
        // A narrow blank spacer may precede the dates. Never skip a blank
        // day-sized row or text in either the date or the lesson columns.
        if (first.Top > top + 1)
        {
            if (first.Top - top >= (first.Bottom - first.Top) / 2
                || page.Glyphs.Any(g => first.Left < g.Cx && g.Cx < right && top < g.Cy && g.Cy < first.Top && !string.IsNullOrWhiteSpace(g.Text)))
                throw new PdfParseException("P10", number);
            top = ExamBodyTop(grid, periods, first.Top - 1) ?? throw new PdfParseException("P10", number);
        }
        if (Math.Abs(first.Top - top) > 1 || Math.Abs(rows[^1].Bottom - bottom) > 1
            || rows.Zip(rows.Skip(1)).Any(pair => Math.Abs(pair.First.Bottom - pair.Second.Top) > 1)
            || page.Glyphs.Any(g => first.Right < g.Cx && g.Cx < right && top < g.Cy && g.Cy < bottom
                && !rows.Any(row => row.Top < g.Cy && g.Cy < row.Bottom))) throw new PdfParseException("P10", number);
    }

    private static ParsedSpecialPage ExamPage(PdfPageLayout page, int year, int number, PdfTimes times, CancellationToken token)
    {
        var candidates = PdfGrid.Rows(page.Glyphs).Where(row =>
        {
            var value = PdfGrid.Key(Joined(row));
            return value.Length > 0 && value.Length % 6 == 0 && value.Length <= 384
                && value == string.Concat(Enumerable.Repeat("123456", value.Length / 6));
        }).ToArray();
        if (candidates.Length != 1 || candidates[0].Count % 6 != 0 || candidates[0].Any(g => g.Text.Length != 1)) throw new PdfParseException("P05", number);
        var periods = candidates[0]; var columns = periods.Count / 6; var headerY = periods[0].Cy;
        var labels = Runs(page.Glyphs.Where(g => g.Cy < headerY - 3 && g.Cy > headerY - page.Height / 10))
            .Where(run => Regex.IsMatch(run.Text, "^(?:[12]年|[1-5]-(?:[1-3]|[A-Z]{2}))$")).OrderBy(run => run.Cx).ToArray();
        if (labels.Length != columns) throw new PdfParseException("P14", number);
        var names = labels.Select(run => run.Text.EndsWith("年", StringComparison.Ordinal) ? "AI_" + run.Text[..1] : run.Text.Replace('-', '_')).ToArray();
        var bodyBottom = page.Lines.Where(l => l.Vertical && l.X1 >= periods[0].Cx-(periods[1].Cx-periods[0].Cx) && l.X1 <= periods[^1].Cx && l.Y2 > headerY)
            .Select(l => l.Y2).DefaultIfEmpty(double.NaN).Max();
        if (!double.IsFinite(bodyBottom)) throw new PdfParseException("P07",number);
        var dates = Runs(page.Glyphs.Where(g => g.Cy > headerY + 5 && g.Cy < bodyBottom))
            .Where(run => run.Cx < periods[0].Cx).Select(run => (Run: run, Day: Date(run.Text, year, false)))
            .Where(p => p.Day is not null).OrderBy(p => p.Run.Cy).ToArray();
        if (dates.Length is < 1 or > 31 || dates.Select(p => p.Day).Distinct().Count() != dates.Length) throw new PdfParseException("P10", number);
        var grid = new PdfGrid(page, token); var lessons = new List<SpecialLesson>();
        var rows = dates.Select(pair => grid.Box(pair.Run.Cx,pair.Run.Cy)).ToArray();
        // A note, range or second date elsewhere in the date cell must not disappear.
        foreach (var (pair, row) in dates.Zip(rows))
            if (Date(PdfGrid.Key(string.Concat(grid.TimetableText(row))), year, false) != pair.Day) throw new PdfParseException("P10", number);
        CheckExamRows(page, grid, periods, rows, number);
        for (var column=0;column<columns;column++)
        {
            var xs=periods.Skip(column*6).Take(6).Select(g=>g.Cx).ToArray();
            if (xs.Zip(xs.Skip(1)).Any(pair=>pair.First>=pair.Second)
                || labels[column].Cx < xs[0]-(xs[1]-xs[0])/2 || labels[column].Cx > xs[5]+(xs[5]-xs[4])/2) throw new PdfParseException("P14",number);
        }
        foreach (var (pair, row) in dates.Zip(rows))
        {
            for (var column = 0; column < names.Length; column++)
            {
                var xs = Enumerable.Range(0, 6).Select(i => periods[column * 6 + i].Cx).ToArray();
                for (var period = 1; period <= 6; period++)
                    foreach (var box in grid.Slices(row, xs[period - 1]))
                    {
                        token.ThrowIfCancellationRequested();
                        if (box.Top < row.Top-0.8 || box.Bottom > row.Bottom+0.8 || periods.Select((g,i)=>(g,i))
                            .Any(p=>p.i/6!=column && box.Left+0.5<p.g.Cx && p.g.Cx<box.Right-0.5)) throw new PdfParseException("P08",number);
                        if (SpecialCell(grid, box, pair.Day!.Value, names[column], period, xs, times, number) is { } lesson) lessons.Add(lesson);
                    }
            }
        }
        return new(dates.Select(p => p.Day!.Value.Iso()).ToArray(), names, lessons);
    }
    /// <summary>The grade of every class row, from the ruled grade bands and never from the nearest label.</summary>
    private static IReadOnlyList<Run>? ReturnGrades(IEnumerable<Run> grades, IReadOnlyList<Run> classes, PdfGrid grid)
    {
        var owners = new List<Run>();
        foreach (var grade in grades.OrderBy(run => run.Cy))
        {
            var rules = grid.Edges(grade.Cx);
            int[] Members(double y)
            {
                var top = rules.Where(rule => rule < y - 0.5).DefaultIfEmpty(double.NaN).Last();
                var bottom = rules.Where(rule => rule > y + 0.5).DefaultIfEmpty(double.NaN).First();
                return Enumerable.Range(0, classes.Count).Where(index => top < classes[index].Cy && classes[index].Cy < bottom).ToArray();
            }
            var band = Members(grade.Cy);
            if (band.Length > 1)
            {
                if (!band.SequenceEqual(Enumerable.Range(owners.Count, band.Length))) return null;
                owners.AddRange(Enumerable.Repeat(grade, band.Length));
                continue;
            }
            // Unmerged printouts label just one row of each three-row grade (two for
            // the advanced course), so a rule must be confirmed around every row.
            var count = grade.Text == "AI" ? 2 : 3;
            var group = Enumerable.Range(owners.Count, count).ToArray();
            if (group[^1] >= classes.Count || band.Length != 1 || !group.Contains(band[0])
                || group.Any(index => !Members(classes[index].Cy).SequenceEqual([index]))) return null;
            owners.AddRange(Enumerable.Repeat(grade, count));
        }
        return owners.Count == classes.Count ? owners : null;
    }
    // A class label may occupy only one part of a divided cell. Short
    // separators are internal. Between two complete borders no class can
    // silently claim (or discard) a printed lesson.
    internal static PdfBox[] ReturnRows(PdfGrid grid, IReadOnlyList<PdfBox> labels, IReadOnlyList<PdfGlyph> periods)
    {
        if (labels.Count == 0) throw new PdfParseException("P14", 1);
        static double Center(PdfBox box) => (box.Left + box.Right) / 2;
        static double Middle(PdfBox box) => (box.Top + box.Bottom) / 2;
        var rows = labels.Select(label => grid.Box(Center(label), Middle(label))).ToArray();
        var rules = grid.Horizontal;
        bool EndsRow(double y)
        {
            var reached = periods[0].Cx;
            foreach (var rule in grid.AtHeight(y, 0.5).OrderBy(l => l.X1))
                if (rule.X1 <= reached + 3) reached = Math.Max(reached, rule.X2);
            return reached >= periods[^1].Cx;
        }
        var first = rows[0]; var header = periods.Max(g => g.Cy);
        var right = grid.Column(periods[^1].Cx, Middle(labels[0])).Right;
        void RequireBlank(double top, double bottom, bool allowHeading = false)
        {
            if (bottom <= top) return;
            var glyphs = grid.Glyphs(new(first.Right, top, right, bottom));
            if (glyphs.Any(g => !string.IsNullOrWhiteSpace(g.Text))
                && !(allowHeading && Runs(glyphs).All(run => IsPeriodAnnotation(run.Text) || run.Text == "備考")))
                throw new PdfParseException("P14", 1);
        }
        var borders = rules.Where(l => l.X1 <= periods[0].Cx && periods[0].Cx <= l.X2
            && header <= l.Y1 && l.Y1 < labels[0].Top).Select(l => l.Y1).Distinct().ToArray();
        if (first.Top < header || !EndsRow(first.Top))
        {
            var limit = first.Top < header ? labels[0].Top : first.Top;
            var top = borders.LastOrDefault(y => y < limit && EndsRow(y));
            if (top > 0) first = first with { Top = top };
            else if (first.Top < header) throw new PdfParseException("P14", 1);
        }
        RequireBlank(header, first.Top, allowHeading: true);
        rows[0] = first;
        for (var index = 0; index < rows.Length - 1; index++)
        {
            var (upper, lower) = (rows[index], rows[index + 1]);
            if (lower.Top - upper.Bottom <= 0.6) continue;
            var edges = grid.Edges(Center(labels[index])).Where(y => upper.Bottom - 0.5 <= y && y <= lower.Top + 0.5 && EndsRow(y)).ToArray();
            if (edges.Length == 0) throw new PdfParseException("P14", 1);
            RequireBlank(edges[0], edges[^1]);
            rows[index] = upper with { Bottom = edges[0] };
            rows[index + 1] = lower with { Top = edges[^1] };
        }
        var last = rows[^1]; var x = Center(labels[^1]);
        var end = EndsRow(last.Bottom) ? last.Bottom : double.NaN;
        var previous = last.Bottom;
        foreach (var y in grid.Edges(x).Where(y => y > last.Bottom + 0.5))
        {
            PdfBox part;
            try
            {
                var sides = grid.Column(x, (previous + y) / 2);
                part = new(sides.Left, previous, sides.Right, y);
            }
            catch (PdfParseException error) when (error.Stage == "P08") { break; }
            if (Math.Abs(part.Left - last.Left) > 0.8 || Math.Abs(part.Right - last.Right) > 0.8 || grid.Glyphs(part).Count > 0) break;
            if (double.IsFinite(end)) RequireBlank(previous, y);
            else if (EndsRow(y)) end = y;
            previous = y;
        }
        if (double.IsFinite(end)) rows[^1] = last with { Bottom = end };
        else RequireBlank(last.Bottom, previous);

        // Use the first separator below the koma headings, never a later
        // full-width split with lesson text above it.
        var band = grid.Glyphs(new(first.Right, first.Top, right, labels[0].Top));
        var headings = Runs(band).Where(run => Regex.IsMatch(run.Text, @"\A[1-8]コマ(?:目)?(?:\([^\r\n]*\))?\z")).ToArray();
        if (headings.Length > 0)
        {
            int Nearest(Run run) => Enumerable.Range(0, periods.Count).MinBy(i => Math.Abs(periods[i].Cx - run.Cx));
            var headingY = headings.Max(h => h.Cy);
            var edge = rules.Where(l => l.X2 >= periods[0].Cx && l.X1 <= periods[^1].Cx && l.Y1 > headingY
                && l.Y1 < labels[0].Top).Select(l => l.Y1).FirstOrDefault();
            if (edge == 0 || !EndsRow(edge)) throw new PdfParseException("P14", 1);
            if (headings.Select(h => Nearest(h) / 8).Distinct().Count() > 1)
            {
                RequireBlank(first.Top, edge, allowHeading: true);
                rows[0] = rows[0] with { Top = edge };
            }
        }
        return rows;
    }

    // A date heading is a row with one date over each group of eight
    // periods. Its distance from the numbers and other labels on the same
    // line do not identify the row.
    internal static IReadOnlyList<PdfGlyph> ReturnDateRow(PdfPageLayout page, IReadOnlyList<PdfGlyph> periods, int year)
    {
        var step = periods[1].Cx - periods[0].Cx;
        IReadOnlyList<PdfGlyph>? found = null;
        foreach (var row in PdfGrid.Rows(page.Glyphs.Where(g => g.Cy < periods[0].Cy - 2)))
        {
            var dates = Runs(row).Where(run => Date(run.Text, year, true) is not null).ToArray();
            if (dates.Length != 5) continue;
            if (found is not null || dates.Where((run, i) => run.Cx < periods[i * 8].Cx - step / 2
                || run.Cx > periods[i * 8 + 7].Cx + step / 2).Any()) throw new PdfParseException("P10", 1);
            found = row;
        }
        return found ?? throw new PdfParseException("P10", 1);
    }

    private static ParsedSpecialPage ReturnPage(PdfPageLayout page, int year, PdfTimes times, CancellationToken token)
    {
        var periods = PeriodHeader(page, "12345678", 5, 1); var headerY = periods[0].Cy; var step = periods[1].Cx - periods[0].Cx;
        if (step <= 5) throw new PdfParseException("P05", 1);
        var dates = Runs(ReturnDateRow(page, periods, year))
            .Select(run => (Run: run, Day: Date(run.Text, year, true))).Where(p => p.Day is not null).OrderBy(p => p.Run.Cx).ToArray();
        if (dates.Length != 5 || dates.Select(p => p.Day).Distinct().Count() != 5) throw new PdfParseException("P10", 1);
        var specialDay = dates[0].Day!.Value; var ordinaryStart = dates[1].Day!.Value; var ordinaryEnd = dates[^1].Day!.Value;
        var note = PdfGrid.Key(string.Concat(PdfGrid.Rows(page.Glyphs).Select(Joined))).Replace('～', '~').Replace('〜', '~');
        if (ordinaryStart.Month != ordinaryEnd.Month || !note.Contains($"{specialDay.Month}月{specialDay.Day}日の時間割は以下のとおり")
            || !note.Contains($"{ordinaryStart.Month}月{ordinaryStart.Day}日~{ordinaryEnd.Day}日は通常の授業日どおりの授業時間")) throw new PdfParseException("P05", 1);
        var ordinary = new PdfTimes(ScheduleTimes.Normal, new Dictionary<string, TimeRange>());
        var left = Runs(page.Glyphs.Where(g => g.Cx < periods[0].Cx - step * 0.15 && g.Cy > headerY + 5 && g.Cy < page.Height * 0.7));
        var gradeMax = periods[0].Cx - step * 0.8;
        var grades = left.Where(run => run.Cx < gradeMax && Regex.IsMatch(run.Text, "^(?:[1-5]|AI)$")).ToArray();
        var classRuns = left.Where(run => run.Cx >= gradeMax && Regex.IsMatch(run.Text, "^(?:[1-3]|CN|ES|IT)$")).OrderBy(run => run.Cy).ToArray();
        if (grades.Length != 6 || classRuns.Length != 17) throw new PdfParseException("P14", 1);
        var classes = new HashSet<string>(); var lessons = new List<SpecialLesson>(); var grid = new PdfGrid(page, token);
        var owners = ReturnGrades(grades, classRuns, grid) ?? throw new PdfParseException("P15", 1);
        var rows = ReturnRows(grid, [.. classRuns.Select(run => run.Box)], periods);
        foreach (var (run, grade, row) in classRuns.Zip(owners, rows))
        {
            var name = grade.Text == "AI" ? "AI_" + run.Text : grade.Text + "_" + run.Text;
            if (!classes.Add(name)) throw new PdfParseException("P16", 1);
            for (var dayIndex = 0; dayIndex < dates.Length; dayIndex++)
            {
                var dayTimes = dayIndex == 0 ? times : ordinary; var day = dates[dayIndex].Day!.Value;
                var xs = Enumerable.Range(0, 8).Select(i => periods[dayIndex * 8 + i].Cx).ToArray();
                for (var period = 1; period <= 8; period++)
                    foreach (var box in grid.Slices(row, xs[period - 1]))
                    {
                        token.ThrowIfCancellationRequested();
                        if (SpecialCell(grid, box, day, name, period, xs, dayTimes, 1) is { } lesson) lessons.Add(lesson);
                    }
            }
        }
        return new(dates.Select(p => p.Day!.Value.Iso()).ToArray(), classes.Order(StringComparer.Ordinal).ToArray(), lessons);
    }
}
