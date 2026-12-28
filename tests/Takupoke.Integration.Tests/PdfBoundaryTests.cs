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

    [Fact]
    public void OptionalNotesNeverDecideWhetherTheTableIsAccepted()
    {
        var (page, expected) = Table(24, 0, false, false, 0, 0);
        TimetableAnalysis Parse(string text)
        {
            var note = text.Select((c, i) => new PdfGlyph(c.ToString(), 20 + i * 4, 450, 4, 8));
            return PdfScheduleParser.Timetable([page with { Glyphs = [.. page.Glyphs, .. note] }]);
        }
        var named = Parse("*甲：架空室（架空棟）");
        Assert.Equal(expected, named.Lessons);
        Assert.Equal("架空室（架空棟）", Assert.Single(named.Legend!.Rooms).FullName);
        var oversized = Parse("*甲:" + new string('架', 81));
        Assert.Equal(expected, oversized.Lessons);
        Assert.Null(oversized.Legend);
    }

    [Fact]
    public void ClassRowsCanMeetAtADoubleRule()
    {
        var (page, expected) = Table(24, 0, false, false, 0, 0);
        const double middle = 114, gap = 1.2;
        var doubled = page with
        {
            Glyphs = [.. page.Glyphs.Select(g => g.Cy > middle + 0.5 ? g with { Y = g.Y + gap } : g)],
            Lines = [.. page.Lines.SelectMany(l => l.Vertical ? [l with { Y2 = l.Y2 + gap }]
                : l.Y1 < middle ? [l]
                : l.Y1 == middle ? new[] { l, l with { Y1 = middle + gap, Y2 = middle + gap } }
                : [l with { Y1 = l.Y1 + gap, Y2 = l.Y2 + gap }])]
        };
        Assert.Equal(expected, PdfScheduleParser.Timetable([doubled]).Lessons);
    }

    [Fact]
    public void ADayStillUnderExaminationCanReplaceItsKomaHeadings()
    {
        var page = Page("return-header-band");
        page = page with { Glyphs = [.. page.Glyphs, new("1コマ目", 782, 128, 12, 4), new("1コマ目", 1102, 128, 12, 4)] };
        // The first day is headed by other words inside the same closed strip.
        var examined = page with { Glyphs = [.. page.Glyphs.Where(g => g.Y != 128 || g.X > 450), new("試験中", 142, 128, 12, 4)] };
        Assert.Equivalent(PdfScheduleParser.Special([page], MaterialKind.ExamReturn),
            PdfScheduleParser.Special([examined], MaterialKind.ExamReturn), strict: true);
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

    [Theory]
    [InlineData(2.5)]
    [InlineData(3)]
    public void OffsetHeadingEdgesRetainTheWholeUpperLesson(double offset)
    {
        var (page, expected) = Table(50, 4, true, false, 0, 9);
        var lines = page.Lines.Where(l => l.Y1 != 99).Append(new(40, 99 + offset, 120, 99 + offset)).Append(new(120, 99, 440, 99));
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
    public void RecoveryRefusesReplacementCharactersInPrintedFields()
    {
        var page = Page("week-plain");
        var glyphs = page.Glyphs.Select(g => g.Text == "架" ? g with { Text = "\uFFFD" } : g).ToArray();
        Assert.Contains(glyphs, g => g.Text == "\uFFFD");
        var error = Assert.Throws<RecoveryException>(() => RecoveryRules.Recover([page with { Glyphs = glyphs }], RecoveryKind.Timetable, Digest));
        Assert.Equal("P01", error.Stage);
    }

    [Theory]
    [InlineData("[2 1] 0 d\n", false)]
    [InlineData("q [2 1] 0 d Q\n", true)]
    [InlineData("[2 1] 0 d [] 0 d\n", true)]
    public void RecoveryRequiresSolidStrokesInTheActiveGraphicsState(string commands, bool solid)
    {
        var bytes = FictionalTimetablePdf.MakeSpecial(Path.Combine(AppContext.BaseDirectory, "fixtures"),
            [Page("return-merged")], beforeContent: commands);
        var digest = NotificationDiff.Digest(bytes);
        if (solid) Assert.NotEmpty(RecoveryRules.Read(bytes, MaterialKind.ExamReturn, digest).Result.Cells);
        else Assert.Equal("P01", Assert.Throws<PdfParseException>(() => RecoveryRules.Read(bytes, MaterialKind.ExamReturn, digest)).Stage);
    }

    private static string Dots(double left, double y, int count = 22) =>
        string.Concat(Enumerable.Range(0, count).Select(i => FormattableString.Invariant($"{left + i * 1.8} {y - 0.3} .6 .6 re "))) + "f\n";

    [Theory]
    [InlineData(MaterialKind.ExamReturn)]
    [InlineData(MaterialKind.Exam)]
    public void FilledDotsDivideTwoLessonsInBothReaders(MaterialKind kind)
    {
        var exam = kind == MaterialKind.Exam;
        var page = Page(exam ? "exam-plain" : "return-merged");
        var left = exam ? 130 : 180;
        var top = exam ? 170 : 145;
        var half = exam ? 22.5 : 12.5;
        var glyphs = page.Glyphs.Select(g => g with { Text = g.Text switch { "甲" => "A", "乙" => "B", "丙" => "C", _ => g.Text } }).ToList();
        string[] rows = ["架空科目X", "架空教員X", "架空室X", "架空科目Y", "架空教員Y", "架空室Y"];
        for (var r = 0; r < rows.Length; r++)
            for (var c = 0; c < rows[r].Length; c++)
                glyphs.Add(new(rows[r][c].ToString(), left + 3 + c * 3, top + r / 3 * half + 1 + r % 3 * 4, 3, 2));
        var bytes = FictionalTimetablePdf.MakeSpecial(Path.Combine(AppContext.BaseDirectory, "fixtures"),
            [page with { Glyphs = glyphs }], beforeContent: Dots(left + 0.5, page.Height - top - half));
        var strict = PdfScheduleParser.Special(PdfPigLayoutReader.Read(bytes, kind), kind);
        var (doc, result) = RecoveryRules.Read(bytes, kind, NotificationDiff.Digest(bytes));
        foreach (var analysis in new[] { strict, RecoveryConversion.Special(doc, result) })
            Assert.Equal(["架空科目X", "架空科目Y"], analysis.Lessons.Select(l => l.Names.Subject).Where(s => s is "架空科目X" or "架空科目Y").Order());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void EightVerticalDotsMustShareOneFill(bool split, bool dashed)
    {
        var commands = (dashed ? "q [2 1] 0 d " : "q ") + "50 940 m 130 940 l S 50 955 m 130 955 l S Q\n";
        for (var i = 0; i < 8; i++)
        {
            if (split && i == 4) commands += "f ";
            commands += FormattableString.Invariant($"99.7 {941 + 1.8 * i} .6 .6 re ");
        }
        var bytes = FictionalTimetablePdf.MakeSpecial(Path.Combine(AppContext.BaseDirectory, "fixtures"),
            [Page("return-merged")], beforeContent: commands + "f\n");
        var page = Assert.Single(PdfPigLayoutReader.Read(bytes, MaterialKind.ExamReturn));
        Assert.Equal(!split && !dashed, page.Lines.Any(l => l.Vertical && Math.Abs(l.X1 - 100) < 0.01 && l.Y1 > 45 && l.Y2 < 60));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void AdjacentDottedDividersSurviveButUnderlinesAndShadingDoNot(int stripes)
    {
        var content = Dots(180.5, 840) + Dots(220.5, 842) + Dots(270, 840, 10)
            + string.Concat(Enumerable.Range(0, stripes).Select(i => Dots(300.5, 840 + i * 2)));
        var bytes = FictionalTimetablePdf.MakeSpecial(Path.Combine(AppContext.BaseDirectory, "fixtures"),
            [Page("return-merged")], beforeContent: content);
        var page = Assert.Single(PdfPigLayoutReader.Read(bytes, MaterialKind.ExamReturn));
        Assert.Equal([180.5, 220.5], page.Lines.Where(l => l.Horizontal && l.Y1 is > 155 and < 162).Select(l => l.X1).Order());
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

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void MissingFirstPeriodRuleKeepsTheUpperLessonInBothReaders(bool heading, bool koma)
    {
        var page = Page("week-plain");
        var lines = page.Lines.Append(new(140, 108, 1700, 108)).ToList();
        var glyphs = page.Glyphs.Select(g => g.X == 76 && g.Y == 100 ? g with { Y = 111 }
            : g.X >= 420 && g.Y is 88 or 99 or 110 ? g with { Y = 89 + (g.Y - 88) * 6 / 11 } : g).ToList();
        if (heading)
        {
            lines.Add(new(140, 87, 1700, 87));
            glyphs.Add(new("1コマ目", 102, 81, 12, 4, 500, 500));
            glyphs.Add(new("架空担当", 102, 90, 12, 4, 501, 501));
            glyphs.Add(new("架空室", 102, 99, 12, 4, 502, 502));
        }
        if (koma)
        {
            glyphs = [.. glyphs.Select(g => g.Y == 89 && g.X >= 422
                ? g with { Text = "架空コマ甲"[(int)((g.X - 422) / 3)].ToString() } : g)];
        }
        var divided = page with { Glyphs = glyphs, Lines = lines };
        var lessons = PdfScheduleParser.Timetable([divided]).Lessons;
        Assert.Equal(koma ? "架空コマ甲" : "架空科目甲", Assert.Single(lessons, l => l.Weekday == 2).Names.Subject);
        var (doc, result) = RecoveryRules.Recover([divided], RecoveryKind.Timetable, Digest);
        Assert.Equal(lessons, RecoveryConversion.Timetable(doc, result).Lessons);
    }

    [Fact]
    public void OffsetRulesCannotSilentlyDiscardAnAnnotationShapedLesson()
    {
        var page = Page("week-plain");
        var shifted = page with
        {
            Lines = [.. page.Lines, new(100, 90, 140, 90), new(140, 87, 1700, 87)],
            Glyphs = [.. page.Glyphs, new("1コマ目", 102, 88, 12, 1, 500, 500)]
        };
        Assert.Equal("P08", Assert.Throws<PdfParseException>(() => PdfScheduleParser.Timetable([shifted])).Stage);
        Assert.Equal("P08", Assert.Throws<RecoveryException>(() => RecoveryRules.Recover([shifted], RecoveryKind.Timetable, Digest)).Stage);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(true, 2)]
    public void DayTotalsBelowTheCommonBottomStayOutsideBothTimetables(bool broken, double offset)
    {
        var page = Page("week-plain");
        var lines = page.Lines.Where(l => !l.Horizontal || l.Y1 != 215).ToList();
        void Border(double y)
        {
            if (!broken) lines.Add(new(0, y, 1700, y));
            else lines.AddRange([new(0, y, 118.5, y), new(121.5, y, 1700, y)]);
        }
        if (offset == 0) Border(215);
        else
        {
            lines = [.. lines.Select(l => l.Vertical && l.X1 >= 100 && l.Y2 == 215 ? l with { Y2 = 215 + offset } : l)];
            lines.Add(new(0, 215, 100, 215));
            lines.AddRange([new(100, 215 + offset, 118.5, 215 + offset), new(121.5, 215 + offset, 1700, 215 + offset)]);
        }
        if (broken && offset == 0) Border(217);
        Border(240);
        for (var day = 0; day <= 5; day++)
        {
            var x = 100 + day * 320;
            lines.Add(new(x, 215, x, 240));
        }
        var totals = Enumerable.Range(0, 5).Select(day => new PdfGlyph("計6時間", 110 + day * 320, 224, 20, 4));
        var extended = page with { Lines = lines, Glyphs = [.. page.Glyphs, .. totals] };
        var expected = PdfScheduleParser.Timetable([page]).Lessons;
        Assert.Equal(expected, PdfScheduleParser.Timetable([extended]).Lessons);
        var (doc, result) = RecoveryRules.Recover([extended], RecoveryKind.Timetable, Digest);
        Assert.Equal(expected, RecoveryConversion.Timetable(doc, result).Lessons);
        Assert.Contains(doc.Sources, s => s.CellId == "" && s.Text.Contains("計6時間"));
    }

    [Fact]
    public void MajorityThirdsKeepTheSharedLessonInBothReaders()
    {
        var page = Page("week-plain");
        var lines = page.Lines.Select(l => l.Horizontal && l.Y1 == 125 ? l with { X2 = 420 } : l);
        var divided = page with { Lines = [.. lines, new(420, 140, 1700, 140), new(420, 155, 1700, 155)] };
        var lessons = PdfScheduleParser.Timetable([divided]).Lessons;
        Assert.Equal(["1_1", "1_2"], lessons.Select(l => l.ClassName));
        var (doc, result) = RecoveryRules.Recover([divided], RecoveryKind.Timetable, Digest);
        Assert.Equal(lessons, RecoveryConversion.Timetable(doc, result).Lessons);
    }

    private static void SameReturnLessons(PdfPageLayout original, PdfPageLayout changed)
    {
        Assert.Equivalent(PdfScheduleParser.Special([original], MaterialKind.ExamReturn),
            PdfScheduleParser.Special([changed], MaterialKind.ExamReturn), strict: true);
        var (doc, result) = RecoveryRules.Recover([changed], RecoveryKind.Return, Digest);
        var prior = RecoveryRules.Recover([original], RecoveryKind.Return, Digest);
        Assert.Equivalent(RecoveryConversion.Special(prior.Document, prior.Result), RecoveryConversion.Special(doc, result), strict: true);
        var saved = new RecoveryAdopted(doc, result, RecoveryValidator.Accept(doc, result, DateTimeOffset.UnixEpoch));
        Assert.True(RecoveryValidator.CanReuse(DataCodec.Decode<RecoveryAdopted>(DataCodec.Encode(saved)), Digest));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReturnDatesUseThePrintedDayDividers(bool leftAligned)
    {
        var page = Page("return-merged");
        var moved = page.Glyphs.Select(g => g.Y == 70 ? g with { X = g.X + (leftAligned ? -9.5 : 297.5) }
            : leftAligned && g.Y == 100 ? g with { X = g.X + 16 } : g);
        SameReturnLessons(page, page with { Glyphs = [.. moved] });
        var outside = page with { Glyphs = [.. moved.Select(g => g.Y == 70 ? g with { X = g.X + (leftAligned ? -10 : 10) } : g)] };
        Assert.Equal("P10", Assert.Throws<PdfParseException>(() => PdfScheduleParser.Special([outside], MaterialKind.ExamReturn)).Stage);
        Assert.Equal("P10", Assert.Throws<RecoveryException>(() => RecoveryRules.Recover([outside], RecoveryKind.Return, Digest)).Stage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PaddedDateHeadingsAgreeInBothReaders(bool exam)
    {
        var page = Page(exam ? "exam-plain" : "return-merged");
        var month = page.Glyphs.Single(g => exam ? g.X == 6 && g.Y == 182 : g.X == 150 && g.Y == 70);
        var zero = month with { Text = "0", X = month.X - month.Width, SourceOrder = month.SourceOrder is null ? null : 0 };
        var padded = page with { Glyphs = [zero, .. page.Glyphs.Select(g => g with { SourceOrder = g.SourceOrder + 1 })] };
        var printed = PdfScheduleParser.Special([padded], exam ? MaterialKind.Exam : MaterialKind.ExamReturn);
        var (doc, result) = RecoveryRules.Recover([padded], exam ? RecoveryKind.Exam : RecoveryKind.Return, Digest);
        Assert.Equal(printed.CoveredDates, RecoveryConversion.Special(doc, result).CoveredDates);
    }

    [Theory]
    [InlineData("1", 700, false)]
    [InlineData("1", 720, false)]
    [InlineData("１", 720, false)]
    [InlineData("①", 700, true)]
    [InlineData("①", 720, true)]
    [InlineData("0", 700, true)]
    [InlineData("0", 720, true)]
    public void ReturnNotesDistinguishDecemberFromNumberedOrPaddedFebruary(string prefix, int y, bool valid)
    {
        var page = Page("return-merged");
        var glyphs = page.Glyphs.Select(g => g.Y == 70 && g.X % 320 == 150 || g.Y is 700 or 720 && g.X == 1300
            ? g with { Text = "2" } : g);
        var changed = page with { Glyphs = [.. glyphs, new(prefix, 1296, y, 4, 4)] };
        if (!valid)
        {
            Assert.Equal("P05", Assert.Throws<PdfParseException>(() => PdfScheduleParser.Special([changed], MaterialKind.ExamReturn)).Stage);
            Assert.Throws<RecoveryException>(() => RecoveryRules.Recover([changed], RecoveryKind.Return, Digest));
            return;
        }
        var ordinary = PdfScheduleParser.Special([changed], MaterialKind.ExamReturn);
        var (doc, result) = RecoveryRules.Recover([changed], RecoveryKind.Return, Digest);
        Assert.Equal("2027-02-01", ordinary.DedicatedTimeDate);
        Assert.Equal(ordinary.CoveredDates, RecoveryConversion.Special(doc, result).CoveredDates);
    }

    [Fact]
    public void ReturnNoteCoversEveryOrdinaryColumn()
    {
        var page = Page("return-merged");
        var outside = page with { Glyphs = [.. page.Glyphs.Select(g => g.Y == 70 && g.Text == "3" ? g with { Text = "6" } : g)] };
        Assert.Equal("P05", Assert.Throws<PdfParseException>(() => PdfScheduleParser.Special([outside], MaterialKind.ExamReturn)).Stage);
        Assert.Throws<RecoveryException>(() => RecoveryRules.Recover([outside], RecoveryKind.Return, Digest));
    }

    [Fact]
    public void ReturnClocksFollowTheFirstPrintedColumnAfterRecovery()
    {
        var page = Page("return-merged");
        var moved = page.Glyphs.Select(g => g.Y == 70 && g.X % 320 == 158
            ? g with { Text = g.Text switch { "1" => "2", "2" => "4", "3" => "1", "4" => "3", _ => g.Text } }
            : g.Y == 700 && g.X == 1308 ? g with { Text = "2" }
            : g.Y == 720 && g.X == 1308 ? g with { Text = "1" } : g);
        var changed = page with { Glyphs = [.. moved] };
        var ordinary = PdfScheduleParser.Special([changed], MaterialKind.ExamReturn);
        var (doc, result) = RecoveryRules.Recover([changed], RecoveryKind.Return, Digest);
        var recovered = RecoveryConversion.Special(DataCodec.Decode<RecoveryDocument>(DataCodec.Encode(doc)), result);
        Assert.Equal("2026-04-02", ordinary.DedicatedTimeDate);
        Assert.Equal(ordinary.DedicatedTimeDate, recovered.DedicatedTimeDate);
        Assert.Equal(ordinary.CoveredDates, recovered.CoveredDates);
        foreach (var day in ordinary.CoveredDates.Select(DateOnly.Parse))
            Assert.Equal(ordinary.PeriodTime(day, 5), recovered.PeriodTime(day, 5));
    }

    [Fact]
    public void SteppedKomaRulesUseEachPeriodsOwnTop()
    {
        var page = Page("return-header-band");
        var lines = page.Lines.Where(l => !l.Horizontal || l.Y1 != 140);
        SameReturnLessons(page, page with { Lines = [.. lines, new(140, 140, 450, 140), new(470, 143, 1740, 143)] });
    }

    [Theory]
    [InlineData(440, 470)]
    [InlineData(430, 474)]
    public void WideDayGapsStillBoundADividedReturnClass(double leftEnd, double rightStart)
    {
        var page = Page("return-merged");
        var lines = page.Lines.SelectMany(l => l.Horizontal && l.Y1 == 170
            ? new[] { l with { X2 = leftEnd }, l with { X1 = rightStart } } : [l]);
        var divided = page with
        {
            Lines = [.. lines, new(110, 160, 180, 160)],
            Glyphs = [.. page.Glyphs, new("架空上", 142, 161, 10, 1), new("架空中", 142, 164, 10, 1), new("架空下", 142, 167, 10, 1)]
        };
        var parsed = PdfScheduleParser.Special([divided], MaterialKind.ExamReturn);
        var (doc, result) = RecoveryRules.Recover([divided], RecoveryKind.Return, Digest);
        foreach (var value in new[] { parsed, RecoveryConversion.Special(doc, result) })
            Assert.Equal("1_2", Assert.Single(value.Lessons, l => l.Names.Subject == "架空上").ClassName);
    }

    [Fact]
    public void MissingReturnSeparatorIsAllowedOnlyAcrossEmptyCells()
    {
        var page = Page("return-merged");
        var lines = page.Lines.SelectMany(l => l.Horizontal && l.Y1 == 170
            ? new[] { l with { X2 = 420 }, l with { X1 = 500 } } : [l]);
        var broken = page with { Lines = [.. lines] };
        SameReturnLessons(page, broken);
        var ambiguous = broken with { Glyphs = [.. page.Glyphs, new("架空不明", 422, 162, 12, 3)] };
        Assert.Equal("P14", Assert.Throws<PdfParseException>(() => PdfScheduleParser.Special([ambiguous], MaterialKind.ExamReturn)).Stage);
        Assert.Equal("P14", Assert.Throws<RecoveryException>(() => RecoveryRules.Recover([ambiguous], RecoveryKind.Return, Digest)).Stage);
    }

    [Fact]
    public void BoxedReturnNoteNeedsItsOwnClassColumnLabel()
    {
        var page = Page("return-merged");
        var lines = page.Lines.Select(l => l.Vertical && l.X1 is 110 or 140 or 1740 ? l with { Y2 = 570 } : l);
        var unlabelled = page with { Lines = [.. lines, new(110, 570, 1740, 570)], Glyphs = [.. page.Glyphs, new("架空注記", 155, 550, 15, 4)] };
        Assert.Equal("P14", Assert.Throws<PdfParseException>(() => PdfScheduleParser.Special([unlabelled], MaterialKind.ExamReturn)).Stage);
        Assert.Equal("P14", Assert.Throws<RecoveryException>(() => RecoveryRules.Recover([unlabelled], RecoveryKind.Return, Digest)).Stage);
        SameReturnLessons(page, unlabelled with { Glyphs = [.. unlabelled.Glyphs, new("備考", 115, 550, 12, 4)] });
    }

    [Fact]
    public void SteppedExamHeadingKeepsTheFirstDateInBothReaders()
    {
        var page = Page("exam-plain");
        var lines = page.Lines.Where(l => !l.Horizontal || l.Y1 != 170);
        var stepped = page with { Lines = [.. lines, new(0, 170, 90, 170), new(90, 173, 170, 173), new(170, 170, 330, 170)] };
        Assert.Equivalent(PdfScheduleParser.Special([page], MaterialKind.Exam),
            PdfScheduleParser.Special([stepped], MaterialKind.Exam), strict: true);
        var (doc, result) = RecoveryRules.Recover([stepped], RecoveryKind.Exam, Digest);
        Assert.Equal(["2026-04-01", "2026-04-02"], RecoveryConversion.Special(doc, result).Lessons.Select(l => l.Date));
    }

    [Fact]
    public void SpecialCellTextDoesNotAllocateAPageSizedSortPerCell()
    {
        var page = Page("return-merged");
        var extra = Enumerable.Range(0, 5000).Select(i => new PdfGlyph("注", 5, 900 + i % 10, 2, 2));
        var grid = new PdfGrid(page with { Glyphs = [.. page.Glyphs, .. extra] });
        var box = new PdfBox(140, 220, 180, 245);
        Assert.Equal("架空科目A", grid.TimetableText(box)[0]);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++) grid.TimetableText(box);
        // Even one array of all glyph references per call exceeds this.
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 2_000_000);
    }
}
