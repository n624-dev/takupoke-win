using Takupoke.Core;
using Xunit;

namespace Takupoke.Core.Tests;

public sealed class SchedulePresentationTests
{
    [Fact]
    public void ContextualInternationalChangesUseClassAndSchoolYearBeforeReplacingOrdinaryLessons()
    {
        var mapping = new MappingRules([new("留 架空正式科目A", "架空正式科目A", ["1_CN", "2_CN"], true)], [], [],
            [new("架空教員A", "架空正式教員A", "架空正式科目A", "1_CN", 2032)]);
        foreach (var (date, cls, subject, hidden) in new[] {
            ("2032-04-05", "1_CN", "架空正式科目A（架空教員A）", true),
            ("2033-03-07", "1_CN", "架空正式科目A（架空教員A）", true),
            ("2033-04-04", "1_CN", "架空正式科目A（架空教員A）", false),
            ("2032-04-05", "2_CN", "架空正式科目A（架空教員A）", false),
            ("2032-04-05", "1_CN", "架空正式科目A（架空未確認教員B）", false),
            ("2032-04-05", "1_CN", "架空正式科目A", true) })
        {
            var day = DateOnly.Parse(date);
            var row = Change(after: subject) with { ChangeDate = date, ClassName = cls };
            var normal = Normal with { ClassName = cls, Weekday = day.SchoolWeekday() };
            var data = new ScheduleData(new(day.SchoolYear(), day.Month < 4 ? "後期" : "前期", [normal]), [row]);
            var presentation = new SchedulePresentation(data, mapping);
            var engine = presentation.Engine(new());
            var block = Assert.Single(engine.Blocks(day, cls));
            if (hidden) Assert.Equal(normal, Assert.IsType<NormalContent>(block.Content).Lesson);
            else Assert.Equal(row, Assert.IsType<ChangeContent>(block.Content).Change);
            Assert.Equal(hidden ? 0 : 1, engine.Changes(new HashSet<string> { cls }, ChangeRange.All, day, day.Monday()).Count());
            var included = Assert.Single(presentation.Engine(new() { International = true }).Blocks(day, cls));
            Assert.Equal(row, Assert.IsType<ChangeContent>(included.Content).Change);
            Assert.Equal(row, Assert.Single(engine.Slot(day, 1, cls).Changes));
        }
        var standard = mapping with { Teachers = [new("架空教員A", "架空正式教員A")], TeacherContexts = [] };
        Assert.True(standard.IsInternationalChangeField("架空正式科目A（架空教員A）", "1_CN", 2033));
    }

    [Fact]
    public void DisjointChangeAppliesToItsOwnPeriodsAndFindsTheirOriginals()
    {
        var change = Change() with { Period = "1,3" };
        var normal = new[] { Normal, Normal with { Period = 2 }, Normal with { Period = 3, Names = new("架空科目C") } };
        var data = new ScheduleData(new(2032, "前期", normal), [change]);
        var presentation = new SchedulePresentation(data, Mapping);
        Assert.Equal([1, 3], presentation.NormalOriginals(change).Select(l => l.Period));
        Assert.Equal("架空科目A・架空科目C", presentation.BeforeSubject(change, detail: true));
        Assert.All(new[] { 1, 3 }, period => Assert.Equal(change, Assert.Single(presentation.Engine(new()).Slot(Day, period, "1_CN").Changes)));
        Assert.Empty(presentation.Engine(new()).Slot(Day, 2, "1_CN").Changes);
        foreach (var kind in new[] { MaterialKind.Exam, MaterialKind.ExamReturn })
        {
            var special = new SpecialAnalysis(kind, 2032, [Day.Iso()], ["1_CN"], new Dictionary<int, TimeRange>(),
                new[] { 1, 2, 3 }.Select(p => new SpecialLesson(Day.Iso(), "1_CN", p, p, p, null, ["架空科目B"], 1)).ToArray());
            var duringSpecial = new SchedulePresentation(data with { Specials = [special] }, Mapping);
            Assert.Empty(duringSpecial.NormalOriginals(change));
            Assert.Equal([1, 3], duringSpecial.SpecialOriginals(change).Select(s => s.Lesson.Period));
        }
    }
    private static readonly DateOnly Day = new(2032, 4, 5);
    private static readonly NormalLesson Normal = new("1_CN", 1, 1, new("架空科目A", "架空教員A", "架空教室A"), "架空原文", 1);
    private static ScheduleChange Change(string before = "", string after = "架空科目B") => new(Day.Iso(), "1_CN", "1", before, after, "", "", "補講", "架空原文B", "架空正規化B");
    private static readonly MappingRules Mapping = new([new("架空科目A", "架空正式科目A"), new("架空科目B", "架空正式科目B")], [], []);
    [Fact]
    public void HomeAlwaysIncludesChangesWhenWeekViewIsSetToNormal()
    {
        var presentation = new SchedulePresentation(new(new(2032, "前期", [Normal]), [Change()]), Mapping);
        var preferences = new UserPreferences { IncludesChanges = false };
        Assert.IsType<NormalContent>(Assert.Single(presentation.Engine(preferences).Blocks(Day, "1_CN")).Content);
        Assert.IsType<ChangeContent>(Assert.Single(presentation.Engine(preferences, home: true).Blocks(Day, "1_CN")).Content);
    }
    [Fact]
    public void EmptyBeforeSubjectUsesOnlyNormalSourceNamesAndNeverSpecialsOrFullNames()
    {
        var presentation = new SchedulePresentation(new(new(2032, "前期", [Normal])), Mapping);
        Assert.Equal("架空科目A", presentation.BeforeSubject(Change(), detail: true));
        var special = new SpecialAnalysis(MaterialKind.Exam, 2032, [Day.Iso()], ["1_CN"], new Dictionary<int, TimeRange>(),
            [new(Day.Iso(), "1_CN", 1, 1, 1, null, ["架空科目B"], 1)]);
        var duringExam = new SchedulePresentation(new(new(2032, "前期", [Normal]), Specials: [special]), Mapping);
        Assert.Equal("記載なし", duringExam.BeforeSubject(Change()));
        Assert.Single(duringExam.SpecialOriginals(Change()));
        Assert.Empty(duringExam.NormalOriginals(Change()));
    }
    [Fact]
    public void SpecialNamesUseMappingOnlyOnHomeWhileWeekAndDetailRetainPdfSpelling()
    {
        var presentation = new SchedulePresentation(new(), Mapping);
        var block = new ScheduleBlock(1, 1, new SpecialContent(MaterialKind.Exam, new(Day.Iso(), "1_CN", 1, 1, 1, null, ["架空科目A"], 1), null));
        Assert.Equal("架空正式科目A", presentation.Names("1_CN", block, home: true).DetailSubject);
        Assert.Equal("架空科目A", presentation.Names("1_CN", block).DetailSubject);
    }
    [Fact]
    public void InternationalChangesAreFilteredFromListAsWellAsGrid()
    {
        var mapping = new MappingRules([new("留 架空科目B", "架空正式科目B", InternationalStudent: true)], [], []);
        var data = new ScheduleData(Changes: [Change(after: "架空科目B")]);
        var presentation = new SchedulePresentation(data, mapping);
        var selected = new HashSet<string> { "1_CN" };
        Assert.Empty(presentation.Engine(new()).Changes(selected, ChangeRange.All, Day, Day.Monday()));
        Assert.Single(presentation.Engine(new() { International = true }).Changes(selected, ChangeRange.All, Day, Day.Monday()));
    }
    [Theory]
    [InlineData("2032-04-10", "2032-04-05", "2032-04-12")]
    [InlineData("2032-04-11", "2032-04-05", "2032-04-12")]
    public void HomeWeekContainsTodayOnWeekendWhileInitialWeekCanAdvance(string value, string current, string initial)
    {
        var day = DateOnly.Parse(value);
        Assert.Equal(current, day.Monday().Iso()); Assert.Equal(initial, day.DisplayWeekStart().Iso());
    }
    [Fact]
    public void GridTransformsNeverChangeHomeTextOrPersistedSource()
    {
        const string source = "架空ｶﾅ・科目\nA";
        Assert.Equal("架空カナ・科目A", DisplayText.Continuous(source));
        Assert.Equal("架空カナ•科目A", DisplayText.CellSubject(source));
        Assert.Equal("架空ｶﾞﾊﾟA", DisplayText.HalfWidthKana("架空ガパA"));
        Assert.Equal("教員A", DisplayText.Metadata("（教員A）"));
    }
    [Fact]
    public void ChangeCardKeepsLastUnambiguousShortSpellingWhenNoneFits()
    {
        Assert.Equal("架空ｶﾅ", DisplayText.ChangeCardSubject("架空科目正式名A", "架空カナ", _ => false));
        Assert.Equal("架空科目正式名A", DisplayText.ChangeCardSubject("架空科目正式名A", null, _ => false));
    }
}
