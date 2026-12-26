using System.Globalization;
using System.Text;
using Takupoke.Core;
using Takupoke.Infrastructure.Parsing;
using Xunit;

namespace Takupoke.Integration.Tests;

public sealed class PdfParsingTests
{
    private static PdfFont Font => new(new(1, new Dictionary<int, string> { [65] = "架", [66] = "空", [32] = " " }), new Dictionary<int, double> { [65] = 500, [66] = 500, [32] = 250 }, 0, 800, -200);
    [Fact]
    public void StrictDrawingGeometryUsesMetricsSpacingAndVerifiedText()
    {
        var text = new PdfTextEngine(); text.Operation("BT"); text.SetFont(Font, 10); text.Operation("Tm", 1, 0, 0, 1, 20, 100);
        text.Operation("Tw", 3); text.Show("A B"u8); text.Operation("ET");
        var glyphs = text.Finish("架 空");
        Assert.Equal(2, glyphs.Count); Assert.Equal(20, glyphs[0].X); Assert.Equal(30.5, glyphs[1].X); Assert.Equal(98, glyphs[0].Y); Assert.Equal(10, glyphs[0].Height);
    }
    [Fact]
    public void RejectsMissingUnicodeInvisibleTextUnfinishedTextAndMismatch()
    {
        var text = new PdfTextEngine(); text.Operation("BT"); text.SetFont(Font, 10);
        Assert.Throws<PdfParseException>(() => text.Show("C"u8));
        Assert.Throws<PdfParseException>(() => text.Operation("Tr", 3));
        text.Show("A"u8);
        Assert.Throws<PdfParseException>(() => text.Finish("架"));
        text.Operation("ET"); Assert.Throws<PdfParseException>(() => text.Finish("架空"));
    }
    [Fact]
    public void CompositeFontsUseDefaultWidthWhenIndividualWidthsAreMissing()
    {
        var text = new PdfTextEngine(); text.Operation("BT");
        text.SetFont(new(new(2, new Dictionary<int, string> { [65] = "架", [66] = "空" }), new Dictionary<int, double>(), 1000, 800, -200), 10);
        text.Show(new byte[] { 0, 65, 0, 66 }); text.Operation("ET");
        Assert.Equal(10, text.Finish("架空")[1].X);
    }
    [Fact]
    public void CmapDecodesBfcharAndSequentialRanges()
    {
        var map = PdfUnicodeMap.Read("1 begincodespacerange <00> <ff> endcodespacerange 1 beginbfchar <41> <67b6> endbfchar 1 beginbfrange <42> <43> <0042> endbfrange"u8.ToArray());
        Assert.Equal("架", map.Values[65]); Assert.Equal("B", map.Values[66]); Assert.Equal("C", map.Values[67]);
    }

    [Fact]
    public void CmapPreservesSurrogatesAndSequentialAndArrayRanges()
    {
        var data = Encoding.ASCII.GetBytes("/WMode 0 def 1 begincodespacerange <0000><FFFF> endcodespacerange "
            + "2 beginbfchar <0001><D83DDE00><0002><00650301> endbfchar "
            + "2 beginbfrange <0003><0004><0041><0005><0006>[<0043><0044>] endbfrange");
        var map = PdfUnicodeMap.Read(data);
        Assert.Equal(2, map.CodeBytes);
        Assert.Equal(new Dictionary<int, string> { [1] = "😀", [2] = "e\u0301", [3] = "A", [4] = "B", [5] = "C", [6] = "D" }, map.Values);
    }

    private static byte[] MaximumCmapDomain(bool range)
    {
        const int count = 65536;
        if (range)
            return Encoding.ASCII.GetBytes("1 begincodespacerange <0000><FFFF> endcodespacerange 1 beginbfrange <0000><FFFF> ["
                + string.Concat(Enumerable.Repeat("<0041>", count)) + "] endbfrange");
        var spaces = new StringBuilder(); var entries = new StringBuilder();
        for (var index = 0; index < count; index++)
        {
            var code = "<" + index.ToString("X4", CultureInfo.InvariantCulture) + ">";
            spaces.Append(code).Append(code); entries.Append(code).Append("<0041>");
        }
        return Encoding.ASCII.GetBytes($"{count} begincodespacerange {spaces} endcodespacerange {count} beginbfchar {entries} endbfchar");
    }

    [Fact]
    public void CmapInnerWorkHonorsCallerCancellation()
    {
        var data = MaximumCmapDomain(true);
        using var cancellation = new CancellationTokenSource();
        var checks = 0;
        Assert.Throws<OperationCanceledException>(() => PdfUnicodeMap.ReadWithCheckpoint(data, () =>
        {
            if (++checks == 16) cancellation.Cancel();
            cancellation.Token.ThrowIfCancellationRequested();
        }));
        Assert.Equal(16, checks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CmapMaximumDomainPreservesMappings(bool range)
    {
        var data = MaximumCmapDomain(range);
        Assert.InRange(data.Length, 1, 2_000_000);
        var map = PdfUnicodeMap.Read(data);
        Assert.Equal(2, map.CodeBytes); Assert.Equal(65536, map.Values.Count);
        Assert.All(map.Values.Values, text => Assert.Equal("A", text));
        Assert.Equal(2147450880L, map.Values.Keys.Sum(code => (long)code));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => PdfUnicodeMap.Read(data, cancellation.Token));
    }

    [Theory]
    [InlineData("2 begincodespacerange <0000><00FF><00FF><01FF> endcodespacerange 1 beginbfchar <0000><0041> endbfchar")]
    [InlineData("1 begincodespacerange <0000><00FF> endcodespacerange 1 beginbfchar <0100><0041> endbfchar")]
    public void CmapRejectsOverlappingSpacesAndOutOfDomainCodes(string text)
        => Assert.Equal("P01", Assert.Throws<PdfParseException>(() => PdfUnicodeMap.Read(Encoding.ASCII.GetBytes(text))).Stage);
    [Theory]
    [InlineData("usecmap")]
    [InlineData("/WMode 1")]
    [InlineData("1 beginbfchar <41> <d800> endbfchar")]
    [InlineData("2 beginbfchar <41> <0041> <41> <0042> endbfchar")]
    [InlineData("1 beginbfchar <00> <0000> endbfchar")]
    [InlineData("1 beginbfchar <41> <000A> endbfchar")]
    public void CmapRejectsUnsupportedOrAmbiguousMappings(string content)
    {
        Assert.Throws<PdfParseException>(() => PdfUnicodeMap.Read(Encoding.ASCII.GetBytes("1 begincodespacerange <00> <ff> endcodespacerange " + content)));
    }
    [Fact]
    public void ContentOrderSurvivesOverlappingCharacterBounds()
    {
        var glyphs = new[] { new PdfGlyph("架", 10, 10, 9, 10, 1, 0), new PdfGlyph("空", 12, 10, 4, 10, 1, 1) };
        var grid = new PdfGrid(new(100, 100, glyphs, [new(0, 0, 0, 100)]));
        Assert.Equal("架空", Assert.Single(grid.TimetableText(new(0, 0, 50, 50))));
    }
    [Fact]
    public void DisjointFragmentsMergeButContainedOrBackwardsFragmentsAreRejected()
    {
        PdfGrid Grid(double secondX, double secondWidth, int secondOrder) => new(new(100, 100,
            [new("架", 10, 10, 10, 10, 1, 3), new("空", secondX, 10, secondWidth, 10, 2, secondOrder)], [new(0, 0, 0, 100)]));
        Assert.Equal("架空", Assert.Single(Grid(22, 10, 4).TimetableText(new(0, 0, 50, 50))));
        Assert.Equal("P20", Assert.Throws<PdfParseException>(() => Grid(12, 4, 4).TimetableText(new(0, 0, 50, 50))).Stage);
        Assert.Equal("P20", Assert.Throws<PdfParseException>(() => Grid(18, 10, 2).TimetableText(new(0, 0, 50, 50))).Stage);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MixedHeightTimetableLinesKeepEstablishedVerticalOrder(bool split)
    {
        string[] expected = ["架空科目A", "架空教員B", "架空教室C"];
        var original = TimetableLayout(expected[0], expected[1], expected[2]);
        var glyphs = original.Glyphs.Where(g => g.SourceLine is not (4 or 5 or 6)).ToList();
        for (var row = 0; row < expected.Length; row++)
        {
            var top = new[] { 100.0, 95.0, 126.0 }[row];
            var height = new[] { 4.0, 30.0, 6.0 }[row];
            if (split)
            {
                glyphs.Add(new(expected[row][..2], 41, top, 3, height, 100 + row * 2, 1000 + row * 2));
                glyphs.Add(new(expected[row][2..], 44, top, 3, height, 101 + row * 2, 1001 + row * 2));
            }
            else glyphs.Add(new(expected[row], 41, top, 8, height, 100 + row, 1000 + row));
        }
        var page = original with { Glyphs = glyphs };
        var lesson = Assert.Single(PdfScheduleParser.Timetable([page]).Lessons);
        Assert.Equal(new LessonNames(expected[0], expected[1], expected[2]), lesson.Names);
        Assert.Equal(expected, new PdfGrid(page).TimetableText(new(40, 90, 50, 140)));
    }

    [Fact]
    public void LaterClassKeepsTheUpperLessonsAcrossColumnsWhenPeriodOneIsSplit()
    {
        var page = TimetableLayout("架空科目A", "架空教員A", "架空教室A");
        var lines = page.Lines.Select(l => l.Vertical ? l with { Y2 = 190 } : l).ToList();
        lines.AddRange([new(0, 190, 440, 190), new(40, 158, 50, 158), new(50, 156, 60, 156)]);
        var glyphs = page.Glyphs.ToList();
        glyphs.AddRange([new("ES", 25, 162, 8, 8), new("1", 5, 162, 8, 8),
            new("架空科目B", 41, 144, 8, 8), new("架空科目C", 51, 144, 8, 8), new("架空科目D", 41, 170, 8, 8)]);
        var lessons = PdfScheduleParser.Timetable([page with { Lines = lines, Glyphs = glyphs }]).Lessons;
        Assert.Equal([(1, "架空科目B"), (1, "架空科目D"), (2, "架空科目C")],
            lessons.Where(l => l.ClassName == "1_ES").Select(l => (l.Period, l.Names.Subject)));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SplitFirstPeriodKeepsUpperLessonsAndSkipsOnlyTheSupplementaryHeading(bool heading, bool spans)
    {
        var page = SplitFirstRow(heading, spans);
        var lessons = PdfScheduleParser.Timetable([page]).Lessons;
        Assert.Equal([(1, "架空科目A"), (1, "架空科目B"), (2, "架空科目C")],
            lessons.Select(l => (l.Period, l.Names.Subject)));
    }

    [Fact]
    public void AmbiguousFirstRowBoundariesRejectThePage()
    {
        var page = SplitFirstRow(true, true);
        page = page with { Lines = [.. page.Lines, new(50, 112, 440, 112)] };
        Assert.Equal("P08", Assert.Throws<PdfParseException>(() => PdfScheduleParser.Timetable([page])).Stage);
    }

    [Fact]
    public void MissingBoundaryBelowTheHeadingDoesNotTurnItIntoALesson()
    {
        var page = SplitFirstRow(true, false);
        page = page with { Lines = page.Lines.Select(l => l.Y1 == 99 ? l with { X1 = 50 } : l).ToArray() };
        Assert.Equal("P08", Assert.Throws<PdfParseException>(() => PdfScheduleParser.Timetable([page])).Stage);
    }

    private static PdfPageLayout SplitFirstRow(bool heading, bool spans)
    {
        var page = TimetableLayout("架空科目A", "架空教員A", "架空教室A");
        var lines = page.Lines.ToList();
        var glyphs = page.Glyphs.Where(g => g.SourceLine < 4).ToList();
        if (heading)
        {
            lines.Add(new(40, 99, 440, 99));
            if (!spans) lines.Add(new(0, 99.06, 40, 99.06));
            glyphs.AddRange([new("架空見出し", 41, 92, 8, 4), new("架空見出し", 51, 92, 8, 4)]);
        }
        lines.AddRange([new(40, 112, 50, 112), new(50, 110, 60, 110)]);
        glyphs.AddRange([new("架空科目A", 41, 101, 8, 6), new("架空科目B", 41, 121, 8, 6), new("架空科目C", 51, 101, 8, 6)]);
        return page with { Lines = lines, Glyphs = glyphs };
    }

    [Fact]
    public void TimetablePreservesParallelLessonsAndEmptyRoom()
    {
        var analysis = PdfScheduleParser.Timetable([TimetableLayout("科A・科B", "教A・教B", "室A・")]);
        Assert.Equal(2032, analysis.SchoolYear); Assert.Equal("前期", analysis.Term); Assert.Equal(2, analysis.Lessons.Count);
        Assert.Equal("科B", analysis.Lessons[1].Names.Subject); Assert.Equal("", analysis.Lessons[1].Names.Room);
        Assert.Equal("1_CN", analysis.Lessons[0].ClassName);
    }
    [Fact]
    public void TimetableRejectsAmbiguousParallelPairing()
    {
        Assert.Equal("P18", Assert.Throws<PdfParseException>(() => PdfScheduleParser.Timetable([TimetableLayout("科A・科B", "教A・教B", "室A")])).Stage);
    }
    [Theory]
    [InlineData("ﾒﾃﾞﾞｨｱ", "ﾒﾃﾞｨｱ")]
    [InlineData("ﾞﾞ", "ﾞﾞ")]
    [InlineData("Aﾞﾞ", "Aﾞﾞ")]
    public void CollapsesOnlyRepeatedVoicingMarksFollowingHalfwidthKana(string source, string expected) => Assert.Equal(expected, PdfScheduleParser.CollapseRoomMarks(source));
    [Fact]
    public void PaintedThinRectanglesProvideRulesWithoutBroadHighlightEdges()
    {
        var paths = new PdfPathEngine(new(0, 0, 100, 100, 0));
        paths.Operation("re", [10, 10, 1, 50]); paths.Operation("f", []);
        paths.Operation("re", [20, 20, 50, 30]); paths.Operation("f", []);
        var rule = Assert.Single(paths.Finish()); Assert.True(rule.Vertical); Assert.Equal(10.5, rule.X1);
    }
    [Fact]
    public void SavedPdfTextIsReadOnlyForTheRequestedPageEvenWithoutATimetableGrid()
    {
        var bytes = FictionalTimetablePdf.ViewerPages(Path.Combine(AppContext.BaseDirectory, "fixtures"));
        using var stream = new MemoryStream(bytes);
        Assert.Equal("架空教員B", PdfPigLayoutReader.PageText(stream, 2));
        stream.Position = 0;
        Assert.Equal("架空科目A", PdfPigLayoutReader.PageText(stream, 1));
        stream.Position = 0;
        Assert.Null(PdfPigLayoutReader.PageText(stream, 3));
        Assert.Throws<OperationCanceledException>(() => PdfPigLayoutReader.PageText(stream, 1, new(true)));
    }

    [Fact]
    public void ReaderVerifiesACompleteSyntheticPdfWithExplicitUnicodeAndFontMetrics()
    {
        var page = Assert.Single(PdfPigLayoutReader.Read(SyntheticPdf(), MaterialKind.Timetable));
        Assert.Equal("架空", string.Concat(page.Glyphs.Select(g => g.Text)));
        Assert.Equal(4, page.Lines.Count);
    }
    [Fact]
    public void ReaderRejectsMissingMappingAndFormObjects()
    {
        Assert.Throws<PdfParseException>(() => PdfPigLayoutReader.Read(SyntheticPdf(removeMapping: true), MaterialKind.Timetable));
        Assert.Throws<PdfParseException>(() => PdfPigLayoutReader.Read(SyntheticPdf(formObject: true), MaterialKind.Timetable));
    }
    private static PdfPageLayout TimetableLayout(string subject, string teacher, string room)
    {
        var glyphs = new List<PdfGlyph> { new("令和14年度前期時間割", 30, 20, 100, 10, 0, 100) };
        for (var index = 0; index < 40; index++) glyphs.Add(new((index % 8 + 1).ToString(CultureInfo.InvariantCulture), 42 + index * 10, 70, 5, 10, 1, index));
        glyphs.AddRange([new("CN", 25, 110, 8, 10, 2, 40), new("1", 5, 110, 8, 10, 3, 41), new(subject, 41, 96, 8, 8, 4, 42), new(teacher, 41, 108, 8, 8, 5, 43), new(room, 41, 120, 8, 8, 6, 44)]);
        var lines = new List<PdfRule> { new(0, 60, 440, 60), new(0, 90, 440, 90), new(0, 140, 440, 140), new(0, 60, 0, 140), new(20, 60, 20, 140) };
        for (var index = 0; index <= 40; index++) lines.Add(new(40 + index * 10, 60, 40 + index * 10, 140));
        return new(500, 500, glyphs, lines);
    }
    private static byte[] SyntheticPdf(bool removeMapping = false, bool formObject = false)
    {
        var cmap = "1 begincodespacerange <00> <ff> endcodespacerange 2 beginbfchar <41> <67b6> <42> <7a7a> endbfchar";
        var content = "BT /F1 10 Tf 1 0 0 1 20 100 Tm (AB) Tj ET 10 10 100 120 re S" + (formObject ? " /Fake Do" : "");
        string Stream(string value) => "<< /Length " + Encoding.ASCII.GetByteCount(value) + " >>\nstream\n" + value + "\nendstream";
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding /FirstChar 65 /LastChar 66 /Widths [500 500] /FontDescriptor 7 0 R" + (removeMapping ? "" : " /ToUnicode 6 0 R") + " >>",
            Stream(content), Stream(cmap),
            "<< /Type /FontDescriptor /FontName /Helvetica /Flags 32 /FontBBox [0 -200 1000 800] /ItalicAngle 0 /Ascent 800 /Descent -200 /CapHeight 700 /StemV 80 >>"
        };
        var pdf = new StringBuilder("%PDF-1.7\n"); var offsets = new List<int> { 0 };
        for (var index = 0; index < objects.Length; index++)
        { offsets.Add(Encoding.ASCII.GetByteCount(pdf.ToString())); pdf.Append(index + 1).Append(" 0 obj\n").Append(objects[index]).Append("\nendobj\n"); }
        var xref = Encoding.ASCII.GetByteCount(pdf.ToString());
        pdf.Append("xref\n0 ").Append(objects.Length + 1).Append("\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1)) pdf.Append(offset.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        pdf.Append("trailer\n<< /Size ").Append(objects.Length + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
