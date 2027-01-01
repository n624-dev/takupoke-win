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
            classes.UnionWith(parsed.Classes); lessons.AddRange(kind == MaterialKind.Exam ? ApplyExamRooms(page, parsed.Lessons) : parsed.Lessons);
            if (lessons.Count > MaximumRecords) throw new PdfParseException("limit", index + 1);
        }
        if (year is null || expectedDates is null || expectedTimes is null || classes.Count == 0 || kind == MaterialKind.ExamReturn && classes.Count != 17 || lessons.Count == 0) throw new PdfParseException("P04");
        var analysis = new SpecialAnalysis(kind, year.Value, expectedDates, classes.Order(StringComparer.Ordinal).ToArray(), expectedTimes.Single,
            lessons.OrderBy(l => l.Date, StringComparer.Ordinal).ThenBy(l => l.ClassName, StringComparer.Ordinal).ThenBy(l => l.Period).ThenBy(l => l.Page)
                .Select(ClassAssignment.Assign).ToArray(), dedicatedTimeDate, scopes, expectedTimes.Consecutive);
        if (!analysis.ValidScopes()) throw new PdfParseException("P16");
        return analysis with { Legend = ReadLegend(pages, token, unmarked: kind == MaterialKind.Exam) };
    }
    internal static double[] CheckExamRows(PdfPageLayout page, PdfGrid grid, IReadOnlyList<PdfGlyph> periods, IReadOnlyList<PdfBox> rows, int number)
    {
        var first = rows[0];
        var header = periods[0].Cy;
        // A stepped border can precede the first complete horizontal
        // rule. Keep each column's first edge, never a later lesson split.
        double[] FirstEdges(double below) => [.. periods.Select(p => grid.Edges(p.Cx).FirstOrDefault(y => y > below, double.NaN))];
        var starts = FirstEdges(header);
        if (starts.Any(y => !double.IsFinite(y))) throw new PdfParseException("P07", number);
        var top = starts.Min();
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
            if (starts.Max() < first.Top - 1 || first.Top - top > 3)
            {
                starts = FirstEdges(first.Top - 1);
                top = starts.Min();
            }
        }
        if (starts.Any(y => !double.IsFinite(y) || y < first.Top - 3 || y > first.Top + 3 || y > top + 3)
            || Math.Abs(rows[^1].Bottom - bottom) > 1
            || rows.Zip(rows.Skip(1)).Any(pair => Math.Abs(pair.First.Bottom - pair.Second.Top) > 1)
            || page.Glyphs.Any(g => first.Right < g.Cx && g.Cx < right && top < g.Cy && g.Cy < bottom
                && !rows.Any(row => row.Top < g.Cy && g.Cy < row.Bottom))) throw new PdfParseException("P10", number);
        if (starts.Max() > first.Top && grid.Glyphs(new(first.Right, first.Top, right, starts.Max())).Any(g =>
        {
            var column = Enumerable.Range(0, periods.Count).MinBy(i => Math.Abs(periods[i].Cx - g.Cx));
            return g.Cy < starts[column] && !string.IsNullOrWhiteSpace(g.Text);
        })) throw new PdfParseException("P10", number);
        return starts;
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
        var starts = CheckExamRows(page, grid, periods, rows, number);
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
                {
                    var bounds = row == rows[0] ? row with { Top = starts[column * 6 + period - 1] } : row;
                    foreach (var box in grid.Slices(bounds, xs[period - 1]))
                    {
                        token.ThrowIfCancellationRequested();
                        if (box.Top < bounds.Top - 0.8 || box.Bottom > row.Bottom+0.8 || periods.Select((g,i)=>(g,i))
                            .Any(p=>p.i/6!=column && box.Left+0.5<p.g.Cx && p.g.Cx<box.Right-0.5)) throw new PdfParseException("P08",number);
                        if (SpecialCell(grid, box, pair.Day!.Value, names[column], period, xs, times, number) is { } lesson) lessons.Add(lesson);
                    }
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
    internal static PdfBox[,] ReturnRows(PdfGrid grid, IReadOnlyList<PdfBox> labels, IReadOnlyList<PdfGlyph> periods)
    {
        if (labels.Count == 0) throw new PdfParseException("P14", 1);
        static double Center(PdfBox box) => (box.Left + box.Right) / 2;
        static double Middle(PdfBox box) => (box.Top + box.Bottom) / 2;
        var rows = labels.Select(label => grid.Box(Center(label), Middle(label))).ToArray();
        var rules = grid.Horizontal;
        // Above the first label there is no preceding class to anchor
        // an extension. Never absorb unbounded text from that strip.
        bool Continuous(double y)
        {
            var reached = periods[0].Cx;
            foreach (var rule in grid.AtHeight(y, 0.5).OrderBy(l => l.X1))
                if (rule.X1 <= reached + 3) reached = Math.Max(reached, rule.X2);
            return reached >= periods[^1].Cx;
        }
        bool EndsRow(double y)
        {
            var lines = grid.AtHeight(y, 0.5).OrderBy(l => l.X1).ToArray();
            var column = 0;
            foreach (var line in lines)
            {
                if (line.X1 > periods[column].Cx + 2) return false;
                while (periods[column].Cx <= line.X2 + 2)
                    if (++column == periods.Count) return true;
            }
            return false;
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
            var top = borders.LastOrDefault(y => y < limit && Continuous(y));
            if (top > 0) first = first with { Top = top };
            else if (first.Top < header) throw new PdfParseException("P14", 1);
        }
        RequireBlank(header, first.Top, allowHeading: true);
        rows[0] = first;
        for (var index = 0; index < rows.Length - 1; index++)
        {
            var (upper, lower) = (rows[index], rows[index + 1]);
            if (lower.Top < upper.Bottom - 0.6) throw new PdfParseException("P14", 1);
            if (lower.Top - upper.Bottom <= 0.6) continue;
            var edges = grid.Edges(Center(labels[index])).Where(y => upper.Bottom - 0.5 <= y && y <= lower.Top + 0.5 && EndsRow(y)).ToArray();
            if (edges.Length == 0)
            {
                RequireBlank(upper.Bottom, lower.Top);
                continue;
            }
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
        double[]? starts = null;
        if (headings.Length > 0)
        {
            int Nearest(Run run) => Enumerable.Range(0, periods.Count).MinBy(i => Math.Abs(periods[i].Cx - run.Cx));
            var headingY = headings.Max(h => h.Cy);
            var edge = rules.Where(l => l.X2 >= periods[0].Cx && l.X1 <= periods[^1].Cx && l.Y1 > headingY
                && l.Y1 < labels[0].Top).Select(l => l.Y1).FirstOrDefault();
            if (edge == 0) throw new PdfParseException("P14", 1);
            var cuts = periods.Select(p => grid.Edges(p.Cx, 2).FirstOrDefault(y => y > headingY)).ToArray();
            if (cuts.Any(y => y < edge || y > edge + 3 || y >= labels[0].Top)) throw new PdfParseException("P14", 1);
            if (headings.Select(h => Nearest(h) / 8).Distinct().Count() > 1)
            {
                // A level rule closes the strip below every period. Other words in it, such as
                // a day still under examination, head their columns like the koma numbers do.
                if (cuts.Max() - edge > 0.8) RequireBlank(first.Top, edge, allowHeading: true);
                foreach (var glyph in grid.Glyphs(new(first.Right, edge, right, cuts.Max())))
                {
                    var i = Enumerable.Range(0, periods.Count).MinBy(i => Math.Abs(periods[i].Cx - glyph.Cx));
                    if (glyph.Cy < cuts[i] - 0.3 && !string.IsNullOrWhiteSpace(glyph.Text)) throw new PdfParseException("P14", 1);
                }
                starts = cuts;
                rows[0] = rows[0] with { Top = edge };
            }
        }
        var result = new PdfBox[rows.Length, periods.Count];
        for (var r = 0; r < rows.Length; r++)
            for (var c = 0; c < periods.Count; c++)
                result[r, c] = r == 0 && starts is not null ? rows[r] with { Top = starts[c] } : rows[r];
        return result;
    }

    // A broken class separator can leave a blank cell spanning two rows.
    // Never split a printed lesson across that missing boundary.
    internal static IReadOnlyList<PdfBox> ReturnSlices(PdfGrid grid, PdfBox row, double x)
    {
        var parts = grid.Slices(row, x, 2).ToArray();
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part.Top >= row.Top - 0.8 && part.Bottom <= row.Bottom + 0.8) continue;
            if (grid.Glyphs(part).Any(g => !string.IsNullOrWhiteSpace(g.Text))) throw new PdfParseException("P14", 1);
            parts[i] = part with { Top = Math.Max(part.Top, row.Top), Bottom = Math.Min(part.Bottom, row.Bottom) };
        }
        return parts;
    }

    internal static (double Left, double Right) ReturnDayBand(PdfGrid grid, IReadOnlyList<PdfGlyph> periods, int day, double y)
    {
        var first = day * 8;
        var last = first + 7;
        var step = periods[1].Cx - periods[0].Cx;
        // The numbers may be inset differently in each period. Prefer
        // dividers through the date itself, then the ruled body below it.
        double Boundary(int index, bool left)
        {
            var x = periods[index].Cx;
            var adjacent = index + (left ? -1 : 1);
            var limit = adjacent >= 0 && adjacent < periods.Count ? periods[adjacent].Cx : x + (left ? -step : step);
            grid.Charge(grid.Vertical.Count);
            return grid.Vertical.Where(l => l.X1 > Math.Min(x, limit) && l.X1 < Math.Max(x, limit) && l.Y2 >= y
                    && l.Y1 <= periods[index].Cy + step)
                .OrderBy(l => Math.Max(l.Y1, y)).ThenBy(l => Math.Abs(l.X1 - x))
                .Select(l => l.X1).FirstOrDefault(x + (left ? -step : step) / 2);
        }
        return (Boundary(first, true), Boundary(last, false));
    }

    // A date heading is a row with one date over each group of eight
    // periods. Its distance from the numbers and other labels on the same
    // line do not identify the row.
    internal static IReadOnlyList<PdfGlyph> ReturnDateRow(PdfPageLayout page, PdfGrid grid, IReadOnlyList<PdfGlyph> periods, int year)
    {
        IReadOnlyList<PdfGlyph>? found = null;
        foreach (var row in PdfGrid.Rows(page.Glyphs.Where(g => g.Cy < periods[0].Cy - 2)))
        {
            var dates = Runs(row).Where(run => Date(run.Text, year, true) is not null).ToArray();
            if (dates.Length != 5) continue;
            if (found is not null) throw new PdfParseException("P10", 1);
            for (var i = 0; i < dates.Length; i++)
            {
                var band = ReturnDayBand(grid, periods, i, dates[i].Cy);
                if (dates[i].Cx < band.Left || dates[i].Cx > band.Right) throw new PdfParseException("P10", 1);
            }
            found = row;
        }
        return found ?? throw new PdfParseException("P10", 1);
    }

    // Keep list markers separate from the printed decimal digits before
    // compatibility normalization turns e.g. a circled one into a plain 1.
    internal static string ReturnNoteKey(string text)
    {
        var key = PdfGrid.Key(Regex.Replace(text, @"\p{No}", "•")).Replace('〜', '~');
        return Regex.Replace(key, @"(?<![0-9])(?:•0?|0)(?=[1-9][0-9]?月)", "");
    }

    internal static bool HasReturnNote(string key, string expected) =>
        Regex.IsMatch(key, @"(?<![0-9])" + Regex.Escape(expected));

    private static ParsedSpecialPage ReturnPage(PdfPageLayout page, int year, PdfTimes times, CancellationToken token)
    {
        var periods = PeriodHeader(page, "12345678", 5, 1); var headerY = periods[0].Cy; var step = periods[1].Cx - periods[0].Cx;
        if (step <= 5) throw new PdfParseException("P05", 1);
        var grid = new PdfGrid(page, token);
        var dates = Runs(ReturnDateRow(page, grid, periods, year))
            .Select(run => (Run: run, Day: Date(run.Text, year, true))).Where(p => p.Day is not null).OrderBy(p => p.Run.Cx).ToArray();
        if (dates.Length != 5 || dates.Select(p => p.Day).Distinct().Count() != 5) throw new PdfParseException("P10", 1);
        var specialDay = dates[0].Day!.Value; var ordinaryDays = dates.Skip(1).Select(p => p.Day!.Value).Order().ToArray();
        var ordinaryStart = ordinaryDays[0]; var ordinaryEnd = ordinaryDays[^1];
        var notes = string.Join("\n", PdfGrid.Rows(page.Glyphs).Select(row => ReturnNoteKey(Joined(row))));
        bool HasNote(string value) => HasReturnNote(notes, value);
        if (ordinaryStart.Month != ordinaryEnd.Month || !HasNote($"{specialDay.Month}月{specialDay.Day}日の時間割は以下のとおり")
            || !HasNote($"{ordinaryStart.Month}月{ordinaryStart.Day}日~{ordinaryEnd.Day}日は通常の授業日どおりの授業時間")) throw new PdfParseException("P05", 1);
        var ordinary = new PdfTimes(ScheduleTimes.Normal, new Dictionary<string, TimeRange>());
        var classRight = ReturnDayBand(grid, periods, 0, dates[0].Run.Cy).Left;
        var left = Runs(page.Glyphs.Where(g => g.Cx < classRight && g.Cy > headerY + 5 && g.Cy < page.Height * 0.7));
        var gradeMax = grid.Vertical.Where(l => l.X1 < classRight - 0.8 && l.Y2 > headerY && l.Y1 < headerY + step)
            .Select(l => l.X1).DefaultIfEmpty(periods[0].Cx - step * 0.8).Max();
        var grades = left.Where(run => run.Cx < gradeMax && Regex.IsMatch(run.Text, "^(?:[1-5]|AI)$")).ToArray();
        var classRuns = left.Where(run => run.Cx >= gradeMax && ClassCatalog.IsPrintedLabel(run.Text)).OrderBy(run => run.Cy).ToArray();
        if (grades.Length != 6 || classRuns.Length != 17) throw new PdfParseException("P14", 1);
        var classes = new HashSet<string>(); var lessons = new List<SpecialLesson>();
        var owners = ReturnGrades(grades, classRuns, grid) ?? throw new PdfParseException("P15", 1);
        var rows = ReturnRows(grid, [.. classRuns.Select(run => run.Box)], periods);
        foreach (var (run, grade, index) in classRuns.Zip(owners, Enumerable.Range(0, classRuns.Length)))
        {
            var name = grade.Text == "AI" ? "AI_" + run.Text : grade.Text + "_" + run.Text;
            if (!classes.Add(name)) throw new PdfParseException("P16", 1);
            for (var dayIndex = 0; dayIndex < dates.Length; dayIndex++)
            {
                var dayTimes = dayIndex == 0 ? times : ordinary; var day = dates[dayIndex].Day!.Value;
                var xs = Enumerable.Range(0, 8).Select(i => periods[dayIndex * 8 + i].Cx).ToArray();
                for (var period = 1; period <= 8; period++)
                    foreach (var box in ReturnSlices(grid, rows[index, dayIndex * 8 + period - 1], xs[period - 1]))
                    {
                        token.ThrowIfCancellationRequested();
                        if (SpecialCell(grid, box, day, name, period, xs, dayTimes, 1) is { } lesson) lessons.Add(lesson);
                    }
            }
        }
        return new(dates.Select(p => p.Day!.Value.Iso()).ToArray(), classes.Order(StringComparer.Ordinal).ToArray(), lessons);
    }
}
