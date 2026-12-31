using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Materials;
using Takupoke.Infrastructure.Notifications;
using Takupoke.Infrastructure.Storage;
using Takupoke.Win;
using Takupoke.Win.Platform;
using Takupoke.Win.ViewModels;
using Xunit;

namespace Takupoke.Integration.Tests;

public sealed partial class AppLifecycleTests
{
    /// <summary>A restartable app with a fixed clock, a fictional event server and a Windows schedule that survives restarts.</summary>
    private sealed class CountdownFixture : IAsyncDisposable
    {
        public readonly Fixture App = new();
        public readonly HomeClockProvider Clock = new();
        public readonly EventStatusHandler Handler;
        public AppViewModel Model = null!;
        public CountdownFixture()
        {
            WindowsCountdownScheduler.Reset();
            Handler = new() { MetadataClock = Clock, Identified = Exam("2032-04-20", "2032-04-22") };
        }
        public static IdentifiedEvent[] Exam(string start, string end) => [new("notice-1", "試験発表", "行事メモ", [new("2032-04-10", "2032-04-10")]),
            new("exam-1", "架空前期中間試験", "テスト", [new(start, end)])];
        public async Task Start()
        {
            if (Model is not null) await App.Close(Model);
            // The app disposes its HTTP client when it closes.
            Model = App.Create(network: new(Handler, disposeHandler: false), apiBaseUri: new("https://example.invalid/"), clock: Clock);
            await Model.InitializeLocalAsync(); await Settle();
        }
        public async Task Fetch() { await Model.FetchEventsAsync(2032); await Model.CheckEventSourceAsync(2032); await Settle(); }
        public async Task Settle()
        {
            // An automatic edit that follows published dates starts another round.
            for (var round = 0; round < 3; round++) { await Task.Delay(20); await Model.CountdownSettled; }
        }
        public string[] Fires(bool? isPrivate = null) => WindowsCountdownScheduler.Reserved.Values.Where(n => isPrivate is null || n.IsPrivate == isPrivate)
            .Select(n => n.FireAt.ToOffset(TimeSpan.FromHours(9)).ToString("yyyy-MM-dd HH:mm")).Order().ToArray();
        public async Task SeedClassExam(string subject = "架空科目A", MaterialKind kind = MaterialKind.Exam, bool earlierInternational = false)
        {
            await App.Preferences();
            await using var store = new SchoolDataStore(App.Root, App.Protector, Clock);
            var lease = await store.BeginAsync(); var bytes = System.Text.Encoding.UTF8.GetBytes("%PDF-fictional-" + subject); var digest = NotificationDiff.Digest(bytes);
            var source = new SourceRecord(Guid.NewGuid().ToString("N"), kind, Path.Combine(App.Root, "fictional.pdf"), "fictional-identity", "fictional.pdf", digest, bytes.Length, Clock.Now, Clock.Now, Clock.Now);
            await store.SaveOriginalAsync(lease, source, bytes);
            var times = new Dictionary<int, TimeRange> { [1] = new("09:00", "09:45") };
            var dates = earlierInternational ? new[] { "2032-04-14", "2032-04-21" } : ["2032-04-21"];
            var lessons = dates.Select(date => new SpecialLesson(date, "3_IT", 1, 1, 1, times[1], [date == dates[^1] ? subject : "留架空科目B"], 1)).ToArray();
            string[] classes = ["3_IT"];
            if (kind == MaterialKind.ExamReturn)
            {
                classes = ["1_1", "1_2", "1_3", "2_CN", "2_ES", "2_IT", "3_CN", "3_ES", "3_IT", "4_CN", "4_ES", "4_IT", "5_CN", "5_ES", "5_IT", "AI_1", "AI_2"];
                dates = [.. dates, "2032-04-22", "2032-04-23", "2032-04-26"];
            }
            await store.SaveAnalysisAsync(lease, new(source.Id, kind, MaterialCoordinator.ParserVersion(kind), digest, source.OriginalName, Clock.Now, 2032,
                Special: new(kind, 2032, dates, classes, times, lessons, kind == MaterialKind.ExamReturn ? dates[0] : null, [new(1, classes, dates)])));
        }
        public async ValueTask DisposeAsync() { await App.DisposeAsync(); Handler.Dispose(); WindowsCountdownScheduler.Reset(); }
    }
    private static readonly CountdownPreferences Noticed = new() { Notifications = true };
    private static CountdownRegistration Personal(string start = "2032-04-20") => new(Guid.NewGuid(), CountdownDates.Single("架空予定", DateOnly.Parse(start)), Noticed);

    [Fact]
    public async Task PersonalCountdownSurvivesRestartAndItsNoticesFollowEditsAndDeletion()
    {
        await using var f = new CountdownFixture(); await f.App.Preferences(); await f.Start();
        var item = Personal(); Assert.True(await f.Model.SaveCountdownAsync(item)); await f.Settle();
        Assert.Equal(["2032-04-13 20:00", "2032-04-19 20:00"], f.Fires());
        Assert.Equal("2件予約済み", Assert.Single(f.Model.CountdownNoticeStatuses).Value);
        var reserved = WindowsCountdownScheduler.Reserved.Keys.ToHashSet();

        await f.Start(); Assert.Equal(item, Assert.Single(f.Model.Countdown.Registrations)); Assert.Equal(reserved, WindowsCountdownScheduler.Reserved.Keys.ToHashSet());
        Assert.True(await f.Model.SaveCountdownAsync(item with { Dates = CountdownDates.Single("架空予定", new(2032, 4, 21)) })); await f.Settle();
        Assert.Equal(["2032-04-14 20:00", "2032-04-20 20:00"], f.Fires());

        // The first notice was shown while the app kept running: the count follows, and the shown notice stays until the item is gone.
        var first = WindowsCountdownScheduler.Reserved.MinBy(pair => pair.Value.FireAt);
        f.Clock.Now = first.Value.FireAt.AddSeconds(1); WindowsCountdownScheduler.Reserved.Remove(first.Key); WindowsCountdownScheduler.History.Add(first.Key);
        f.App.Dispatcher.Timers[^1].Fire(); await f.Settle();
        Assert.Equal("1件予約済み", Assert.Single(f.Model.CountdownNoticeStatuses).Value); Assert.Single(WindowsCountdownScheduler.History);
        Assert.True(await f.Model.DeleteCountdownAsync(item.Id)); await f.Settle();
        Assert.Empty(WindowsCountdownScheduler.Reserved); Assert.Empty(WindowsCountdownScheduler.History); Assert.Empty(f.Model.CountdownNoticeStatuses);
        await f.Start(); Assert.False(f.Model.Countdown.IsConfigured);
    }

    [Fact]
    public async Task RefusedOrFailedWindowsNoticesAreReportedAndRetriedWithoutLosingSettings()
    {
        await using var f = new CountdownFixture(); await f.App.Preferences(); WindowsCountdownScheduler.Allowed = false; await f.Start();
        Assert.True(await f.Model.SaveCountdownAsync(Personal())); await f.Settle();
        Assert.Equal("Windowsでこのアプリの通知が許可されていません。", Assert.Single(f.Model.CountdownNoticeStatuses).Value);
        WindowsCountdownScheduler.Allowed = true; WindowsCountdownScheduler.Fails = true; await f.Start();
        Assert.Equal("通知の予約状況を確認できません。", Assert.Single(f.Model.CountdownNoticeStatuses).Value);
        WindowsCountdownScheduler.Fails = false; await f.Start(); Assert.Equal(2, f.Fires().Length);
    }

    [Fact]
    public async Task UnreadableWindowsSettingKeepsBothScheduledAndDeliveredUntilRetry()
    {
        await using var f = new CountdownFixture(); await f.App.Preferences(); await f.Start();
        var item = Personal();
        Assert.True(await f.Model.SaveCountdownAsync(item)); await f.Settle();
        var earlier = WindowsCountdownScheduler.Reserved.Keys.First();
        WindowsCountdownScheduler.History.Add(earlier);
        WindowsCountdownScheduler.SettingFailed = true;
        Assert.True(await f.Model.DeleteCountdownAsync(item.Id)); await f.Settle();
        Assert.Equal(2, f.Fires().Length); Assert.Contains(earlier, WindowsCountdownScheduler.History);
        WindowsCountdownScheduler.SettingFailed = false; await f.Start();
        Assert.Empty(f.Fires()); Assert.Empty(WindowsCountdownScheduler.History);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingDatesOnlyKeepActiveRemindersForTheSameExamSelection(bool selectedClass)
    {
        await using var f = new CountdownFixture();
        var reservations = new CountdownReservations(new WindowsCountdownScheduler(false), f.Clock);
        var card = new CountdownCard(CountdownAutomatic.Identity, "架空試験", Personal().Dates, Noticed,
            CountdownAvailability.Available, Expiry: selectedClass ? f.Clock.Now.AddMonths(3) : null, ClassScope: selectedClass ? "a" : null);
        reservations.Reconcile([card]); Assert.Equal(2, f.Fires().Length);
        var unknown = card with { Dates = null, Availability = selectedClass ? CountdownAvailability.AnalysisFailed : CountdownAvailability.MissingYear,
            Preferences = Noticed with { Reminders = [Noticed.Reminders[0]] } };
        Assert.Equal("前に予約した通知を残しています。", Assert.Single(reservations.Reconcile([unknown])).Value);
        Assert.Single(f.Fires());
        reservations.Reconcile([unknown with { ClassScope = "b" }]); Assert.Empty(f.Fires());
        reservations.Reconcile([card]); Assert.Equal(2, f.Fires().Length);
        var legacy = new CountdownReservation("legacy", selectedClass, !selectedClass);
        WindowsCountdownScheduler.History.Add(legacy);
        WindowsCountdownScheduler.History.Add(new("deleted", false));
        reservations.Reconcile([unknown with { Preferences = Noticed }]);
        Assert.Equal(legacy, Assert.Single(WindowsCountdownScheduler.History));
        reservations.Reconcile([unknown with { Availability = CountdownAvailability.NoExam }]); Assert.Empty(f.Fires());
        Assert.Empty(WindowsCountdownScheduler.History);
    }

    [Fact]
    public async Task SchoolEventNoticesSurviveAnExpiredMatchAndFollowPublishedDates()
    {
        await using var f = new CountdownFixture(); await f.App.Preferences(); await f.Start(); await f.Fetch();
        var exam = f.Model.CountdownEvents.Single(e => e.Tag == "テスト");
        Assert.True(await f.Model.SaveCountdownAsync(new(Guid.NewGuid(), exam.Dates, Noticed, exam.Reference))); await f.Settle();
        Assert.Equal(["2032-04-13 20:00", "2032-04-19 20:00"], f.Fires());
        // The saved match is still valid right after a restart, before anything is checked again.
        var calls = f.Handler.MetadataCalls; f.Handler.MetadataFails = true; await f.Start();
        Assert.Equal(calls, f.Handler.MetadataCalls); Assert.Equal(2, f.Fires().Length);
        f.Clock.Now = f.Clock.Now.AddHours(24); f.App.Dispatcher.Timers[^1].Fire(); await f.Settle();
        Assert.Equal(["2032-04-13 20:00", "2032-04-19 20:00"], f.Fires()); Assert.Equal("2件予約済み", Assert.Single(f.Model.CountdownNoticeStatuses).Value);

        f.Handler.MetadataFails = false; f.Handler.Identified = CountdownFixture.Exam("2032-04-22", "2032-04-24"); await f.Fetch();
        Assert.Equal(new DateOnly(2032, 4, 22), Assert.Single(f.Model.Countdown.Registrations).Dates.Start);
        Assert.Equal(["2032-04-15 20:00", "2032-04-21 20:00"], f.Fires());
        f.Handler.Identified = [new("other", "架空行事", "行事", [new("2032-04-30", "2032-04-30")])]; await f.Fetch();
        Assert.Equal(CountdownAvailability.MissingEvent, Assert.Single(f.Model.CountdownResult.Cards).Availability); Assert.Empty(f.Fires());
    }

    [Fact]
    public async Task ClassExamStaysReservedWhileLockedAndIsWithdrawnWithTheSchoolData()
    {
        await using var f = new CountdownFixture(); await f.SeedClassExam(); await f.Start(); await f.Fetch();
        Assert.True(await f.Model.SaveCountdownAsync(Personal("2032-12-01")));
        Assert.True(await f.Model.SaveCountdownAutomaticAsync(new() { Enabled = true, Mode = CountdownExamMode.SelectedClass, Preferences = Noticed with { ShowsProgress = true } })); await f.Settle();
        Assert.Equal(["2032-04-14 20:00", "2032-04-20 20:00"], f.Fires(isPrivate: true)); Assert.Equal(2, f.Fires(isPrivate: false).Length);
        Assert.All(WindowsCountdownScheduler.Reserved.Values, notice => Assert.DoesNotContain("架空科目A", notice.Title));
        var file = await File.ReadAllTextAsync(Path.Combine(f.App.Root, "countdown.json"));
        Assert.DoesNotContain("架空科目A", file); Assert.DoesNotContain("3_IT", file);

        await f.Model.SetLockedAsync(true); await f.Settle();
        Assert.Equal(CountdownAvailability.Loading, f.Model.CountdownResult.Cards.Single(c => c.IsAutomatic).Availability); Assert.Equal(2, f.Fires(isPrivate: true).Length);

        // The accepted timetable changed, so the reservation made from the old one is replaced.
        var old = WindowsCountdownScheduler.Reserved.Keys.Where(k => k.IsPrivate).ToHashSet(); await f.App.Close(f.Model); f.Model = null!;
        await f.SeedClassExam("架空科目B"); await f.Start();
        Assert.Equal(2, f.Fires(isPrivate: true).Length); Assert.DoesNotContain(WindowsCountdownScheduler.Reserved.Keys, old.Contains);
        Assert.Contains("架空科目B", Assert.Single(f.Model.CountdownResult.Cards.Single(c => c.IsAutomatic).ClassSubjects!));

        // Half a year later the school data has expired; the user's own item remains.
        await f.App.Close(f.Model); f.Model = null!; f.Clock.Now = DateTimeOffset.Parse("2032-10-01T00:00:00+09:00"); await f.Start();
        Assert.Empty(f.Fires(isPrivate: true)); Assert.Equal(2, f.Fires(isPrivate: false).Length);
        Assert.Equal(CountdownAvailability.NoDocument, f.Model.CountdownResult.Cards.Single(c => c.IsAutomatic).Availability);
    }

    [Fact]
    public async Task ProgressOriginBelongsToOneExamAndClassOriginsStayInTheEncryptedStore()
    {
        await using var f = new CountdownFixture(); await f.SeedClassExam(); await f.Start(); await f.Fetch();
        var school = new CountdownAutomatic { Enabled = true, Preferences = new() { ShowsProgress = true } };
        var shown = f.Model.PreviewCountdownAutomatic(school)!.ExamProgress!;
        Assert.Equal((CountdownOriginState.Announcement, new DateOnly(2032, 4, 10)), (shown.Origin.State, shown.Origin.Date));
        Assert.False(await f.Model.SaveCountdownAutomaticAsync(school, new(shown.Key, shown.Goal))); Assert.Contains("目標日より前", f.Model.CountdownMessage);
        Assert.False(f.Model.Countdown.Automatic.Enabled);
        Assert.True(await f.Model.SaveCountdownAutomaticAsync(school, new(shown.Key, new(2032, 4, 6)))); Assert.Null(f.Model.CountdownMessage);
        var library = await File.ReadAllTextAsync(Path.Combine(f.App.Root, "countdown.json")); Assert.Contains("2032-04-06", library);

        var classes = school with { Mode = CountdownExamMode.SelectedClass };
        Assert.False(await f.Model.SaveCountdownAutomaticAsync(classes, new(shown.Key, new(2032, 4, 7)))); Assert.Contains("対象の試験が変わりました", f.Model.CountdownMessage);
        var key = f.Model.PreviewCountdownAutomatic(classes)!.ExamProgress!.Key; Assert.True(key.IsPrivate);
        Assert.True(await f.Model.SaveCountdownAutomaticAsync(classes, new(key, new(2032, 4, 3)))); await f.Start();
        Assert.Equal(CountdownOrigin.Custom(new(2032, 4, 3)), Assert.Single(f.Model.CountdownResult.Cards).ExamProgress!.Origin);
        Assert.DoesNotContain("2032-04-03", await File.ReadAllTextAsync(Path.Combine(f.App.Root, "countdown.json")));
        // The other mode still has its own origin, and each can return to the announcement.
        Assert.Equal(CountdownOrigin.Custom(new(2032, 4, 6)), f.Model.PreviewCountdownAutomatic(school)!.ExamProgress!.Origin);
        Assert.True(await f.Model.SaveCountdownAutomaticAsync(classes, new(key, null)));
        Assert.Equal(CountdownOriginState.Announcement, Assert.Single(f.Model.CountdownResult.Cards).ExamProgress!.Origin.State);
    }

    [Fact]
    public async Task UnreadableSettingsKeepTheOriginalAndNoticesUntilTheUserDecides()
    {
        await using var f = new CountdownFixture(); await f.App.Preferences(); await f.Start();
        Assert.True(await f.Model.SaveCountdownAsync(Personal())); await f.Settle(); await f.App.Close(f.Model); f.Model = null!;
        var file = Path.Combine(f.App.Root, "countdown.json"); var original = await File.ReadAllTextAsync(file);
        await File.WriteAllTextAsync(file, "{\"version\":2,\"future\":true}"); await f.Start();
        Assert.Equal(CountdownStorageState.Unavailable, f.Model.CountdownStorage); Assert.Equal(2, f.Fires().Length);
        await f.Model.ResetCorruptCountdownAsync(); Assert.Contains("future", await File.ReadAllTextAsync(file));
        Assert.False(await f.Model.SaveCountdownAsync(Personal()));

        await File.WriteAllTextAsync(file, original); await f.Model.RetryCountdownAsync(); await f.Settle();
        Assert.Equal(CountdownStorageState.Ready, f.Model.CountdownStorage); Assert.Single(f.Model.CountdownResult.Cards); Assert.Null(f.Model.CountdownMessage);

        await File.WriteAllTextAsync(file, "{broken"); await f.Start(); Assert.Equal(CountdownStorageState.Corrupt, f.Model.CountdownStorage);
        await f.Model.StopCountdownNoticesAsync(); Assert.Empty(f.Fires()); Assert.Equal("{broken", await File.ReadAllTextAsync(file));
        await f.Model.ResetCorruptCountdownAsync(); Assert.Equal(CountdownStorageState.Ready, f.Model.CountdownStorage);
        Assert.Equal("{broken", await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(f.App.Root, "countdown-recovery-*.json"))));
        Assert.True(await f.Model.SaveCountdownAsync(Personal()));
    }

    [Fact]
    public async Task NoticeLinksOpenTheirItemAndNeverReachAuthentication()
    {
        await using var f = new CountdownFixture(); await f.App.Preferences(); await f.Start();
        (Guid Id, string Target) opened = default; f.Model.CountdownActivated += (id, target) => opened = (id, target);
        var item = Personal(); Assert.True(await f.Model.SaveCountdownAsync(item)); await f.Settle();
        var card = Assert.Single(f.Model.CountdownResult.NotificationCards);
        Program.ProtocolCallback!(CountdownLink.For(card.Id, card.TargetKey)); f.App.Dispatcher.Drain();
        Assert.Equal(item.Id, opened.Id); Assert.True(card.Opens(opened.Id, opened.Target));
    }

    [Fact]
    public async Task ReplacedExamWithUnreadableDatesWarnsOnceAndKeepsEarlierDates()
    {
        await using var f = new CountdownFixture(); await f.SeedClassExam(); await f.Start();
        Assert.True(await f.Model.SaveCountdownAutomaticAsync(new() { Enabled = true, Mode = CountdownExamMode.SelectedClass, Preferences = Noticed }));
        await f.Settle();
        var earlier = f.Fires(true);
        var before = f.Model.Materials[MaterialKind.Exam].Source!;
        await f.App.Close(f.Model); f.Model = null!;
        var bytes = "%PDF-fictional-replaced"u8.ToArray();
        var next = before with { Id = Guid.NewGuid().ToString("N"), Digest = NotificationDiff.Digest(bytes), ByteCount = bytes.Length };
        await using (var store = new SchoolDataStore(f.App.Root, f.App.Protector, f.Clock))
            await store.SaveFailureAsync(await store.BeginAsync(), next, bytes, new(f.Clock.Now, "P04", true, next.Digest, 2032,
                ParserVersion: MaterialCoordinator.ParserVersion(MaterialKind.Exam)), default);
        await f.Start();
        Assert.Equal(2, earlier.Length); Assert.Equal(earlier, f.Fires(true));
        Assert.All(WindowsCountdownScheduler.Reserved.Values, n => Assert.Equal(CountdownCaveat.DateMayHaveChanged, n.Caveat));
        Assert.Equal("unreadable.exam", Assert.Single(WindowsNotifications.Delivered).Kind);
        WindowsNotifications.Delivered.Clear();
        await f.Start(); Assert.Empty(WindowsNotifications.Delivered); Assert.Equal(earlier, f.Fires(true));
    }

    [Fact]
    public async Task ParserUpgradeKeepsReservationsAndUsesThePreviousResultAfterFailure()
    {
        await using var f = new CountdownFixture(); await f.SeedClassExam(); await f.Start();
        Assert.True(await f.Model.SaveCountdownAutomaticAsync(new() { Enabled = true, Mode = CountdownExamMode.SelectedClass, Preferences = Noticed }));
        await f.Settle();
        var reservations = f.Fires(true); Assert.NotEmpty(reservations);
        var saved = f.Model.Materials[MaterialKind.Exam].Analysis!;
        await f.App.Close(f.Model); f.Model = null!;
        await using (var store = new SchoolDataStore(f.App.Root, f.App.Protector, f.Clock))
            await store.SaveAnalysisAsync(await store.BeginAsync(), saved with { ParserVersion = 1 });
        await f.Start();
        Assert.Equal(reservations, f.Fires(true));
        Assert.Equal(CountdownAvailability.Loading, Assert.Single(f.Model.CountdownResult.Cards).Availability);
        await f.Model.RefreshAsync(); await f.Settle();
        var attempt = f.Model.Materials[MaterialKind.Exam].ParseAttempt!;
        Assert.Equal(MaterialCoordinator.ParserVersion(MaterialKind.Exam), attempt.ParserVersion);
        Assert.NotNull(attempt.Failure); Assert.Equal(reservations, f.Fires(true));
        Assert.Equal(CountdownAvailability.PreviousResult, Assert.Single(f.Model.CountdownResult.Cards).Availability);
        Assert.All(WindowsCountdownScheduler.Reserved.Values, notice => Assert.Null(notice.Caveat));
        await f.Start(); await f.Model.RefreshAsync();
        Assert.Equal(attempt, f.Model.Materials[MaterialKind.Exam].ParseAttempt);
    }

    [Fact]
    public async Task StaleEditorsCannotRestoreDeletedItemsOrOverwriteNewSettings()
    {
        await using var f = new CountdownFixture(); await f.App.Preferences(); await f.Start();
        var item = Personal(); Assert.True(await f.Model.SaveCountdownAsync(item));
        var opened = f.Model.Countdown;
        Assert.True(await f.Model.DeleteCountdownAsync(item.Id, opened));
        Assert.False(await f.Model.SaveCountdownAsync(item, opened));
        Assert.True(await f.Model.SaveCountdownAutomaticAsync(new() { Enabled = true }, opened: opened));
        Assert.False(await f.Model.SaveCountdownAutomaticAsync(new(), opened: opened));
        await f.Start();
        Assert.Empty(f.Model.Countdown.Registrations); Assert.True(f.Model.Countdown.Automatic.Enabled);
    }

    [Fact]
    public async Task FailedSettingsCommitLeavesTheOldPrivateOriginAcrossRestart()
    {
        await using var f = new CountdownFixture(); await f.SeedClassExam(); await f.Start();
        var classes = new CountdownAutomatic { Enabled = true, Mode = CountdownExamMode.SelectedClass };
        var key = f.Model.PreviewCountdownAutomatic(classes)!.ExamProgress!.Key;
        Assert.True(await f.Model.SaveCountdownAutomaticAsync(classes, new(key, new(2032, 4, 3))));
        var settings = Path.Combine(f.App.Root, "countdown.json");
        File.Move(settings, settings + ".held"); Directory.CreateDirectory(settings);
        try { Assert.False(await f.Model.SaveCountdownAutomaticAsync(classes, new(key, new(2032, 4, 4)))); }
        finally { Directory.Delete(settings); File.Move(settings + ".held", settings); }
        await using (var store = new SchoolDataStore(f.App.Root, f.App.Protector, f.Clock))
        {
            var staged = await store.ReadAsync<CountdownClassOrigins>(await store.BeginAsync(), CountdownClassOrigins.Key);
            Assert.NotNull(staged!.Pending); Assert.NotEqual(f.Model.Countdown.OriginRevision, staged.Revision);
        }
        await f.Start();
        Assert.Equal(new DateOnly(2032, 4, 3), f.Model.PreviewCountdownAutomatic(classes)!.ExamProgress!.Origin.Date);

        Assert.True(await f.Model.SaveCountdownAutomaticAsync(classes, new(key, new(2032, 4, 2))));
        File.Move(settings, settings + ".held"); Directory.CreateDirectory(settings);
        try { await f.Start(); Assert.Equal(CountdownStorageState.Unavailable, f.Model.CountdownStorage); }
        finally { Directory.Delete(settings); File.Move(settings + ".held", settings); }
        await f.Model.RetryCountdownAsync();
        Assert.Equal(new DateOnly(2032, 4, 2), f.Model.PreviewCountdownAutomatic(classes)!.ExamProgress!.Origin.Date);
    }
}
