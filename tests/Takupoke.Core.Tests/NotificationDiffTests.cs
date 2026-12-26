using Takupoke.Core;
using Xunit;

namespace Takupoke.Core.Tests;

public sealed class NotificationDiffTests
{
    private static ScheduleChange Change(string subject = "架空科目A", string date = "2032-04-05", string cls = "1_CN") => new(date, cls, "1,2", "架空科目B", subject, "", "", "", "架空原文", "架空比較文");
    private static readonly DateOnly Today = new(2032, 4, 5);
    private static readonly HashSet<string> Classes = ["1_CN"];
    [Fact]
    public void InitialImportSavesBaselineWithoutNotification()
    {
        var result = NotificationDiff.Reconcile(new(), NotificationDiff.Fingerprints([Change()]), new Dictionary<string, string> { ["exam"] = "fake-first" }, Today, Classes, true, true);
        Assert.Empty(result.Pending!);
        Assert.NotEmpty(result.Changes!);
    }
    private static readonly Dictionary<string, string> NoSpecials = [];
    private static NotificationBaseline Check(NotificationBaseline previous, ChangeNoticeScope scope, Func<ScheduleChange, bool>? international, params ScheduleChange[] rows) =>
        NotificationDiff.Reconcile(previous, NotificationDiff.Fingerprints(rows, international), NoSpecials, Today, Classes, true, true, scope: scope);
    private static int Announced(NotificationBaseline result) => result.Pending!.GetValueOrDefault("changes")?.Count ?? 0;

    private static NotificationBaseline Corrected(NotificationBaseline previous, string digest, PersonalChangeNotice? personal, params ScheduleChange[] rows) =>
        NotificationDiff.Reconcile(previous, NotificationDiff.Fingerprints(rows), NoSpecials, Today, Classes, true, true, source: new(digest, 1), personal: personal);
    private static string Print(ScheduleChange row) => NotificationDiff.Fingerprint(row).Fingerprint;
    private static ChangeNoticeEvidence Evidence(string[]? own = null, string[]? kept = null) => new(own ?? [], kept ?? [], new Dictionary<string, string>(), []);

    [Fact]
    public void SavingACorrectionIsNoNewsAndDropsOnlyTheUnsentNoticeAboutTheReplacedRow()
    {
        var start = Corrected(new(), "file-1", null, Change());
        Assert.Equal(0, Announced(Corrected(start, "file-1", new(JustSaved: true), Change("架空修正科目"))));
        // The same difference without a saved correction is announced.
        Assert.Equal(1, Announced(Corrected(start, "file-2", null, Change("架空更新科目"))));
        var other = Change(date: "2032-04-06");
        var unsent = Corrected(start, "file-2", null, Change("架空更新科目"), other);
        Assert.Equal(2, Announced(unsent));
        var saved = Corrected(unsent, "file-2", new(JustSaved: true), Change("架空修正科目"), other);
        Assert.Equal(["2032-04-06"], saved.Pending!["changes"].ChangeTargets!.Select(target => target.Date).Distinct().Where(date => date != "2032-04-05"));
        Assert.DoesNotContain(saved.Pending["changes"].ChangeTargets!, target => target.Row == Print(Change("架空更新科目")));
        // Afterwards the corrected row is what later files are compared with.
        Assert.DoesNotContain(Print(Change("架空更新科目")), saved.Changes!.Select(row => row.Fingerprint));
    }
    [Fact]
    public void ANewFileAnnouncesOnlyWhatTheSchoolChanged()
    {
        var start = Corrected(new(), "file-1", null, Change("架空修正科目"));
        var (own, school) = (Change("架空修正科目B"), Change("架空更新科目", "2032-04-06"));
        // A row that looks different only because of a correction, next to one that the school added.
        Assert.Equal(1, Announced(Corrected(start, "file-2", new(Evidence: Evidence([Print(own)], [Print(Change("架空修正科目"))])), own, school)));
        Assert.Equal(0, Announced(Corrected(start, "file-2", new(Evidence: Evidence([Print(own)], [Print(Change("架空修正科目"))])), own)));
        // Without that proof a missing or new row counts as the school's.
        Assert.Equal(1, Announced(Corrected(start, "file-2", new(Evidence: Evidence()))));
        Assert.Equal(0, Announced(Corrected(start, "file-2", new(Evidence: Evidence(kept: [Print(Change("架空修正科目"))])))));
    }
    [Fact]
    public void ARowTheUserTookBackIsNotAnnouncedAsRemoved()
    {
        var start = Corrected(new(), "file-1", null, Change(), Change(date: "2032-04-06"));
        Assert.Equal(1, Announced(Corrected(start, "file-2", null, Change())));
        var taken = Corrected(start, "file-2", new(Undone: [Print(Change(date: "2032-04-06"))]), Change());
        Assert.Equal(0, Announced(taken)); Assert.Single(taken.Changes!);
    }

    [Fact]
    public void ChangesHiddenFromTheTimetableAreNotAnnouncedAndSettingsAloneNeverAnnounceThem()
    {
        var hidden = new ChangeNoticeScope(true, false, "rules-1"); var shown = hidden with { International = true };
        var start = Check(new(), hidden, null, Change());
        var added = Check(start, hidden, null, Change(), Change("留 架空科目D", "2032-04-06"));
        Assert.Equal(0, Announced(added));
        Assert.Equal(0, Announced(Check(added, shown, null, Change(), Change("留 架空科目D", "2032-04-06"))));
        Assert.Equal(1, Announced(Check(start, shown, null, Change(), Change("留 架空科目D", "2032-04-06"))));
        // Withdrawing a row that was never shown is not news either.
        Assert.Equal(0, Announced(Check(added, hidden, null, Change())));
        Assert.Equal(1, Announced(Check(added, shown, null, Change())));
        // One visible change in the same update still counts, alone.
        Assert.Equal(1, Announced(Check(start, hidden, null, Change("架空更新"), Change("留 架空科目D", "2032-04-06"))));
        // A visible lesson replaced by a hidden one disappears from the timetable.
        Assert.Equal(1, Announced(Check(start, hidden, null, Change("留 架空科目D"))));
        // With changes switched off nothing is announced, and switching them on does not announce the past.
        var off = Check(start, hidden with { ShowsChanges = false }, null, Change("架空更新"));
        Assert.Equal(0, Announced(off)); Assert.Equal(0, Announced(Check(off, hidden, null, Change("架空更新"))));
    }
    [Fact]
    public void NewNameRulesNeitherAnnounceUnchangedRowsNorTrustVisibilityJudgedByTheOldOnes()
    {
        bool Rule(ScheduleChange change) => change.AfterSubject == "架空科目D";
        var old = new ChangeNoticeScope(true, false, "rules-1"); var next = new ChangeNoticeScope(true, false, "rules-2");
        var start = Check(new(), old, null, Change("架空科目D"));
        Assert.Equal(0, Announced(Check(start, next, Rule, Change("架空科目D"))));
        // The removed row can no longer be judged by the new rules.
        Assert.Equal(1, Announced(Check(start, old, null))); Assert.Equal(0, Announced(Check(start, next, Rule)));
    }
    [Fact]
    public void AnUnsentNoticeIsJudgedAgainByWhatIsShownNow()
    {
        var shown = new ChangeNoticeScope(true, true, "rules-1");
        var unsent = Check(Check(new(), shown, null), shown, null, Change("留 架空科目D"), Change(date: "2032-04-06"));
        Assert.Equal(2, Announced(unsent));
        Assert.Equal(1, Announced(Check(unsent, shown with { International = false }, null, Change("留 架空科目D"), Change(date: "2032-04-06"))));
        Assert.Equal(0, Announced(Check(unsent, shown with { ShowsChanges = false }, null, Change("留 架空科目D"), Change(date: "2032-04-06"))));
    }
    [Fact]
    public void ABaselineSavedBeforeVisibilityWasRecordedStillAnnouncesWithdrawals()
    {
        var saved = new NotificationBaseline([NotificationDiff.Fingerprint(Change())]);
        Assert.Null(saved.Changes![0].Visibility);
        Assert.Equal(1, Announced(Check(saved, new(true, false, "rules-1"), null)));
    }
    [Fact]
    public void AWholeSemesterOfConnectedRowsIsCountedQuickly()
    {
        string[] classes = ["2_CN", "2_ES", "2_IT", "3_CN", "3_ES", "3_IT"];
        var rows = Enumerable.Range(0, 180).SelectMany(day => Enumerable.Range(1, 8).SelectMany(period => classes.Select(cls =>
            new ChangeFingerprint(Today.AddDays(day).Iso(), cls, period.ToString(), $"row-{day}-{period}-{cls}", $"group-{day}-{period}", ChangeVisibility.Everyone)))).ToArray();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(180 * 8, NotificationDiff.ChangeCount([], rows, Today, classes.ToHashSet()));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
    }
    [Fact]
    public void ReorderingDuplicatesAndClassSelectionAloneDoNotNotify()
    {
        var previous = NotificationDiff.Fingerprints([Change(), Change("架空科目C")]);
        var next = NotificationDiff.Fingerprints([Change("架空科目C"), Change(), Change()]);
        Assert.Equal(0, NotificationDiff.ChangeCount(previous, next, Today, Classes));
        Assert.Equal(0, NotificationDiff.ChangeCount(previous, next, Today, new HashSet<string> { "2_CN" }));
    }
    [Fact]
    public void ChangedSameSlotCountsOnceAndIgnoresPastOrOtherClasses()
    {
        var previous = NotificationDiff.Fingerprints([Change()]);
        var next = NotificationDiff.Fingerprints([Change("架空科目C"), Change(date: "2032-04-04"), Change(cls: "2_CN")]);
        Assert.Equal(1, NotificationDiff.ChangeCount(previous, next, Today, Classes));
        Assert.Equal(1, NotificationDiff.ChangeCount(previous, [], Today, Classes));
    }
    [Fact]
    public void OnlySuccessfulSpecialAnalysisDigestsAreComparedAndDisabledKindsClearPending()
    {
        var previous = new NotificationBaseline(SpecialDigests: new Dictionary<string, string> { ["exam"] = "fake-first" });
        var result = NotificationDiff.Reconcile(previous, null, new Dictionary<string, string> { ["exam"] = "fake-second" }, Today, Classes, true, true);
        Assert.Equal(1, result.Pending!["exam"].Count);
        Assert.Empty(NotificationDiff.Reconcile(result, null, new Dictionary<string, string>(), Today, Classes, true, false).Pending!);
    }
    [Fact]
    public void PendingChangesAreFilteredByCurrentClassesAndDateWithoutChangingTheStableOsTag()
    {
        var baseline = NotificationDiff.Reconcile(new(), NotificationDiff.Fingerprints([Change(), Change(date: "2032-04-06", cls: "2_CN")]),
            new Dictionary<string, string>(), Today, new HashSet<string> { "1_CN", "2_CN" }, true, true);
        var updated = NotificationDiff.Fingerprints([Change("架空更新A"), Change("架空更新B", "2032-04-06", "2_CN")]);
        var pending = NotificationDiff.Reconcile(baseline, updated, new Dictionary<string, string>(), Today, new HashSet<string> { "1_CN", "2_CN" }, true, true);
        Assert.Equal(2, pending.Pending!["changes"].Count);
        var filtered = NotificationDiff.Reconcile(pending, updated, new Dictionary<string, string>(), Today.AddDays(1), new HashSet<string> { "2_CN" }, true, true);
        var remaining = filtered.Pending!["changes"];
        Assert.Equal(1, remaining.Count);
        Assert.Equal(pending.Pending["changes"].Fingerprint, remaining.Fingerprint);
        var target = Assert.Single(remaining.ChangeTargets!);
        Assert.Equal(("2032-04-06", "2_CN", "1,2"), (target.Date, target.ClassName, target.Period));
        Assert.Empty(NotificationDiff.Reconcile(filtered, updated, new Dictionary<string, string>(), Today.AddDays(2), Classes, true, true).Pending!);
    }
    [Fact]
    public void LegacyChangeNoticeIsDiscardedButComparisonBaselineRemainsUsable()
    {
        var changes = NotificationDiff.Fingerprints([Change()]);
        var legacy = new NotificationBaseline(changes, Pending: new Dictionary<string, PendingNotice> { ["changes"] = new("fake-legacy", 7) });
        var next = NotificationDiff.Reconcile(legacy, changes, new Dictionary<string, string>(), Today, Classes, true, true);
        Assert.Empty(next.Pending!);
        Assert.Equal(changes, next.Changes);
        var fresh = NotificationDiff.Reconcile(next, NotificationDiff.Fingerprints([Change("架空更新")]), new Dictionary<string, string>(), Today, Classes, true, true);
        Assert.Equal(1, fresh.Pending!["changes"].Count);
    }
    [Fact]
    public void UnsentSlotsAccumulateWithoutCountingRepeatedUpdatesToTheSameSlotTwice()
    {
        var baseline = NotificationDiff.Reconcile(new(), NotificationDiff.Fingerprints([Change(), Change(date: "2032-04-06")]), new Dictionary<string, string>(), Today, Classes, true, true);
        var first = NotificationDiff.Reconcile(baseline, NotificationDiff.Fingerprints([Change("架空更新A"), Change(date: "2032-04-06")]), new Dictionary<string, string>(), Today, Classes, true, true);
        Assert.Equal(1, first.Pending!["changes"].Count);
        var second = NotificationDiff.Reconcile(first, NotificationDiff.Fingerprints([Change("架空更新B"), Change("架空更新C", "2032-04-06")]), new Dictionary<string, string>(), Today, Classes, true, true);
        Assert.Equal(2, second.Pending!["changes"].Count);
        Assert.Equal(2, second.Pending["changes"].ChangeTargets!.Count);
    }

    [Fact]
    public void PartialStartupPreservesPersistedPendingButConfirmedAbsenceInvalidatesIt()
    {
        var before = NotificationDiff.Reconcile(new(), NotificationDiff.Fingerprints([Change()]), new Dictionary<string, string> { ["exam"] = "old" }, Today, Classes, true, true);
        var current = NotificationDiff.Fingerprints([Change("架空更新A")]);
        var pending = NotificationDiff.Reconcile(before, current, new Dictionary<string, string> { ["exam"] = "new" }, Today, Classes, true, true);
        Assert.Equal(2, pending.Pending!.Count);
        var reopened = System.Text.Json.JsonSerializer.Deserialize<NotificationBaseline>(System.Text.Json.JsonSerializer.Serialize(pending))!;
        var partial = NotificationDiff.Reconcile(reopened, null, new Dictionary<string, string>(), Today, Classes, true, true,
            new Dictionary<string, NotificationSourceState> { ["changes"] = NotificationSourceState.Unavailable, ["exam"] = NotificationSourceState.Unavailable });
        Assert.Equal(reopened.Pending!.Keys.Order(), partial.Pending!.Keys.Order());
        foreach (var pair in reopened.Pending)
        {
            var retained = partial.Pending[pair.Key];
            Assert.Equal(pair.Value.Fingerprint, retained.Fingerprint);
            Assert.Equal(pair.Value.Count, retained.Count);
            Assert.Equal((pair.Value.ChangeTargets ?? []).ToArray(), (retained.ChangeTargets ?? []).ToArray());
        }
        Assert.Equal(reopened.Changes, partial.Changes);
        var ready = NotificationDiff.Reconcile(partial, current, new Dictionary<string, string> { ["exam"] = "new" }, Today, Classes, true, true);
        Assert.Equal(2, ready.Pending!.Count);
        var removed = NotificationDiff.Reconcile(ready, null, new Dictionary<string, string>(), Today, Classes, true, true,
            new Dictionary<string, NotificationSourceState> { ["changes"] = NotificationSourceState.Absent, ["exam"] = NotificationSourceState.Absent });
        Assert.Empty(removed.Pending!); Assert.Null(removed.Changes);
        var disabled = NotificationDiff.Reconcile(partial, null, new Dictionary<string, string>(), Today, Classes, false, false);
        Assert.Empty(disabled.Pending!);
    }


    private static readonly DateOnly RowDay = new(2026, 4, 6);
    private static ScheduleChange Row(string cls, string period = "1", string after = "架空科目B", params string[] targets) =>
        new(RowDay.Iso(), cls, period, "架空科目A", after, "", "", "変更", "架空原文", "架空正規化", "変更") { SourceRow = 2, ExplicitTargets = targets.Length > 1 ? targets : null };
    private static readonly IReadOnlySet<string> RowClasses = new HashSet<string> { "2_CN", "2_ES", "2_IT" };
    private static NotificationBaseline Compare(NotificationBaseline previous, ScheduleChange[] rows, ChangeRevisionSource? source = null, params ChangeUnresolvedTargets[] unresolved) =>
        NotificationDiff.Reconcile(previous, NotificationDiff.Fingerprints(rows), new Dictionary<string, string>(), RowDay, RowClasses, true, true,
            unresolved: unresolved.Length == 0 ? null : new PendingChangeCoverage(unresolved), source: source);

    [Fact]
    public void OneWorkbookRowForSeveralClassesCountsAsOneChange()
    {
        var shared = RowClasses.Select(cls => Row(cls, targets: ["2_CN", "2_ES", "2_IT"])).ToArray();
        Assert.Equal(1, Compare(new([]), shared).Pending!["changes"].Count);
        Assert.Equal(3, Compare(new([]), RowClasses.Select(cls => Row(cls)).ToArray()).Pending!["changes"].Count);
        // A class added to the row announces that class only.
        var added = NotificationDiff.Fingerprints([Row("2_CN", targets: ["2_CN", "2_ES"]), Row("2_ES", targets: ["2_CN", "2_ES"])]);
        Assert.Equal(1, NotificationDiff.ChangeCount(NotificationDiff.Fingerprints([Row("2_CN")]), added, RowDay, RowClasses));
    }
    [Fact]
    public void UnconfirmedPlacesAndRowsKeptFromAnEarlierFileDoNotNotify()
    {
        var before = Compare(new([]), [Row("2_CN")]) with { Pending = null };
        var pending = new ChangeUnresolvedTargets(3, RowDay.Iso(), "1", new(2026, ["2"], PendingScopeReason.UndefinedGrade), [], 1, "架空原文", "架空原文");
        var held = Compare(before, [Row("2_CN") with { RetainedFrom = new("old", "old.xlsx", 9, 2026, DateTimeOffset.UnixEpoch, null) }], null, pending);
        Assert.Empty(held.Pending!); Assert.Equal(before.Changes, held.Changes);
        // Once the classes are confirmed the comparison continues from the last confirmed rows.
        Assert.Empty(Compare(held, [Row("2_CN")]).Pending!);
        Assert.Equal(1, Compare(held, []).Pending!["changes"].Count);
    }
    [Fact]
    public void AnAppUpdateThatReadsTheSameFileDifferentlyDoesNotNotify()
    {
        var before = Compare(new([]), [Row("2_CN")], new("file", 8)) with { Pending = null };
        var updated = Compare(before, [Row("2_CN", after: "架空科目C")], new("file", 9));
        Assert.Empty(updated.Pending!); Assert.Equal(new("file", 9), updated.Source);
        Assert.Equal(1, Compare(updated, [Row("2_CN", after: "架空科目D")], new("next", 9)).Pending!["changes"].Count);
    }

    [Fact]
    public void SameSlotWithdrawalsKeepTheirTargetsAndRetryTagInEitherOrder()
    {
        var rows = NotificationDiff.Fingerprints([Change("架空甲"), Change("架空乙")]);
        NotificationBaseline Removed(IReadOnlyList<ChangeFingerprint> before) =>
            NotificationDiff.Reconcile(new(Changes: before), [], NoSpecials, Today, Classes, true, false);
        var first = Removed(rows);
        var notice = first.Pending!["changes"];
        var second = Removed(rows.Reverse().ToArray()).Pending!["changes"];
        Assert.Equal(1, notice.Count);
        Assert.Equal(notice.ChangeTargets!.ToArray(), second.ChangeTargets!.ToArray());
        Assert.Equal(notice.Revision, second.Revision);
        var retry = NotificationDiff.Reconcile(first, [], NoSpecials, Today, Classes, true, false);
        Assert.Equal(notice.Fingerprint, retry.Pending!["changes"].Fingerprint);
    }
}
