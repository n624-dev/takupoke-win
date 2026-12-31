using System.Globalization;
using System.Text.RegularExpressions;
using Takupoke.Core;
using Takupoke.Infrastructure.Parsing;

namespace Takupoke.Infrastructure.Recovery;

/// <summary>
/// Reads a table the strict parser refused, and records where every character of the page belongs. Nothing is guessed:
/// a page without separate class, date, period and field boundaries, or with one unassigned character, is refused.
/// </summary>
public sealed partial class RecoveryDocumentBuilder
{
    private sealed record Heading(IReadOnlyList<PdfGlyph> Glyphs, RecoveryBox Box)
    {
        public string Key => RecoveryText.Key(RecoveryText.Joined(Glyphs));
        public double Cx => Box.X + Box.Width / 2; public double Cy => Box.Y + Box.Height / 2;
    }
    private sealed record Axis(string Value, IReadOnlyList<string> Ids, RecoveryHeaderRegion Region, double Position, PdfBox? Row = null);
    /// <summary>One page while it is read: the used characters and its headings.</summary>
    private sealed class Sheet(PdfPageLayout page, int number, CancellationToken token)
    {
        public PdfPageLayout Page { get; } = page;
        public int Number { get; } = number;
        public RecoveryGrid Grid { get; } = new(page, token);
        public HashSet<int> Used { get; } = [];
        public ILookup<(string, double, double, int?), int> Index { get; } = Enumerable.Range(0, page.Glyphs.Count).ToLookup(i => Identity(page.Glyphs[i]));
        public IReadOnlyList<PdfGlyph> Periods { get; set; } = [];
        public List<string> PeriodIds { get; } = [];
        public List<Axis> Horizontal { get; } = [];
        public List<Axis> Vertical { get; } = [];
        public double[]? ExamStarts { get; set; }
        public PdfBox[,]? ReturnRows { get; set; }
        public double HeaderBottom { get; set; }
        public double HeaderY => Periods[0].Cy;
        public IReadOnlyList<PdfGlyph> Remaining => [.. Enumerable.Range(0, Page.Glyphs.Count).Where(i => !Used.Contains(i)).Select(i => Page.Glyphs[i])];
        public IReadOnlyList<PdfGlyph> Where(Func<PdfGlyph, bool> predicate) => [.. Page.Glyphs.Where(predicate)];
        public static (string, double, double, int?) Identity(PdfGlyph glyph) => (glyph.Text, glyph.X, glyph.Y, glyph.SourceOrder);
    }

    private readonly RecoveryKind _kind;
    private readonly bool _ruled;
    private readonly int _count;
    private readonly RecoveryWork _work;
    private readonly List<RecoverySource> _sources = [];
    private readonly Dictionary<string, int> _positions = [];
    private readonly List<RecoveryCell> _cells = [];
    private readonly List<string> _yearEvidence = [], _termEvidence = [], _timeEvidence = [], _noteEvidence = [], _commonClockEvidence = [];
    private readonly Dictionary<string, List<string>> _dayEvidence = [], _classEvidence = [], _clockEvidence = [];
    private readonly Dictionary<int, List<string>> _periodEvidence = [];
    private readonly Dictionary<string, string> _times = [], _spanTimes = [];
    private readonly Dictionary<string, RecoveryClockBinding> _clockBindings = [];
    private readonly Dictionary<string, List<RecoveryClockBinding>> _clockReplicas = [];
    private readonly Dictionary<int, RecoveryHeaderRegion> _commonClockRegions = [];
    private readonly List<RecoveryAnnotation> _annotations = [];
    private readonly HashSet<string> _unresolved = [];
    private int _year, _requests;
    private string? _term;

    private RecoveryDocumentBuilder(RecoveryKind kind, bool ruled, RecoveryWork work)
    { _kind = kind; _ruled = ruled; _count = kind == RecoveryKind.Exam ? 6 : 8; _work = work; }

    public static RecoveryDocument Build(IReadOnlyList<PdfPageLayout> pages, RecoveryKind kind, string hash, CancellationToken token = default)
    {
        var work = new RecoveryWork(token);
        try { return new RecoveryDocumentBuilder(kind, false, work).Read(pages, hash); }
        catch (RecoveryException error) when (kind == RecoveryKind.Timetable && error is { Code: RecoveryCode.Unsupported, Stage: "P05" })
        {
            // A separate layout with one weekday per page, read again from the original pages. Ambiguity never leads here.
            return new RecoveryDocumentBuilder(kind, true, work).Read(pages, hash);
        }
    }

    private static RecoveryException Unsupported(string? stage = null) => new(RecoveryCode.Unsupported, stage);
    private static RecoveryException Ambiguous(string? stage = null) => new(RecoveryCode.Ambiguous, stage);
    private static void Append<TKey>(Dictionary<TKey, List<string>> evidence, TKey key, params IEnumerable<string> ids) where TKey : notnull
    { if (!evidence.TryGetValue(key, out var list)) evidence[key] = list = []; list.AddRange(ids); }
    private static IReadOnlyList<Heading> Headings(IReadOnlyList<PdfGlyph> glyphs) =>
        [.. PdfGrid.Rows(glyphs).SelectMany(RecoveryStructure.Groups).Select(group => new Heading(group, RecoveryBox.Of(group)))];
    private static RecoveryHeaderRegion Above(Sheet sheet, RecoveryBox box) => new(sheet.Number, box, RecoveryHeaderAxis.Above);
    private static RecoveryHeaderRegion Left(Sheet sheet, RecoveryBox box) => new(sheet.Number, box, RecoveryHeaderAxis.Left);

    /// <summary>Claims characters. Each one can be claimed once, and two identical characters at one place are refused.</summary>
    private string Add(Sheet sheet, IReadOnlyList<PdfGlyph> glyphs, string owner = "")
    {
        if (glyphs.Count == 0) throw Ambiguous();
        var indices = glyphs.Select(Sheet.Identity).Distinct().SelectMany(key => sheet.Index[key]).Distinct().ToArray();
        if (indices.Length != glyphs.Count || indices.Any(sheet.Used.Contains)) throw Ambiguous("P13");
        sheet.Used.UnionWith(indices);
        var id = $"p{sheet.Number}-s{_sources.Count + 1}";
        _positions[id] = _sources.Count;
        _sources.Add(new(id, owner, sheet.Number, RecoveryText.Joined(glyphs), RecoveryBox.Of(glyphs), glyphs[0].SourceLine, glyphs[0].SourceOrder));
        return id;
    }
    private static IReadOnlyList<PdfGlyph> Extract(string token, IReadOnlyList<PdfGlyph> row, string? stage = null)
    {
        var length = new StringInfo(token).LengthInTextElements;
        if (row.All(g => RecoveryText.Single(g.Text)))
            for (var first = 0; first + length <= row.Count; first++)
                if (RecoveryText.Joined(row.Skip(first).Take(length)) == token) return [.. row.Skip(first).Take(length)];
        throw Ambiguous(stage);
    }

    private RecoveryDocument Read(IReadOnlyList<PdfPageLayout> pages, string hash)
    {
        if (pages.Count is < 1 or > 12 || pages.Any(p => !double.IsFinite(p.Width) || !double.IsFinite(p.Height) || p.Width <= 0 || p.Height <= 0 || p.Glyphs.Count > 100000 || p.Lines.Count > 100000))
            throw new RecoveryException(RecoveryCode.Limit);
        for (var index = 0; index < pages.Count; index++)
        {
            _work.Token.ThrowIfCancellationRequested();
            var sheet = new Sheet(pages[index], index + 1, _work.Token);
            RequireVisible(sheet.Page);
            if (_kind == RecoveryKind.Exam) RequireDeclaredPages(sheet.Page, pages.Count);
            var ruled = _ruled ? ReadRuledHeaders(sheet) : null;
            ReadTitle(sheet, ruled);
            try
            {
                if (ruled is not null) AddRuledAxes(sheet, ruled);
                else if (_kind == RecoveryKind.Exam) ReadExamAxes(sheet);
                else ReadWeekAxes(sheet);
                ReadCells(sheet);
            }
            catch (PdfParseException error) when (error.Stage is "P08" or "P10" or "P14") { throw Ambiguous(error.Stage); }
            catch (PdfParseException error) { throw RecoveryException.From(error); }
            if (_kind != RecoveryKind.Timetable) ReadClocks(sheet);
            ReadAnnotations(sheet);
            if (sheet.Used.Count != sheet.Page.Glyphs.Count) throw Ambiguous();
        }
        string[] classes = [.. _classEvidence.Keys.Order(StringComparer.Ordinal)], days = [.. _dayEvidence.Keys.Order(StringComparer.Ordinal)];
        IEnumerable<RecoverySlot> Slots(IEnumerable<string> c, IReadOnlyList<string> d) => c.SelectMany(cls => d.SelectMany(day => Enumerable.Range(1, _count).Select(p => new RecoverySlot(cls, day, p))));
        bool On(List<string> ids, int page) => ids.Any(id => _sources[_positions[id]].Page == page);
        RecoverySlot[] required = _kind != RecoveryKind.Exam ? [.. Slots(classes, days)]
            : [.. Enumerable.Range(1, pages.Count).SelectMany(page => Slots(classes.Where(c => On(_classEvidence[c], page)), [.. days.Where(d => On(_dayEvidence[d], page))]))];
        if (_cells.Any(cell => cell.OrderedRows is not null)
            && (_kind != RecoveryKind.Timetable || !RecoveryText.SpecialClasses.ToHashSet().SetEquals(classes) || !days.SequenceEqual(["1", "2", "3", "4", "5"]) || required.Length != 680))
            throw Ambiguous("P14");
        var document = new RecoveryDocument(hash, _kind, _year, _term)
        {
            Classes = classes, Days = days, RequiredSlots = required, Cells = _cells, Sources = _sources, YearEvidence = _yearEvidence, TermEvidence = _termEvidence,
            DayEvidence = _dayEvidence, ClassEvidence = _classEvidence, PeriodEvidence = _periodEvidence, Times = _times, TimeEvidence = _timeEvidence,
            NormalTimeNoteEvidence = _noteEvidence, ClockEvidence = _clockEvidence, SpanTimes = _spanTimes,
            ExplicitSpanTimeKeys = _kind == RecoveryKind.Timetable ? null : [.. _explicitSpans.Order(StringComparer.Ordinal)],
            ClockBindings = _clockBindings, ClockReplicas = _clockReplicas, Annotations = _annotations,
            CommonClockEvidence = _commonClockEvidence, CommonClockRegions = _commonClockRegions
        };
        if (_requests > 32) throw new RecoveryException(RecoveryCode.Limit);
        if (RecoveryValidator.InputErrors(document, _unresolved, new RecoveryWork(_work.Token)).Count > 0) throw Ambiguous("P08");
        return _requests == 0 ? document : throw new RecoveryException(RecoveryCode.Unresolved, "P17");
    }

    private static void RequireVisible(PdfPageLayout page)
    {
        bool Inside(double x, double y) => double.IsFinite(x) && double.IsFinite(y) && x >= 0 && y >= 0 && x <= page.Width && y <= page.Height;
        if (page.Glyphs.Any(g => string.IsNullOrEmpty(g.Text) || g.Text.Contains('\uFFFD'))) throw Unsupported("P01");
        if (page.Glyphs.Any(g => !(g.Width >= 0 && g.Height >= 0) || !Inside(g.X, g.Y) || !Inside(g.X + g.Width, g.Y + g.Height))
            || page.Lines.Any(l => !Inside(l.X1, l.Y1) || !Inside(l.X2, l.Y2))) throw Unsupported("P24");
    }
    private static void RequireDeclaredPages(PdfPageLayout page, int count)
    {
        foreach (var row in PdfGrid.Rows(page.Glyphs.Where(g => g.Cy < page.Height / 4 || g.Cy > page.Height * 0.9)))
            if (Regex.Matches(RecoveryText.Key(RecoveryText.Joined(row)), "全([0-9]{1,2})ページ").Any(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) != count)) throw Ambiguous("P04");
    }

    private void ReadTitle(Sheet sheet, RuledHeaders? ruled)
    {
        var limit = ruled?.Periods.Min(g => g.Y) ?? sheet.Page.Height / 3;
        var rows = PdfGrid.Rows(sheet.Page.Glyphs.Where(g => g.Cy < limit)); var found = false;
        foreach (var row in rows)
        {
            var raw = RecoveryText.Joined(row);
            foreach (var marker in RecoveryText.YearMarkers(raw))
            {
                if (_year != 0 && _year != marker.Year) throw Ambiguous("P03");
                _year = marker.Year; found = true;
                if (row.Any(g => !RecoveryText.Single(g.Text)) || marker.End > row.Count) throw Ambiguous();
                _yearEvidence.Add(Add(sheet, [.. row.Take(marker.End).Skip(marker.First)]));
            }
            if (_kind != RecoveryKind.Timetable) continue;
            foreach (var term in new[] { "前期", "後期" }.Where(term => raw.Contains(term, StringComparison.Ordinal)))
            {
                if (_term is not null && _term != term) throw Ambiguous("P04");
                _term = term;
                _termEvidence.Add(Add(sheet, Extract(term, row, "P04")));
            }
        }
        if (!found) throw Unsupported("P03");
        var sequence = string.Concat(Enumerable.Range(1, _count));
        var candidates = ruled is not null ? [ruled.Periods] : rows.Where(row =>
        {
            var key = RecoveryText.Key(RecoveryText.Joined(row));
            return key.Length > 0 && key.Length % _count == 0 && key == string.Concat(Enumerable.Repeat(sequence, key.Length / _count));
        }).ToArray();
        if (candidates.Length != 1 || candidates[0].Count % _count != 0 || !_ruled && _kind != RecoveryKind.Exam && candidates[0].Count != _count * 5) throw Unsupported("P05");
        sheet.Periods = candidates[0];
        for (var i = 0; i < sheet.Periods.Count; i++)
        {
            var id = Add(sheet, [sheet.Periods[i]]);
            sheet.PeriodIds.Add(id); Append(_periodEvidence, i % _count + 1, id);
        }
    }
    private double[] Columns(Sheet sheet, int group) => [.. sheet.Periods.Skip(group * _count).Take(_count).Select(g => g.Cx)];
    /// <summary>The width a day or class heading may use: the period columns below it.</summary>
    private RecoveryBox HeadingBand(Sheet sheet, Heading heading)
    {
        var xs = Columns(sheet, sheet.Horizontal.Count); var step = xs[1] - xs[0];
        var band = new RecoveryBox(xs[0] - step / 2, heading.Box.Y, xs[^1] - xs[0] + step, heading.Box.Height);
        if (_kind == RecoveryKind.Return)
        {
            var (left, right) = PdfScheduleParser.ReturnDayBand(sheet.Grid.Geometry, sheet.Periods, sheet.Horizontal.Count, heading.Cy);
            var physical = new RecoveryBox(left, heading.Box.Y, right - left, heading.Box.Height);
            if (!physical.Contains(heading.Box)) throw Ambiguous("P10");
            // Preserve the established evidence region when it already fits.
            if (!band.Contains(heading.Box)) band = physical;
        }
        return band.Contains(heading.Box) ? band : throw Ambiguous();
    }

    private void ReadExamAxes(Sheet sheet)
    {
        var (page, grid, headerY) = (sheet.Page, sheet.Grid, sheet.HeaderY);
        var labels = Headings(sheet.Where(g => g.Cy < headerY - 3 && g.Cy > headerY - page.Height / 8))
            .Where(h => Regex.IsMatch(h.Key, @"\A[12]年\z")
                || h.Key.Length >= 3 && h.Key[0] is >= '1' and <= '5' && h.Key[1] is '_' or '-' && ClassCatalog.IsPrintedLabel(h.Key[2..])).OrderBy(h => h.Box.X).ToArray();
        if (labels.Length != sheet.Periods.Count / _count) throw Unsupported("P14");
        foreach (var heading in labels)
        {
            var key = heading.Key; var name = key.EndsWith('年') ? "AI_" + key[0] : key.Replace('-', '_');
            var id = Add(sheet, heading.Glyphs);
            sheet.Horizontal.Add(new(name, [id], Above(sheet, HeadingBand(sheet, heading)), heading.Cx));
            Append(_classEvidence, name, id);
        }
        var dates = Headings(sheet.Where(g => g.Cy > headerY && g.Cx < sheet.Periods[0].Cx))
            .Select(h => (Heading: h, Date: RecoveryText.ExamDate(h.Key, _year))).Where(p => p.Date is not null).ToArray();
        if (dates.Length is 0 or > 31 || dates.Select(p => p.Date).Distinct().Count() != dates.Length) throw Unsupported("P10");
        foreach (var (heading, date) in dates)
        {
            var row = grid.Box(heading.Cx, heading.Cy);
            PdfGlyph[] glyphs = [.. RecoveryGrid.Rows(grid.Glyphs(row)).SelectMany(r => r)];
            // A note or a second date in the date cell must not disappear.
            if (RecoveryText.ExamDate(RecoveryText.Key(RecoveryText.Joined(glyphs)), _year) != date) throw Ambiguous("P10");
            var id = Add(sheet, glyphs); var day = date!.Value.Iso();
            sheet.Vertical.Add(new(day, [id], Left(sheet, RecoveryBox.Of(glyphs)), heading.Cy, row));
            Append(_dayEvidence, day, id);
        }
        sheet.ExamStarts = PdfScheduleParser.CheckExamRows(page, grid.Geometry, sheet.Periods, [.. sheet.Vertical.OrderBy(v => v.Position).Select(v => v.Row!.Value)], sheet.Number);
    }

    private static string? Weekday(string key) => key.Replace("曜日", "").Replace("曜", "") switch
    { "月" => "1", "火" => "2", "水" => "3", "木" => "4", "金" => "5", _ => null };
    private void ReadWeekAxes(Sheet sheet)
    {
        var (page, grid, headerY, periods) = (sheet.Page, sheet.Grid, sheet.HeaderY, sheet.Periods);
        var headingRow = _kind == RecoveryKind.Return ? PdfScheduleParser.ReturnDateRow(page, grid.Geometry, periods, _year)
            : sheet.Where(g => g.Cy < headerY - 2 && g.Cy > headerY - page.Height / 8);
        var labels = Headings(headingRow)
            .Select(h => (Heading: h, Day: _kind == RecoveryKind.Return ? RecoveryText.ReturnDate(h.Key, _year)?.Iso() : Weekday(h.Key)))
            .Where(p => p.Day is not null).OrderBy(p => p.Heading.Box.X).ToArray();
        if (labels.Length != 5) throw Unsupported("P10");
        foreach (var (heading, day) in labels)
        {
            var id = Add(sheet, heading.Glyphs);
            sheet.Horizontal.Add(new(day!, [id], Above(sheet, HeadingBand(sheet, heading)), heading.Cx));
            Append(_dayEvidence, day!, id);
        }
        PdfBox first;
        if (_kind == RecoveryKind.Return)
        {
            var step = periods[1].Cx - periods[0].Cx;
            if (step <= 5) throw Ambiguous();
            first = new(PdfScheduleParser.ReturnDayBand(grid.Geometry, periods, 0, labels[0].Heading.Cy).Left, 0, periods[0].Cx + step / 2, headerY + 2);
        }
        else first = grid.Box(periods[0].Cx, periods[0].Cy);
        sheet.HeaderBottom = first.Bottom;
        var classBox = _kind == RecoveryKind.Return ? ReturnClassBox(sheet, first.Left - 2, first.Bottom) : PdfTimetableGrid.ClassColumn(grid.Geometry, first);
        var bottom = _kind == RecoveryKind.Return
            ? grid.Geometry.Vertical.Where(l => Math.Abs(l.X1 - classBox.Right) < 0.3).Max(l => l.Y2) : classBox.Bottom;
        var rows = PdfGrid.Rows(page.Glyphs.Where(g => classBox.Left < g.Cx && g.Cx < classBox.Right && g.Cy > first.Bottom && g.Cy < bottom));
        // A boxed note below the complete set of classes can have its
        // own label in the class column. Keep it as annotation evidence.
        if (_kind == RecoveryKind.Return && rows.Count > RecoveryText.SpecialClasses.Length)
        {
            var count = RecoveryText.SpecialClasses.Length;
            var last = grid.Box(rows[count - 1][0].Cx, Middle(rows[count - 1]));
            var next = grid.Box(rows[count][0].Cx, Middle(rows[count]));
            if (next.Top < last.Bottom - 0.5 || rows.Skip(count).Any(row =>
                ClassCatalog.IsPrintedLabel(RecoveryText.Key(RecoveryText.Joined(row))))) throw Ambiguous("P14");
            bottom = last.Bottom;
            rows = [.. rows.Take(count)];
        }
        var grades = Headings(sheet.Where(g => g.Cx < classBox.Left && g.Cy > headerY && g.Cy < bottom))
            .Where(h => Regex.IsMatch(h.Key, @"\A(?:[1-5]|AI)\z")).OrderBy(h => h.Box.Y).ToArray();
        var gradeIds = new Dictionary<RecoveryBox, string>();
        foreach (var row in rows)
        {
            var y = Middle(row); PdfBox? physical = null; IReadOnlyList<PdfGlyph> gradeGlyphs = []; PdfBox gradeBox;
            try { physical = grid.Box(classBox.Left - 2, y); gradeGlyphs = grid.Glyphs(physical.Value); }
            catch (RecoveryException error) when (physical is null && error.Code == RecoveryCode.Unsupported) { }
            if (physical is { } ruledGrade && (_kind != RecoveryKind.Return || gradeGlyphs.Count > 0)) gradeBox = ruledGrade;
            else (gradeBox, gradeGlyphs) = InferGrade(sheet, grades, rows, y, classBox.Left);
            var name = RecoveryText.Key(RecoveryText.Joined(gradeGlyphs)) + "_" + RecoveryText.Key(RecoveryText.Joined(row));
            if (!RecoveryText.KnownClasses.Contains(name)) throw Ambiguous("P14");
            // One printed grade can belong to several rows, but it is claimed only once.
            var printed = RecoveryBox.Of(gradeGlyphs);
            if (!gradeIds.TryGetValue(printed, out var gradeId)) gradeIds[printed] = gradeId = Add(sheet, gradeGlyphs);
            string[] ids = [gradeId, Add(sheet, row)];
            var classRow = grid.Box((classBox.Left + classBox.Right) / 2, y);
            sheet.Vertical.Add(new(name, ids, Left(sheet, RecoveryBox.Of(gradeBox with { Right = classBox.Right })), y, classRow));
            Append(_classEvidence, name, ids);
        }
        if (rows.Count == 0) throw Unsupported("P14");
        if (_kind == RecoveryKind.Return)
        {
            var adjusted = PdfScheduleParser.ReturnRows(grid.Geometry, [.. rows.Select(r =>
                new PdfBox(r.Min(g => g.X), r.Min(g => g.Y), r.Max(g => g.X + g.Width), r.Max(g => g.Y + g.Height)))], periods);
            sheet.ReturnRows = adjusted;
        }
    }
    private static double Middle(IReadOnlyList<PdfGlyph> row) => row.Sum(g => g.Cy) / row.Count;
    /// <summary>A return table may not rule its grades. Rows go to the nearest grade only when every grade then has its exact number of classes.</summary>
    private (PdfBox, IReadOnlyList<PdfGlyph>) InferGrade(Sheet sheet, IReadOnlyList<Heading> grades, IReadOnlyList<IReadOnlyList<PdfGlyph>> rows, double y, double right)
    {
        static int Members(Heading grade) => grade.Key == "AI" ? 2 : 3;
        if (_kind != RecoveryKind.Return || grades.Count == 0 || rows.Count != grades.Sum(Members)) throw Unsupported("P15");
        int Nearest(double cy) => Enumerable.Range(0, grades.Count).MinBy(i => Math.Abs(grades[i].Cy - cy));
        var owner = Nearest(y); var grade = grades[owner];
        PdfBox[] group = [.. rows.Where(row => Nearest(Middle(row)) == owner).Select(row => sheet.Grid.Box(row[0].Cx, Middle(row)))];
        var top = group.Min(b => b.Top); var bottom = group.Max(b => b.Bottom);
        return group.Length == Members(grade) && grade.Box.Y >= top && grade.Box.Bottom <= bottom ? (new(0, top, right, bottom), grade.Glyphs) : throw Ambiguous("P15");
    }
    /// <summary>The first closed class cell below the period header; a fixed distance could land in the unruled gap.</summary>
    private PdfBox ReturnClassBox(Sheet sheet, double x, double below)
    {
        var lines = sheet.Grid.Geometry.Horizontal; _work.Charge(lines.Count * 5L);
        double[] edges = [.. lines.Where(l => l.Horizontal && l.X1 <= x && x <= l.X2 && l.Y1 >= below).Select(l => l.Y1).Distinct().Order().Take(2)];
        if (edges.Length != 2) throw Unsupported("P08");
        var (top, bottom) = (edges[0], edges[1]); var box = sheet.Grid.Box(x, (top + bottom) / 2);
        bool Vertical(double at) => sheet.Grid.Geometry.Vertical.Any(l => l.X1 == at && l.Y1 <= top && l.Y2 >= bottom);
        bool Horizontal(double at) => lines.Any(l => l.Horizontal && l.Y1 == at && l.X1 <= box.Left && l.X2 >= box.Right);
        return box.Top == top && box.Bottom == bottom && Vertical(box.Left) && Vertical(box.Right) && Horizontal(top) && Horizontal(bottom) ? box : throw Ambiguous("P08");
    }

    private sealed record RuledHeaders(IReadOnlyList<PdfGlyph> Periods, Heading Day, string Weekday, PdfBox DayBand, IReadOnlyList<(Heading Heading, string Value, PdfBox Row)> Classes);
    private void AddRuledAxes(Sheet sheet, RuledHeaders ruled)
    {
        var day = Add(sheet, ruled.Day.Glyphs);
        sheet.Horizontal.Add(new(ruled.Weekday, [day], Above(sheet, RecoveryBox.Of(ruled.DayBand)), ruled.Day.Cx));
        Append(_dayEvidence, ruled.Weekday, day);
        foreach (var (heading, value, row) in ruled.Classes)
        {
            var id = Add(sheet, heading.Glyphs);
            sheet.Vertical.Add(new(value, [id], Left(sheet, RecoveryBox.Of(row)), (row.Top + row.Bottom) / 2, row));
            Append(_classEvidence, value, id);
        }
    }
    /// <summary>One weekday in one closed table. Fonts, sizes and expected lessons never identify the table.</summary>
    private RuledHeaders ReadRuledHeaders(Sheet sheet)
    {
        var (page, grid) = (sheet.Page, sheet.Grid);
        _work.Charge(page.Glyphs.Sum(g => (long)RecoveryText.Bytes(g.Text) + 1) + page.Lines.Count);
        bool Closed(PdfBox b)
        {
            _work.Charge(page.Lines.Count * 4L);
            return new[] { b.Top, b.Bottom }.All(y => grid.Geometry.Horizontal.Any(l => Math.Abs(l.Y1 - y) < 0.3 && l.X1 <= b.Left + 0.3 && l.X2 >= b.Right - 0.3))
                && new[] { b.Left, b.Right }.All(x => grid.Geometry.Vertical.Any(l => Math.Abs(l.X1 - x) < 0.3 && l.Y1 <= b.Top + 0.3 && l.Y2 >= b.Bottom - 0.3));
        }
        var candidates = PdfGrid.Rows(page.Glyphs).Where(row => row.Count == 8 && RecoveryText.Joined(row) == "12345678").ToArray();
        if (candidates.Length != 1) throw Unsupported("P05");
        var periods = candidates[0]; PdfBox[] heads = [.. periods.Select(g => grid.Box(g.Cx, g.Cy))];
        if (heads.Distinct().Count() != 8) throw Ambiguous("P05");
        for (var i = 0; i < 8; i++)
            if (!Closed(heads[i]) || !RecoveryBox.Of(heads[i]).Contains(RecoveryBox.Of([periods[i]])) || heads[i].Top != heads[0].Top || heads[i].Bottom != heads[0].Bottom
                || i > 0 && Math.Abs(heads[i - 1].Right - heads[i].Left) >= 0.3) throw Ambiguous("P05");
        var days = Headings(sheet.Where(g => g.Cy < heads[0].Top)).Select(h => (Heading: h, Day: Weekday(h.Key))).Where(p => p.Day is not null).ToArray();
        if (days.Length != 1) throw Ambiguous("P10");
        var (day, weekday) = days[0]; var band = grid.Box(day.Cx, day.Cy);
        if (!Closed(band) || !RecoveryBox.Of(band).Contains(day.Box) || band.Bottom > heads[0].Top || Math.Abs(band.Left - heads[0].Left) >= 0.3 || Math.Abs(band.Right - heads[7].Right) >= 0.3) throw Ambiguous("P10");
        var classes = new List<(Heading Heading, string Value, PdfBox Row)>();
        foreach (var heading in Headings(sheet.Where(g => g.Cx < heads[0].Left && g.Cy > heads[0].Bottom)))
        {
            var value = heading.Key.Replace('-', '_');
            if (!RecoveryText.KnownClasses.Contains(value)) continue;
            var row = grid.Box(heading.Cx, heading.Cy); _work.Charge(classes.Count + 1);
            if (!Closed(row) || !RecoveryBox.Of(row).Contains(heading.Box) || row.Right > heads[0].Left || classes.Any(c => c.Value == value || c.Row == row)) throw Ambiguous("P14");
            foreach (var head in heads)
            {
                var body = grid.Box((head.Left + head.Right) / 2, (row.Top + row.Bottom) / 2);
                if (!Closed(body) || body.Top != row.Top || body.Bottom != row.Bottom || body.Left != head.Left || body.Right != head.Right) throw Ambiguous("P08");
            }
            classes.Add((heading, value, row));
        }
        if (classes.Count == 0) throw Unsupported("P14");
        _work.Charge(page.Lines.Count + classes.Count * (long)classes.Count);
        // Every ruled row needs its own known class: an unknown one must not end up among the notes.
        double[] edges = [.. grid.Geometry.Horizontal.Where(l => l.X1 <= heads[0].Left + 0.3 && l.X2 >= heads[7].Right - 0.3 && l.Y1 >= heads[0].Bottom - 0.3).Select(l => l.Y1).Distinct().Order()];
        PdfBox[] rows = [.. classes.Select(c => c.Row).OrderBy(r => r.Top)];
        if (edges.Length != rows.Length + 1 || edges[0] != heads[0].Bottom || rows.Where((row, i) => row.Top != edges[i] || row.Bottom != edges[i + 1]).Any()) throw Ambiguous("P14");
        return new(periods, day, weekday!, band, classes);
    }

    private void ReadAnnotations(Sheet sheet)
    {
        RecoveryCell[] cells = [.. _cells.Where(c => c.Page == sheet.Number)];
        if (cells.Length == 0) throw Unsupported();
        var x = cells.Min(c => c.Box.X); var y = cells.Min(c => c.Box.Y);
        var table = new RecoveryBox(x, y, cells.Max(c => c.Box.Right) - x, cells.Max(c => c.Box.Bottom) - y);
        foreach (var row in PdfGrid.Rows(sheet.Remaining))
        {
            var box = RecoveryBox.Of(row);
            if (box.Right > table.X && box.X < table.Right && box.Bottom > table.Y && box.Y < table.Bottom) throw Ambiguous("P08");
            _annotations.Add(new(sheet.Number, box, [Add(sheet, row)], table));
        }
        if (_kind == RecoveryKind.Timetable) return;
        // Text claimed as a clock or note that nothing uses is still listed as a note.
        var known = new[] { _dayEvidence.Values, _classEvidence.Values, _clockEvidence.Values, (IEnumerable<List<string>>)_periodEvidence.Values }.SelectMany(v => v).SelectMany(ids => ids)
            .Concat(_clockBindings.Values.Concat(_clockReplicas.Values.SelectMany(b => b)).SelectMany(b => b.PeriodHeaderIds))
            .Concat(_annotations.SelectMany(a => a.SourceIds)).Concat(_commonClockEvidence).Concat(_yearEvidence).Concat(_termEvidence).ToHashSet();
        foreach (var source in _sources.Where(s => s.Page == sheet.Number && s.CellId.Length == 0 && !known.Contains(s.Id)))
            _annotations.Add(new(sheet.Number, source.Box, [source.Id], table));
    }
}
