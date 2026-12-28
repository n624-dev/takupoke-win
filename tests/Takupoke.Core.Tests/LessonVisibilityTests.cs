using Takupoke.Core;
using Xunit;

namespace Takupoke.Core.Tests;

public sealed class LessonVisibilityTests
{
    private static readonly DateOnly Day = new(2032, 4, 5);
    private static readonly UserPreferences Choice = new() { SelectedClasses = ["1_CN"], ArtElective = "美術", International = true };
    private static ScheduleChange Change(string subject, string period) => new(Day.Iso(), "1_CN", period, subject, subject, "", "", "", "", "");

    [Fact]
    public void OnlyDefiniteOtherOptionsOfOnesOwnFirstYearClassesAreHidden()
    {
        var visibility = new LessonVisibility(Choice);
        Assert.True(visibility.Hides("1_CN", " 芸術(音楽／書道)（架空教員）"));
        foreach (var text in new[] { "芸術", "芸術（架空）", "芸術（美術、書道）", "芸術史（音楽）", "芸術（音楽・不明）" })
            Assert.False(visibility.Hides("1_CN", text));
        Assert.False(visibility.Hides("1_IT", "芸術（音楽）"));
        Assert.True(visibility.Hides(Change("芸術（音楽）", "1") with { Note = "休講", AfterSubject = "休講" }));
        Assert.False(visibility.Hides(Change("芸術（音楽）", "1") with { AfterSubject = "架空科目" }));
        Assert.Empty(new LessonVisibility(Choice with { SelectedClasses = ["AI_1", "2_CN"] }).ArtRevision);
        Assert.Empty(new LessonVisibility(Choice with { ArtElective = "" }).ArtRevision);
    }

    [Fact]
    public void HiddenChangesLeaveTheOriginalInBothViewsAndOtherClassesInTheList()
    {
        var music = Change("芸術（音楽）", "1");
        var data = new ScheduleData(new(2032, "前期", [new("1_CN", 1, 1, new("芸術"), "", 1)]),
            [music, music with { ClassName = "1_ES" }]);
        var presentation = new SchedulePresentation(data, SchoolNames.Build(data, null, 2032), new(Choice));
        foreach (var home in new[] { false, true })
        {
            var engine = presentation.Engine(Choice, home);
            var block = Assert.Single(engine.Blocks(Day, "1_CN"));
            Assert.IsType<NormalContent>(block.Content);
            Assert.Equal("芸術（美術）", presentation.Names("1_CN", block, home).Subject);
            Assert.Equal("1_ES", Assert.Single(engine.Changes(new HashSet<string> { "1_CN", "1_ES" }, ChangeRange.All, Day, Day)).DisplayClassName);
        }
        Assert.IsType<ChangeContent>(Assert.Single(presentation.Engine(new()).Blocks(Day, "1_CN")).Content);
    }

    [Theory]
    [InlineData(MaterialKind.Exam)]
    [InlineData(MaterialKind.ExamReturn)]
    public void ExamsReturnsAndCountdownUseTheSameChoice(MaterialKind kind)
    {
        var special = new SpecialAnalysis(kind, 2032, [Day.Iso()], ["1_CN"], new Dictionary<int, TimeRange>(),
            [new(Day.Iso(), "1_CN", 1, 1, 1, null, ["芸術（音楽）"], 1), new(Day.Iso(), "1_CN", 2, 2, 2, null, ["芸術（美術）"], 1)]);
        var engine = new SchedulePresentation(new(Specials: [special]), null).Engine(Choice, true);
        Assert.Equal(2, Assert.Single(engine.Blocks(Day, "1_CN")).StartPeriod);
        if (kind == MaterialKind.Exam) Assert.Equal(["芸術（美術）"], engine.ExamSubjects(Day, Choice.SelectedClasses));
    }

    [Fact]
    public void UnconfirmedChangesCannotCarryOldElectiveVisibilityIntoAnotherChoice()
    {
        var old = new NotificationBaseline(NotificationDiff.Fingerprints([Change("芸術（音楽）", "1")]));
        var pending = new ChangeUnresolvedTargets(2, Day.Iso(), "1", new(2032, ["1"], PendingScopeReason.UndefinedGrade),
            [], 1, "架空原文", "架空原文");
        var art = new LessonVisibility(Choice).ArtRevision;
        var held = NotificationDiff.Reconcile(old, [], new Dictionary<string, string>(), Day, Choice.SelectedClasses.ToHashSet(),
            true, false, unresolved: new([pending]), scope: new(true, true, art, art));
        Assert.Equal(ChangeVisibility.NotInTimetable, Assert.Single(held.Changes!).Visibility);
        Assert.Empty(held.Pending!);
    }

    [Fact]
    public void ChoosingAnotherOptionDoesNotAnnounceAFileChange()
    {
        var rows = new[] { Change("芸術（音楽）", "1"), Change("芸術（美術）", "2") };
        NotificationBaseline Compare(NotificationBaseline previous, LessonVisibility visibility) =>
            NotificationDiff.Reconcile(previous, NotificationDiff.Fingerprints(rows, visibility: visibility),
                new Dictionary<string, string>(), Day, Choice.SelectedClasses.ToHashSet(), true, false,
                scope: new(true, true, visibility.ArtRevision, visibility.ArtRevision));
        var own = new LessonVisibility(Choice);
        var all = new LessonVisibility(new());
        var added = Compare(new([]), own);
        Assert.Equal("2", Assert.Single(added.Pending!["changes"].ChangeTargets!).Period);
        var narrowed = Compare(Compare(new(), all), own);
        Assert.False(narrowed.Pending!.ContainsKey("changes"));
        Assert.False(Compare(narrowed, all).Pending!.ContainsKey("changes"));
    }
}
