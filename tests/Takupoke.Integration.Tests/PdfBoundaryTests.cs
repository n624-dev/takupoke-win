using Takupoke.Core;
using Takupoke.Infrastructure.Parsing;
using Takupoke.Infrastructure.Recovery;
using Takupoke.Infrastructure.Storage;
using Xunit;

namespace Takupoke.Integration.Tests;

public sealed class PdfBoundaryTests
{
    private static readonly string Digest = new('a', 64);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, PdfPageLayout> Pages = new();
    private static PdfPageLayout Page(string id) => Pages.GetOrAdd(id, key =>
        Assert.Single(FictionalPdfPages.Load(Path.Combine(AppContext.BaseDirectory, "fixtures"), key)));

    // Two classes. Only period 1 moves at their common edge. Periods 3 and
    // 4 may continue together below the printed end of the class column.
    private static (PdfPageLayout Page, NormalLesson[] Expected) Table(double height, double shift, bool split, bool merge, double gap, double band)
    {
        var top = 90 + band; var middle = top + height; var bottom = middle + height;
        var cut = top + height / 3; var border = middle + shift;
        var lines = new List<PdfRule> { new(0, 60, 440, 60), new(0, 90, 440, 90), new(20, middle, 40, middle),
            new(40, border, 50, border), new(50, middle, 440, middle), new(0, bottom, 440, bottom),
            new(0, 60, 0, bottom), new(20, 60, 20, bottom) };
        var glyphs = new List<PdfGlyph> { new("令和8年度前期時間割", 15, 10, 100, 8) };
        void Text(string text, double x, double y) => glyphs.Add(new(text, x, y - 0.2, 4, 0.4));
        Text("1", 5, middle); Text("1", 25, top + height * 0.65); Text("2", 25, middle + height * 0.55);
        if (band > 0) lines.Add(new(40, top, 440, top));
        if (band > 1) Text("1コマ目", 41, 90 + band / 2);
        if (split) lines.Add(new(40, cut, 440, cut));
        for (var i = 0; i < 40; i++) Text((i % 8 + 1).ToString(), 43 + i * 10, 75);
        for (var i = 0; i <= 40; i++)
        {
            var x = 40 + i * 10;
            if (i == 1 && gap > 0)
            {
                var center = (border + bottom) / 2;
                lines.Add(new(x, 60, x, center - gap / 2)); lines.Add(new(x, center + gap / 2, x, bottom));
            }
            else lines.Add(new(x, 60, x, bottom));
        }
        Text("架空甲", 41, (top + (split ? cut : border)) / 2);
        if (split) Text("架空乙", 41, (cut + border) / 2);
        Text("架空丙", 41, (border + bottom) / 2);
        Text("架空丁", 51, middle + height / 2);
        Text("架空末", 431, middle + height / 2);
        if (merge)
        {
            lines.AddRange([new(60, bottom, 60, bottom + 10), new(80, bottom, 80, bottom + 10),
                new(60, bottom + 10, 80, bottom + 10)]);
            Text("架空合同", 62, bottom + 5);
        }
        static NormalLesson Lesson(string cls, int day, int period, string value) => new(cls, day, period, new(value), value, 1);
        var expected = new List<NormalLesson> { Lesson("1_1", 1, 1, "架空甲") };
        if (split) expected.Add(Lesson("1_1", 1, 1, "架空乙"));
        expected.AddRange([Lesson("1_2", 1, 1, "架空丙"), Lesson("1_2", 1, 2, "架空丁")]);
        if (merge) expected.AddRange([Lesson("1_2", 1, 3, "架空合同"), Lesson("1_2", 1, 4, "架空合同")]);
        expected.Add(Lesson("1_2", 5, 8, "架空末"));
        return (new(500, 500, glyphs, lines), [.. expected]);
    }

    [Theory]
    [InlineData(5.4, 0.2)]
    [InlineData(12, 1)]
    [InlineData(50, 4)]
    public void CombinedRuledTablesMatchEveryPrintedLesson(double height, double displacement)
    {
        foreach (var shift in new[] { -displacement, 0, displacement })
        foreach (var split in new[] { false, true })
        foreach (var merge in new[] { false, true })
        foreach (var gap in new[] { 0, 2, 3 })
        foreach (var band in new[] { 0, 0.7, 9 })
        {
            var (page, expected) = Table(height, shift, split, merge, gap, band);
            var actual = PdfScheduleParser.Timetable([page]).Lessons;
            Assert.Equal(expected.Length, actual.Count);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void OffsetHeadingEdgesRetainTheWholeUpperLesson()
    {
        var (page, expected) = Table(50, 4, true, false, 0, 9);
        var lines = page.Lines.Where(l => l.Y1 != 99).Append(new(40, 101.5, 120, 101.5)).Append(new(120, 99, 440, 99));
        Assert.Equal(expected, PdfScheduleParser.Timetable([page with { Lines = [.. lines] }]).Lessons);
    }

    [Theory]
    [InlineData(5.4, 1.8, false)]
    [InlineData(50, 10, true)]
    [InlineData(50, 14, true)]
    public void SharedPartSurvivesShortRowsAndNeighbouringDividers(double height, double shared, bool neighbour)
    {
        var (page, _) = Table(height, shared, false, false, 0, 0);
        var edge = 90 + height + shared;
        if (neighbour) page = page with { Lines = [.. page.Lines, new(50, edge, 60, edge)] };
        var lessons = PdfScheduleParser.Timetable([page]).Lessons;
        Assert.Equal(["1_1", "1_2"], lessons.Where(l => l.Names.Subject == "架空甲").Select(l => l.ClassName));
        Assert.Equal("1_2", Assert.Single(lessons, l => l.Names.Subject == "架空丙").ClassName);
    }

    [Fact]
    public void LastPeriodHeightDeterminesWhetherTheThirdIsShared()
    {
        var (page, _) = Table(50, 10, false, false, 0, 0);
        var lines = page.Lines.Select(l => l.Horizontal && l.Y1 == 190 ? l with { X1 = 50 } : l)
            .Append(new(0, 190, 40, 190)).Append(new(40, 170, 50, 170));
        var glyphs = page.Glyphs.Select(g => g.Text == "架空丙" ? g with { Y = 156 } : g);
        var lessons = PdfScheduleParser.Timetable([page with { Lines = [.. lines], Glyphs = [.. glyphs] }]).Lessons;
        Assert.Equal(["架空甲", "架空丙"], lessons.Where(l => l.ClassName == "1_2" && l.Period == 1).Select(l => l.Names.Subject));
    }

    [Fact]
    public void BottomFrameCannotAppendNotesToTheLastFullWidthLesson()
    {
        var (page, _) = Table(50, 0, false, false, 0, 0);
        var lines = page.Lines.Select(l => l.Vertical && l.X1 > 40 && l.X1 < 440 ? l with { Y2 = 140 } : l)
            .Where(l => !l.Horizontal || l.Y1 != 190).ToList();
        lines.AddRange([new(0, 190, 43.5, 190), new(46.5, 190, 440, 190), new(40, 192, 43.5, 192),
            new(46.5, 192, 440, 192), new(40, 192, 40, 210), new(440, 192, 440, 210), new(40, 210, 440, 210)]);
        var glyphs = page.Glyphs.Where(g => g.Cy < 140 || g.Cx < 40).Append(new("架空合同", 42, 155, 5, 4)).Append(new("注記", 42, 195, 5, 4));
        var lessons = PdfScheduleParser.Timetable([page with { Lines = lines, Glyphs = [.. glyphs] }]).Lessons;
        var last = lessons.Where(l => l.ClassName == "1_2").ToArray();
        Assert.Equal(40, last.Length); Assert.All(last, l => Assert.Equal("架空合同", l.SourceText));
    }

    [Fact]
    public void RecoveryKeepsFirstPeriodUpperPartAndBottomExtension()
    {
        var page = Page("week-divided");
        var glyphs = page.Glyphs.Select(g => g.X == 76 && g.Y == 100 ? g with { Y = 111 } : g).ToList();
        glyphs.AddRange([new("架空一", 102, 218, 10, 3), new("架空二", 102, 224, 10, 3), new("架空三", 102, 230, 10, 3)]);
        var lines = page.Lines.Append(new(100, 215, 100, 238)).Append(new(140, 215, 140, 238)).Append(new(100, 238, 140, 238));
        var (document, result) = RecoveryRules.Recover([page with { Glyphs = glyphs, Lines = [.. lines] }], RecoveryKind.Timetable, Digest);
        var lessons = RecoveryConversion.Timetable(document, result).Lessons.Where(l => l.Weekday == 1 && l.Period == 1);
        Assert.Equal(["架空甲", "架空丁", "架空一"], lessons.Select(l => l.Names.Subject));
        Assert.Equal(["架空甲", "架空丁"], RecoveryPreviewRow.Of(document, result, "1_1")[0].Lessons.Select(l => l.Subject));
    }

    [Fact]
    public void SharedRecoveryTextIsClaimedOnceAndShownToBothClasses()
    {
        var page = Page("week-plain");
        var lines = page.Lines.Select(l => l.Horizontal && l.Y1 == 125 ? l with { X2 = 420 } : l)
            .Append(new(460, 125, 1700, 125)).Append(new(420, 140, 460, 140));
        var (original, result) = RecoveryRules.Recover([page with { Lines = [.. lines] }], RecoveryKind.Timetable, Digest);
        var doc = DataCodec.Decode<RecoveryDocument>(DataCodec.Encode(original))!;
        Assert.Empty(RecoveryValidator.Validate(doc, result));
        Assert.Single(doc.Sources, s => s.Text == "架空科目甲");
        Assert.Equal(["1_1", "1_2"], RecoveryConversion.Timetable(doc, result).Lessons.Select(l => l.ClassName));
        foreach (var cls in new[] { "1_1", "1_2" })
            Assert.Equal("架空科目甲", Assert.Single(RecoveryPreviewRow.Of(doc, result, cls).SelectMany(r => r.Lessons)).Subject);
        var shared = Assert.Single(doc.Cells, c => c.ClassParts?.Count == 2);
        var broken = shared with { ClassParts = [shared.ClassParts![0]] };
        Assert.NotEmpty(RecoveryValidator.Validate(doc with { Cells = [.. doc.Cells.Select(c => c == shared ? broken : c)] }, result));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void ShortBreaksPreserveExamAndReturnPeriodsInBothReaders(double gap)
    {
        foreach (var exam in new[] { true, false })
        {
            var page = Page(exam ? "exam-plain" : "return-merged");
            var kind = exam ? MaterialKind.Exam : MaterialKind.ExamReturn;
            var recovery = exam ? RecoveryKind.Exam : RecoveryKind.Return;
            var center = exam ? 192.5 : 232.5;
            var expected = PdfScheduleParser.Special([page], kind);
            var original = RecoveryRules.Recover([page], recovery, Digest);
            foreach (var x in exam ? new[] { 90, 130, 330 } : new[] { 140, 180, 1740 })
            {
                var lines = page.Lines.SelectMany(l => l.Vertical && l.X1 == x
                    ? new[] { l with { Y2 = center - gap / 2 }, l with { Y1 = center + gap / 2 } } : [l]);
                var broken = page with { Lines = [.. lines] };
                Assert.Equivalent(expected, PdfScheduleParser.Special([broken], kind), strict: true);
                var actual = RecoveryRules.Recover([broken], recovery, Digest);
                Assert.Equal(DataCodec.Encode(original.Document), DataCodec.Encode(actual.Document));
                Assert.Equal(DataCodec.Encode(original.Result), DataCodec.Encode(actual.Result));
            }
        }
    }

    [Theory]
    [InlineData(1.5)]
    [InlineData(5)]
    public void ExamSpacerMustBeEmptyInBothReaders(double height)
    {
        var page = Page("exam-plain");
        var spacer = page with { Lines = [.. page.Lines, new(0, 170 - height, 330, 170 - height)] };
        Assert.Equivalent(PdfScheduleParser.Special([page], MaterialKind.Exam), PdfScheduleParser.Special([spacer], MaterialKind.Exam), strict: true);
        var recovered = RecoveryRules.Recover([spacer], RecoveryKind.Exam, Digest);
        Assert.Equal(2, RecoveryConversion.Special(recovered.Document, recovered.Result).Lessons.Count);
        var marked = spacer with { Glyphs = [.. spacer.Glyphs, new("架空", 105, 170 - height / 2 - 0.2, 5, 0.4)] };
        Assert.Equal("P10", Assert.Throws<PdfParseException>(() => PdfScheduleParser.Special([marked], MaterialKind.Exam)).Stage);
        Assert.Equal("P10", Assert.Throws<RecoveryException>(() => RecoveryRules.Recover([marked], RecoveryKind.Exam, Digest)).Stage);
    }

    [Fact]
    public void DistantReturnDatesCanShareTheirRowWithAClassHeading()
    {
        var page = Page("return-merged");
        var glyphs = page.Glyphs.Select(g => g.Y == 70 ? g with { Y = 39 } : g).Append(new("クラス", 110, 39, 20, 4));
        var shifted = page with { Glyphs = [.. glyphs] };
        Assert.Equivalent(PdfScheduleParser.Special([page], MaterialKind.ExamReturn),
            PdfScheduleParser.Special([shifted], MaterialKind.ExamReturn), strict: true);
        var recovered = RecoveryRules.Recover([shifted], RecoveryKind.Return, Digest);
        Assert.Equal(5, recovered.Document.Days.Count);
    }

    [Fact]
    public void SegmentedKomaBandStopsBeforeTheSharedLessonDivider()
    {
        var page = Page("return-header-band");
        var lines = page.Lines.Where(l => !l.Horizontal || l.Y1 != 140).ToList();
        lines.AddRange([new(140, 140, 458.5, 140), new(461.5, 140, 1740, 140), new(140, 151, 1740, 151)]);
        var glyphs = page.Glyphs.Where(g => !(g.Y >= 140 && g.Y < 165 && g.X >= 140)).ToList();
        glyphs.AddRange([new("架空甲", 142, 141, 10, 2), new("架空乙", 142, 144, 10, 2), new("架空丙", 142, 147, 10, 2)]);
        var divided = page with { Lines = lines, Glyphs = glyphs };
        var result = PdfScheduleParser.Special([divided], MaterialKind.ExamReturn);
        Assert.Equal("架空甲", Assert.Single(result.Lessons, l => l.ClassName == "1_1").Names.Subject);
        var (doc, recovered) = RecoveryRules.Recover([divided], RecoveryKind.Return, Digest);
        Assert.Equal("架空甲", Assert.Single(RecoveryPreviewRow.Of(doc, recovered, "1_1").SelectMany(r => r.Lessons)).Subject);
    }

    [Fact]
    public void PartialSingleDayKomaBorderIsNotALesson()
    {
        var page = Page("return-header-band");
        var broken = page with
        {
            Glyphs = [.. page.Glyphs.Where(g => g.Y != 128 || g.X < 450)],
            Lines = [.. page.Lines.Select(l => l.Horizontal && l.Y1 == 140 ? l with { X2 = 460 } : l)]
        };
        Assert.Equal("P14", Assert.Throws<PdfParseException>(() => PdfScheduleParser.Special([broken], MaterialKind.ExamReturn)).Stage);
        Assert.Equal("P14", Assert.Throws<RecoveryException>(() => RecoveryRules.Recover([broken], RecoveryKind.Return, Digest)).Stage);
    }

    [Theory]
    [InlineData(120, 131)]
    [InlineData(145, 156)]
    [InlineData(535, 545)]
    public void ReturnCannotDropAnUnlabelledLessonBetweenBorders(double top, double bottom)
    {
        var page = Page("return-merged");
        var divider = bottom == 545 ? top : bottom;
        var glyphs = page.Glyphs.ToList();
        if (bottom == 545) glyphs = [.. glyphs.Select(g => g.X == 124 && g.Y == 532.5 ? g with { Y = 525 } : g)];
        glyphs.Add(new("架空追加", 142, top + 2, 14, 4));
        var divided = page with { Lines = [.. page.Lines, new(110, divider, 1740, divider)], Glyphs = glyphs };
        Assert.Equal("P14", Assert.Throws<PdfParseException>(() => PdfScheduleParser.Special([divided], MaterialKind.ExamReturn)).Stage);
        Assert.Equal("P14", Assert.Throws<RecoveryException>(() => RecoveryRules.Recover([divided], RecoveryKind.Return, Digest)).Stage);
    }

    [Fact]
    public void ThinStrokeUsesItsPrintedWidthAndStillRejectsCoveringInk()
    {
        static void Check(double width)
        {
            var paint = new PdfPaintVisibility(partialBackgrounds: true);
            paint.Glyph(new("架", 10, 10, 8, 8));
            paint.Operation("w", [width]);
            paint.Paths(new([[(9.8, 5), (9.8, 25)]], false, true, 1, false));
            paint.Validate();
        }
        Check(0.2);
        Assert.Equal("P01", Assert.Throws<PdfParseException>(() => Check(0.6)).Stage);
        Assert.Equal("P01", Assert.Throws<PdfParseException>(() => Check(0)).Stage);
    }

    [Fact]
    public void DenseBottomRulesAreBoundedAndGridLookupsCanBeCancelled()
    {
        var (page, _) = Table(50, 0, false, false, 0, 0);
        var dense = page with { Lines = [.. page.Lines, .. Enumerable.Range(0, 12000).Select(i => new PdfRule(40, 191 + i * 0.02, 50, 191 + i * 0.02)),
            new(40, 190, 40, 440), new(50, 190, 50, 440)] };
        Assert.Equal("limit", Assert.Throws<PdfParseException>(() => PdfScheduleParser.Timetable([dense])).Stage);
        using var cancelled = new CancellationTokenSource();
        var grid = new PdfGrid(dense, cancelled.Token);
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => grid.Slices(new(20, 140, 40, 190), 45));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AdjacentThirdsTakePrecedenceOverADisplacedLine(bool divided)
    {
        var (page, _) = Table(6, 1.6, false, false, 0, 0);
        var lines = page.Lines.Select(l => l.Horizontal && l.X1 == 40 && l.Y1 > 96 && l.Y1 < 102 ? l with { X2 = 60 }
            : l.Horizontal && l.X1 == 50 && l.Y1 == 96 ? l with { X1 = 60 } : l).ToList();
        if (divided) lines.Add(new(40, 99.8, 60, 99.8));
        var glyphs = page.Glyphs.Select(g => g.Text == "架空丙" ? g with { Y = 100.5 } : g).Append(new("架空隣", 51, 93, 4, 0.4));
        var lessons = PdfScheduleParser.Timetable([page with { Lines = lines, Glyphs = [.. glyphs] }]).Lessons;
        foreach (var name in new[] { "架空甲", "架空隣" })
        {
            var classes = lessons.Where(l => l.Names.Subject == name).Select(l => l.ClassName);
            Assert.Equal(divided ? new[] { "1_1", "1_2" } : ["1_1"], classes);
        }
    }

    [Fact]
    public void RecoveryBindsAMergedLowerPartToBothPeriodsOnly()
    {
        var page = Page("week-plain");
        var lines = page.Lines.ToList();
        lines.AddRange([new(100, 215, 100, 237), new(180, 215, 180, 237), new(101, 237, 179, 237)]);
        var glyphs = page.Glyphs.ToList();
        glyphs.AddRange([new("架空下段", 110, 217, 16, 4), new("架空担当", 110, 223, 16, 4), new("架空室", 110, 229, 16, 4)]);
        var extended = page with { Lines = lines, Glyphs = glyphs };
        var (doc, result) = RecoveryRules.Recover([extended], RecoveryKind.Timetable, Digest);
        var lessons = RecoveryConversion.Timetable(doc, result).Lessons;
        Assert.Equal([1, 2], lessons.Where(l => l.ClassName == "1_3" && l.Names.Subject == "架空下段").Select(l => l.Period));
        Assert.Equal(3, lessons.Count);
        Assert.Equal(PdfScheduleParser.Timetable([extended]).Lessons, lessons);
    }

    [Fact]
    public void TimeAndNotesAboveTheFirstReturnClassAreOutsideTheLessons()
    {
        var page = Page("return-merged");
        var glyphs = page.Glyphs.ToList();
        glyphs.AddRange([new("7:00", 155, 112, 15, 3), new("備考", 203, 112, 9, 3)]);
        var annotated = page with { Glyphs = glyphs, Lines = [.. page.Lines, new(110, 110, 1740, 110)] };
        Assert.Equivalent(PdfScheduleParser.Special([page], MaterialKind.ExamReturn),
            PdfScheduleParser.Special([annotated], MaterialKind.ExamReturn), strict: true);
        var (doc, result) = RecoveryRules.Recover([annotated], RecoveryKind.Return, Digest);
        Assert.Equal(5, RecoveryConversion.Special(doc, result).Lessons.Count);
    }

    [Fact]
    public void LongClassColumnDoesNotTurnTheFollowingFrameIntoLessons()
    {
        var (page, expected) = Table(50, 0, false, false, 0, 0);
        var lines = page.Lines.Select(l => l.Vertical && l.X1 is 0 or 20 or 40 or 440 ? l with { Y2 = 210 }
            : l.Horizontal && l.Y1 == 190 ? l with { X1 = 40 } : l).Append(new(0, 210, 440, 210));
        var longer = page with { Lines = [.. lines], Glyphs = [.. page.Glyphs, new("注記", 55, 198, 15, 5)] };
        Assert.Equal(expected, PdfScheduleParser.Timetable([longer]).Lessons);
    }

    [Fact]
    public void ShortBreakInTheSavedPdfSurvivesExtractionAndRecovery()
    {
        var page = Page("return-merged");
        var lines = page.Lines.SelectMany(l => l.Vertical && l.X1 == 180
            ? new[] { l with { Y2 = 231 }, l with { Y1 = 234 } } : [l]);
        var bytes = FictionalTimetablePdf.MakeSpecial(Path.Combine(AppContext.BaseDirectory, "fixtures"),
            [page with { Lines = [.. lines] }]);
        const MaterialKind kind = MaterialKind.ExamReturn;
        var strict = PdfScheduleParser.Special(PdfPigLayoutReader.Read(bytes, kind), kind);
        var (doc, result) = RecoveryRules.Read(bytes, kind, NotificationDiff.Digest(bytes));
        foreach (var analysis in new[] { strict, RecoveryConversion.Special(doc, result) })
        {
            var lesson = Assert.Single(analysis.Lessons, l => l.ClassName == "2_ES");
            Assert.Equal((1, 1, 1, "架空科目A"), (lesson.Period, lesson.SpanStart, lesson.SpanEnd, lesson.Names.Subject));
        }
    }

    [Theory]
    [InlineData(-0.5)]
    [InlineData(0.5)]
    public void OffsetHalvesOfABrokenSideStillCloseTheMergedBottom(double offset)
    {
        var (page, expected) = Table(50, 4, false, true, 0, 0);
        var lines = page.Lines.Where(l => !(l.Vertical && l.X1 == 80 && l.Y1 == 190)).ToList();
        lines.AddRange([new(80, 190, 80, 193.5), new(80 + offset, 196.5, 80 + offset, 200)]);
        Assert.Equal(expected, PdfScheduleParser.Timetable([page with { Lines = lines }]).Lessons);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.7)]
    public void RecoveryDoesNotClassifyAnEntireUpperTierAsNotes(double band)
    {
        var page = Page("week-divided");
        var glyphs = page.Glyphs.Select(g => g.X == 76 && g.Y == 100 ? g with { Y = 111 } : g).ToList();
        var lines = page.Lines.Select(l => l.Horizontal && l.Y1 == 102 ? l with { X2 = 1700 } : l).ToList();
        if (band > 0) lines.Add(new(100, 80 + band, 1700, 80 + band));
        // Move the other period's three lines into the upper part as well.
        glyphs = [.. glyphs.Select(g => g.X >= 420 && g.Y is 88 or 99 or 110
            ? g with { Y = 82 + (g.Y - 88) * 6 / 11 } : g)];
        var divided = page with { Glyphs = glyphs, Lines = lines };
        var (doc, result) = RecoveryRules.Recover([divided], RecoveryKind.Timetable, Digest);
        var lessons = RecoveryConversion.Timetable(doc, result).Lessons;
        Assert.Equal(["架空甲", "架空丁", "架空科目甲"], lessons.Select(l => l.Names.Subject));
        Assert.Equal(PdfScheduleParser.Timetable([divided]).Lessons, lessons);
    }
}
