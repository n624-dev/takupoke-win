using Xunit;

namespace Takupoke.Core.Tests;

public sealed class ChangeTargetsTests
{
    private static readonly DateOnly Day = new(2027, 4, 6);
    private static readonly DateTimeOffset At = new(2027, 4, 1, 0, 0, 0, TimeSpan.Zero);
    private static ScheduleChange Change(string cls, string period, string after = "架空科目B", int row = 2) =>
        new(Day.Iso(), cls, period, "架空科目A", after, "", "", "変更", "架空原文", "架空正規化", "変更") { SourceRow = row };
    private static ChangeUnresolvedTargets Pending(string period, params string[] grades) =>
        new(9, Day.Iso(), period, new(2027, grades, PendingScopeReason.UndefinedSchoolYear), [], null, "架空原文", "架空原文");
    private static RetainedChangeEdition Edition(string digest, params ScheduleChange[] rows) => new(new(digest, digest + ".xlsx", ClassCatalog.Version, 2026, At, At), rows);
    private static IReadOnlyList<RetainedChangeEdition> Retain(ChangeResolution current, RetainedChangeEdition? previous,
        IReadOnlyList<RetainedChangeEdition>? older = null, string digest = "new", params int[] excluded) =>
        ChangeRetention.Retain(current, digest, "fictional-source", false, previous, older, ChangeWithdrawals.None with { ExcludedRows = excluded.ToHashSet() }).Editions;

    [Fact]
    public void ReinstatedCorrectionCanBeRetainedAgainWhileAnotherRowIsPending()
    {
        var row = Change("2_CN", "1") with { PersonallyEdited = true };
        var withdrawn = ChangeWithdrawals.None with { Fingerprints = [NotificationDiff.Fingerprint(row).Fingerprint] };
        var restored = ChangeRetention.Retain(new([row], [Pending("1", "2")]), "same", "file", true, Edition("same"), null, withdrawn);
        Assert.Empty(restored.Undone);
        var later = ChangeRetention.Retain(new([], [Pending("1", "2")]), "same", "file", true, Edition("same", row), null,
            withdrawn with { Fingerprints = restored.Undone });
        Assert.Equal(row, Assert.Single(Assert.Single(later.Editions).Records));
    }

    [Fact]
    public void OnlyThePeriodsStillWaitingForClassesKeepEarlierRows()
    {
        var current = new ChangeResolution([Change("2_ES", "1")], [Pending("1,2", "2")]);
        var kept = Assert.Single(Retain(current, Edition("old", Change("2_CN", "1~3"), Change("2_CN", "4"), Change("3_CN", "1"), Change("2_ES", "1"))));
        var row = Assert.Single(kept.Records);
        Assert.Equal(("2_CN", "1~3"), (row.ClassName, row.Period)); Assert.Equal([1, 2], row.RetainedPeriods!);

        var shown = ChangeRetention.ScheduleRecords(current.Records, current.Unresolved, [kept]);
        Assert.Equal(["2_CN", "2_ES"], shown.Select(change => change.ClassName));
        Assert.Equal("old", shown[0].RetainedFrom!.SourceDigest); Assert.Equal("1・2限", shown[0].DisplayPeriod);
        Assert.Null(shown[1].RetainedFrom);
    }
    [Fact]
    public void NewerEvidenceWinsAndNothingIsKeptAfterEveryTargetIsConfirmed()
    {
        var current = new ChangeResolution([], [Pending("1~3", "2")]);
        var older = Edition("older", Change("2_CN", "1~3"));
        var result = Retain(current, Edition("old", Change("2_CN", "1~3", row: 5)), [older]);
        Assert.Equal("old", Assert.Single(result).Provenance.SourceDigest);
        Assert.Empty(Retain(new([Change("2_CN", "1")], []), Edition("old", Change("2_CN", "2"))));
        Assert.Empty(Retain(current, null, [older]));
    }
    [Fact]
    public void ARowTheUserExcludedFromTheSameFileDoesNotComeBack()
    {
        var current = new ChangeResolution([], [Pending("1", "2")]);
        Assert.Empty(Retain(current, Edition("same", Change("2_CN", "1", row: 4)), digest: "same", excluded: 4));
        Assert.Single(Retain(current, Edition("same", Change("2_CN", "1", row: 4)), digest: "other", excluded: 4));
    }
    [Fact]
    public void AnUnreadablePeriodKeepsTheWholeGradeOfTheDayPending()
    {
        var coverage = new PendingChangeCoverage([Pending("放課後", "2")]);
        Assert.True(coverage.Includes(Day.Iso(), "2_CN", "7")); Assert.False(coverage.Includes(Day.Iso(), "3_CN", "7"));
        Assert.False(coverage.Includes(Day.AddDays(1).Iso(), "2_CN", "7"));
        Assert.Equal([1, 3], coverage.AffectedPeriods(Change("2_CN", "1,3"))!);
        Assert.Null(coverage.AffectedPeriods(Change("2_CN", "未定")));
    }
    [Fact]
    public void PendingDaysAreShownAndReachableOnlyWhileChangesAreIncluded()
    {
        var saturday = new DateOnly(2027, 10, 9); var target = Pending("1", "2") with { Date = saturday.Iso() };
        var data = new ScheduleData(Changes: [], PendingChanges: [target]);
        var holiday = data with { Events = [new(saturday.Iso(), "架空休業日", "授業なし", Classification: EventClassification.NoClass)] };
        var late = holiday with { PendingChanges = [target with { Period = "9" }] };
        Assert.Equal(9, new TimetableEngine(late).WeekPeriodCount(saturday.Monday(), ["2_CN"], []));
        Assert.Equal(8, new TimetableEngine(late, false).WeekPeriodCount(saturday.Monday(), ["2_CN"], []));
        Assert.Null(new TimetableEngine(holiday).FullDayEventTitle(saturday, ["2_CN"]));
        Assert.Equal("架空休業日", new TimetableEngine(holiday, false).FullDayEventTitle(saturday, ["2_CN"]));
        var engine = new TimetableEngine(data);
        Assert.Contains(saturday, engine.DisplayedDays(saturday.Monday(), ["2_CN"]));
        Assert.DoesNotContain(saturday, engine.DisplayedDays(saturday.Monday(), ["3_CN"]));
        Assert.DoesNotContain(saturday, new TimetableEngine(data, false).DisplayedDays(saturday.Monday(), ["2_CN"]));
        var next = Pending("1", "2") with { Date = "2027-10-05" };
        Assert.Equal(new DateOnly(2027, 10, 4), new TimetableEngine(new(Changes: [], PendingChanges: [next])).ReachableWeeks(new(2027, 9, 1), ["2_CN"]).Upper);
        Assert.Equal([target], engine.PendingTargets(["2_CN"], saturday)); Assert.Empty(engine.PendingTargets(["1_CN"], saturday));
        Assert.Empty(engine.PendingTargets(["2_CN"], ChangeRange.Today, saturday.AddDays(1), saturday.Monday()));
        Assert.Single(engine.PendingTargets(["2_CN"], ChangeRange.Week, saturday, saturday.Monday()));
    }
    [Fact]
    public void AConfirmedChangeWinsOverAnEarlierResultInTheSamePeriod()
    {
        var retained = Change("2_CN", "1", "架空科目C") with { RetainedFrom = Edition("old").Provenance };
        Assert.Equal("架空科目B", TimetableEngine.EffectiveChange([retained, Change("2_CN", "1")])!.AfterSubject);
        Assert.Equal("架空科目C", TimetableEngine.EffectiveChange([retained])!.AfterSubject);
    }

    [Fact]
    public void PendingRowCannotInheritAnOlderInterpretationOfTheSameFile()
    {
        var current = new ChangeResolution([], [Pending("1", "2")]);
        var old = Edition("same", Change("2_CN", "1", row: 9), Change("2_ES", "1", row: 4));
        var other = Edition("earlier", Change("2_ZZ", "1", row: 9));
        var kept = ChangeRetention.Retain(current, "same", null, false, old, [old, other],
            ChangeWithdrawals.None, parserVersion: ClassCatalog.Version + 1);
        Assert.Equal(["2_ES", "2_ZZ"], kept.Editions.SelectMany(e => e.Records).Select(row => row.ClassName));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WithdrawalsCompareCellsEvenWhenOriginalTextCollides(bool exclude)
    {
        string[] headings = ["学 年", "学科・クラス", "月日", "時限", "X", "Y"];
        ChangeEditTable Table(string x, string y) => new("架空", headings, [headings, ["2", "ZZ", Day.Iso(), "1", x, y]], 1);
        var old = Table("a | Y:b", "");
        var other = Table("a", "b");
        ScheduleChange Read(ChangeEditTable table) => Assert.Single(table.Resolve(new Dictionary<int, ChangeRowEdit>(), 2027).Records);
        var row = Read(old) with { PersonallyEdited = true };
        Assert.Equal(row.RawText, Read(other).RawText);
        var edition = Edition("old", row) with { SourceIdentity = "file", Personal = true };
        var pending = new ChangeResolution([], [Pending("1", "2")]);
        ChangeRetentionResult Apply(ChangeEditTable table)
        {
            var before = new Dictionary<int, ChangeRowEdit> { [2] = ChangeRowEdit.None.WithValue(3, "1", "時限") };
            var after = new Dictionary<int, ChangeRowEdit>();
            if (exclude) { before.Clear(); after[2] = new() { Excluded = true }; }
            var withdrawals = ChangeWithdrawals.Create(table, before, after, pending, true, []);
            return ChangeRetention.Retain(pending, "new", "file", true, edition, null, withdrawals);
        }
        Assert.Single(Apply(other).Editions);
        Assert.Empty(Apply(old).Editions);
        Assert.Empty(Apply(new("架空", [.. headings, "備考"], [[.. headings, "備考"], ["2", "ZZ", Day.Iso(), "1", "a | Y:b", "", ""]], 1)).Editions);
    }
}
