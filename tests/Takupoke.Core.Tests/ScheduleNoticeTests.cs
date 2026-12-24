using Takupoke.Core;
using Xunit;

namespace Takupoke.Core.Tests;

public sealed class ScheduleNoticeTests
{
    private static readonly DateOnly Today = new(2032, 4, 5);
    private static readonly string File = new('a', 64), Other = new('b', 64);
    private static readonly string Selection = ScheduleNotice.SelectionRevision(["3_IT", "2_CN"], false, "rules-1");
    private static ScheduleNotice Changes(params int[] days) => ScheduleNotice.Create("changes", File, Selection, days.Select(Today.AddDays));
    private static DateOnly? Target(ScheduleNotice notice, string? current, string? selection = null, bool shows = true, params int[] upcoming) =>
        notice.Target(Today, current, selection ?? Selection, shows, upcoming.Select(Today.AddDays));

    [Fact]
    public void TheAnnouncedDayIsUsedOnlyForTheSameFileAndSettings()
    {
        var notice = Changes(14, -2, 7);
        Assert.Equal(Today.AddDays(7), Target(notice, File, null, true, 1)); Assert.Equal(NoticeEdition.Same, notice.Edition(File));
        Assert.Equal(Today.AddDays(1), Target(notice, Other, null, true, 21, 1, -1)); Assert.Equal(NoticeEdition.Replaced, notice.Edition(Other));
        Assert.Equal(Today.AddDays(1), Target(notice, null, null, true, 1)); Assert.Equal(NoticeEdition.Unavailable, notice.Edition(null));
        Assert.Equal(Today.AddDays(1), Target(notice, File, ScheduleNotice.SelectionRevision(["3_IT"], false, "rules-1"), true, 1));
        Assert.Null(Target(notice, File, null, false)); Assert.Null(Target(notice, Other, null, true, -1));
        // Every announced day has passed, but today is still today.
        Assert.Null(Target(Changes(-3, -1), File)); Assert.Equal(Today, Target(Changes(-3, 0), File));
        Assert.Equal(Today.AddDays(4), Target(ScheduleNotice.Create("exam", File, Selection), File, null, false, 9, 4));
    }
    [Fact]
    public void SelectionDependsOnEverySettingButNotOnTheOrderOfClasses()
    {
        Assert.Equal(Selection, ScheduleNotice.SelectionRevision(["2_CN", "3_IT"], false, "rules-1"));
        Assert.Equal(4, new[] { Selection, ScheduleNotice.SelectionRevision(["3_IT"], false, "rules-1"), ScheduleNotice.SelectionRevision(["2_CN", "3_IT"], true, "rules-1"),
            ScheduleNotice.SelectionRevision(["2_CN", "3_IT"], false, "rules-2") }.Distinct().Count());
    }
    [Fact]
    public void ArgumentsReturnUnchangedAndStayWellInsideTheWindowsLimit()
    {
        var notice = Changes(Enumerable.Range(0, 400).ToArray());
        Assert.Equal(ScheduleNotice.DayLimit, notice.Days.Count);
        Assert.True(notice.Arguments().Sum(pair => pair.Key.Length + pair.Value.Length + 2) < 1000);
        var read = ScheduleNotice.Read(notice.Arguments())!;
        Assert.Equal(notice.Days, read.Days); Assert.Equal((notice.Kind, notice.Document, notice.Selection), (read.Kind, read.Document, read.Selection));
    }
    [Fact]
    public void OldAndDamagedArgumentsNeverInventATarget()
    {
        static ScheduleNotice? Read(params (string Key, string Value)[] pairs) => ScheduleNotice.Read(pairs.Select(pair => new KeyValuePair<string, string>(pair.Key, pair.Value)));
        Assert.Null(Read(("destination", "timetable"))); Assert.Null(Read()); Assert.Null(Read(("destination", "timetable"), ("kind", "fictional")));
        var damaged = Read(("destination", "timetable"), ("kind", "changes"), ("document", "ABC"), ("selection", new string('A', 64)), ("days", "20320230,x,,20320406"))!;
        Assert.Null(damaged.Document); Assert.Null(damaged.Selection); Assert.Equal([new DateOnly(2032, 4, 6)], damaged.Days);
        Assert.Equal(NoticeEdition.Unavailable, damaged.Edition(File));
    }
}
