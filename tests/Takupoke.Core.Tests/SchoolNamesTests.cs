using Takupoke.Core;
using Xunit;

namespace Takupoke.Core.Tests;

public sealed class SchoolNamesTests
{
    private static SyllabusSubject Subject(string name, int grade, params string[] teachers) =>
        new("fake", "subject_code", name, "架空区分", "架空区分", [grade], [], 2026, teachers);
    private static NormalLesson Lesson(string cls, string subject, string teacher = "", string room = "") =>
        new(cls, 1, 1, new(subject, teacher, room), "架空原文", 1);

    [Fact]
    public void IdentityRuleKeepsTheSavedLessonNameUntilASyllabusMatchIsFound()
    {
        var lesson = Lesson("2_CN", "架回") with { Names = new("架回", SubjectFullName: "架空回路") };
        var data = new ScheduleData(new(2026, "前期", [lesson]));
        Assert.Equal("架空回路", SchoolNames.Build(data, null, 2026).Weekly(lesson, null).DetailSubject);
        var syllabus = new SyllabusData(2, 1, [new("35", 2026, [Subject("架空回路演習", 2)])]);
        Assert.Equal("架空回路演習", SchoolNames.Build(data, syllabus, 2026).Weekly(lesson, null).DetailSubject);
    }

    [Fact]
    public void OnlyTheMatchingYearGradeDepartmentAndSubjectsTeachersCanExpandNames()
    {
        var lessons = new[] { Lesson("2_CN", "架回1", "架甲・模擬、架乙"), Lesson("2_CN", "架実"),
            Lesson("2_CN", "留 架回Ⅰ", "同姓"), Lesson("2_ES", "架回1"), Lesson("AI_1", "架研") };
        var syllabus = new SyllabusData(2, 39, [
            new("35", 2026, [Subject("架空・回路Ⅰ", 2, "架甲　例Ａ", "架乙 例Ｂ", "同姓 例Ｃ", "同姓 例Ｄ"),
                Subject("架空実習", 2, "模擬 例Ｅ"), Subject("架空実験", 2), Subject("架空基礎回路1", 3)]),
            new("35", 2025, [Subject("架空回路実習1", 2)]), new("38", 2026, [Subject("架空研究", 1)])]);
        var rules = SchoolNames.Build(new(new(2026, "前期", lessons)), syllabus, 2032);
        var names = lessons.Select(l => rules.Weekly(l, null)).ToArray();
        Assert.Equal(["架空・回路Ⅰ", "架実", "架空・回路Ⅰ", "架回1", "架空研究"], names.Select(n => n.DetailSubject));
        Assert.Equal("架甲　例Ａ・模擬・架乙 例Ｂ", names[0].DetailTeacher);
        Assert.Equal("同姓", names[2].DetailTeacher);
        Assert.Equal("架回1", lessons[0].Names.Subject);
    }

    [Fact]
    public void ChangeOnlyAbbreviationsUseConfirmedSuffixesAndKeepUnknownParentheses()
    {
        var change = new ScheduleChange("2026-04-06", "2_CN", "1", "架電工（模）（架室）", "架空行事（架空分野）", "", "", "", "", "");
        var timetable = new TimetableAnalysis(2026, "前期", []) { Legend = new([new("架室", "架空教室", "架空棟")], []) };
        var syllabus = new SyllabusData(2, 39, [new("35", 2026, [Subject("架空電子工学", 2, "模擬 例Ａ")])]);
        var rules = SchoolNames.Build(new(timetable, [change]), syllabus, 2026);
        var shown = rules.Present(change);
        Assert.Equal(("架空電子工学", "模擬 例Ａ", "架空教室（架空棟）"),
            (shown.Before.DetailSubject, shown.Before.DetailTeacher, shown.Before.DetailRoom));
        Assert.Equal(change.AfterSubject, shown.After.DetailSubject);
        Assert.Equal("架電工（模）（架室）", change.BeforeSubject);
    }

    [Fact]
    public void ReturnNotesWinOnlyForReturnsAndConflictingRoomsStayUnchanged()
    {
        var weekly = new TimetableAnalysis(2026, "前期", [Lesson("2_IT", "架空", room: "甲・重・乙")])
            { Legend = new([new("甲", "架空室Ａ", null), new("重", "架空室Ｂ", null), new("重", "架空室Ｃ", null)], []) };
        var returned = new SpecialAnalysis(MaterialKind.ExamReturn, 2026, ["2026-04-06"], ["2_IT"], new Dictionary<int, TimeRange>(),
            [new("2026-04-06", "2_IT", 1, 1, 1, null, ["架空", "", "甲"], 1)])
            { Legend = new([new("甲", "架空返却室", null), new("乙", "架空別室", null)], []) };
        var rules = SchoolNames.Build(new(weekly, Specials: [returned]), null, 2026);
        Assert.Equal("架空室Ａ・重・架空別室", rules.Weekly(weekly.Lessons[0], null).DetailRoom);
        Assert.Equal("架空室Ａ", rules.Apply(returned.Lessons[0].Names, "2_IT", MaterialKind.Exam).DetailRoom);
        Assert.Equal("架空返却室", rules.Apply(returned.Lessons[0].Names, "2_IT", MaterialKind.ExamReturn).DetailRoom);
    }

    [Fact]
    public void FirstYearUsesAllDepartmentsAndThePrintedElectiveOrder()
    {
        var art = Lesson("1_ES", "芸術", "甲・乙・丙", "書・美・音");
        var weekly = new TimetableAnalysis(2026, "前期", [art, Lesson("1_ES", "架空基礎ＥＳ")])
            { Legend = new([], [new("書道", "架空室Ａ"), new("美術", "架空室Ｂ"), new("音楽", "架空室Ｃ")]) };
        var rules = SchoolNames.Build(new(weekly), new(2, 39, [new("49", 2026,
            [Subject("架空基礎", 1), Subject("芸術（書道）", 1, "甲例 Ａ"), Subject("芸術（美術）", 1, "乙例 Ｂ")])]), 2026);
        Assert.Equal("架空基礎", rules.Weekly(weekly.Lessons[1], null).DetailSubject);
        var all = rules.Weekly(art, null);
        Assert.Equal(("芸術（書道・美術・音楽）", "甲例 Ａ・乙例 Ｂ・丙", "架空室Ａ・架空室Ｂ・架空室Ｃ"),
            (all.DetailSubject, all.DetailTeacher, all.DetailRoom));
        var one = rules.Weekly(art, "書道");
        Assert.Equal(("芸術（書道）", "甲例 Ａ", "架空室Ａ"), (one.DetailSubject, one.DetailTeacher, one.DetailRoom));
        Assert.Equal(("甲", "書"), (one.Teacher, one.Room));
    }
}
