using Takupoke.Core;
using Takupoke.Infrastructure.Notifications;
using Takupoke.Infrastructure.Storage;
using Takupoke.Win.Platform;
using Xunit;

namespace Takupoke.Integration.Tests;

public sealed partial class AppLifecycleTests
{
    [Theory]
    [InlineData(MaterialKind.Exam, "exam")]
    [InlineData(MaterialKind.ExamReturn, "examReturn")]
    public async Task SpecialNoticeSkipsHiddenWeeks(MaterialKind kind, string key)
    {
        await using var f = new CountdownFixture(); await f.SeedClassExam(kind: kind, earlierInternational: true); await f.Start();
        var notice = ScheduleNotice.Create(key, new('d', 64), null);
        f.Model.OpenNotice(notice); Assert.Equal(new DateOnly(2032, 4, 19), f.Model.WeekStart);
        await f.Model.SavePreferencesAsync(p => p with { International = true });
        f.Model.OpenNotice(notice); Assert.Equal(new DateOnly(2032, 4, 12), f.Model.WeekStart);
    }

    [Fact]
    public async Task ANoticeThatStartsTheAppOpensItsWeekOnceTheSavedDataIsLoaded()
    {
        await using var f = new CountdownFixture(); await f.SeedClassExam();
        var model = f.App.Create(network: new(f.Handler, disposeHandler: false), apiBaseUri: new("https://example.invalid/"), clock: f.Clock); f.Model = model;
        var opened = 0; model.NotificationActivated += () => opened++;
        WindowsNotifications.Latest!.Activate(ScheduleNotice.Create("exam", new('d', 64), null)); f.App.Dispatcher.Drain();
        Assert.Equal(1, opened); Assert.Equal(new DateOnly(2032, 4, 5), model.WeekStart); Assert.Null(model.NoticeMessage);
        await model.InitializeLocalAsync(); await f.Settle();
        Assert.Equal(new DateOnly(2032, 4, 19), model.WeekStart); Assert.Contains("現在保存している", model.NoticeMessage);
        // The request is used once: a later reload leaves the week the user chose.
        model.OpenWeek(new(2032, 4, 12)); Assert.Null(model.NoticeMessage); Assert.Null(model.NoticeDay);
        await model.RetryPreferencesAsync(); Assert.Equal(new DateOnly(2032, 4, 12), model.WeekStart);

        var digest = model.Materials[MaterialKind.Exam].Analysis!.SourceDigest;
        model.OpenNotice(ScheduleNotice.Create("exam", digest, null)); Assert.Equal(new DateOnly(2032, 4, 19), model.WeekStart); Assert.Null(model.NoticeMessage);
        Assert.Equal(model.WeekStart, model.NoticeDay?.Monday());
        model.OpenNotice(ScheduleNotice.Create("examReturn", digest, null)); Assert.Equal(new DateOnly(2032, 4, 5), model.WeekStart); Assert.Contains("確認できません", model.NoticeMessage);
        Assert.Null(model.NoticeDay);
        model.OpenNotice(null); Assert.Equal(new DateOnly(2032, 4, 5), model.WeekStart); Assert.Null(model.NoticeMessage);
        // Moving away before the data is ready ends the request.
        await model.SetLockedAsync(true); model.OpenNotice(ScheduleNotice.Create("exam", digest, null)); model.OpenWeek(new(2032, 4, 12));
        await model.SetLockedAsync(false); f.App.Dispatcher.Drain(); await Observe(model, () => !model.Busy && model.Data.Specials is { Count: > 0 });
        Assert.Equal(new DateOnly(2032, 4, 12), model.WeekStart);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemovingAnOptionalMaterialDeletesItsSavedDataAndNoticeButNotTheFile(bool damaged)
    {
        await using var fixture = new Fixture(); await fixture.SeedExam(accepted: true);
        var file = Path.Combine(fixture.Root, "fictional.pdf"); await File.WriteAllTextAsync(file, "fictional original");
        if (damaged) SavedDataRecoveryTests.Tamper(fixture.Root, "selection.Exam");
        var model = fixture.Create(); await model.InitializeAsync(); Assert.NotNull(model.Materials[MaterialKind.Exam].Analysis);
        await model.RemoveMaterialAsync(MaterialKind.Exam);
        Assert.Equal((null, null, null, null, false), model.Materials[MaterialKind.Exam] is var item ? (item.Source, item.Analysis, item.ParseAttempt, item.AcquisitionAttempt, item.Damaged) : default);
        Assert.Empty(model.Data.Specials!); Assert.Empty(WindowsNotifications.Delivered); Assert.Contains("解除", model.Status);
        Assert.Equal("fictional original", await File.ReadAllTextAsync(file));
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = Path.Combine(fixture.Root, "school", "school.sqlite"), Pooling = false }.ToString()))
        {
            db.Open(); using var command = db.CreateCommand();
            command.CommandText = "SELECT (SELECT COUNT(*) FROM original) + (SELECT COUNT(*) FROM entry WHERE key LIKE '%.Exam%')"; Assert.Equal(0L, command.ExecuteScalar());
        }
        await model.RefreshAsync(); Assert.Null(model.Materials[MaterialKind.Exam].Source);
        await fixture.Close(model); var reopened = fixture.Create(); await reopened.InitializeAsync();
        Assert.Null(reopened.Materials[MaterialKind.Exam].Source); Assert.Null((await Baseline(fixture)).SpecialDigests!.GetValueOrDefault("exam"));
    }
    private static async Task<NotificationBaseline> Baseline(Fixture fixture)
    {
        await using var store = new SchoolDataStore(fixture.Root, fixture.Protector);
        return (await store.ReadAsync<NotificationBaseline>(await store.BeginAsync(), "notifications"))!;
    }
    [Fact]
    public async Task APastSchoolYearIsCheckedOnlyOnRequest()
    {
        await using var f = new CountdownFixture(); await f.App.Preferences(); await f.Start(); await f.Fetch();
        Assert.True(f.Model.ChecksEventsAutomatically(2032)); Assert.True(f.Model.ChecksEventsAutomatically(2033)); Assert.False(f.Model.ChecksEventsAutomatically(2031));
        f.Clock.Now = DateTimeOffset.Parse("2033-04-01T08:00:00+09:00"); await f.Start();
        Assert.Contains(2032, f.Model.SavedEventYears);
        var (events, status) = (f.Handler.EventCalls, f.Handler.MetadataCalls);
        f.Model.SetEventSourceChecksActive(false); f.Model.SetEventSourceChecksActive(true); await f.Model.CheckEventSourceAsync(2032);
        Assert.False(await f.Model.CheckSavedEventsAsync());
        Assert.Equal((events, status), (f.Handler.EventCalls, f.Handler.MetadataCalls));
        await f.Model.FetchEventsAsync(2032); await f.Model.CheckEventSourceAsync(2032, force: true);
        Assert.Equal(events + 1, f.Handler.EventCalls); Assert.True(f.Handler.MetadataCalls > status);
    }
}
