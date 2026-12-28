using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Materials;
using Takupoke.Infrastructure.Storage;
using Takupoke.Win.Platform;
using Xunit;

namespace Takupoke.Integration.Tests;

public sealed partial class AppLifecycleTests
{
    [Fact]
    public async Task EventsAndCountdownsWorkWhileTheSchoolDataIsDamagedAndRecoveryNeedsARequest()
    {
        await using var f = new CountdownFixture(); await f.SeedClassExam(); await f.Start(); await f.Fetch();
        Assert.NotNull(f.Model.Data.Specials); await f.App.Close(f.Model); f.Model = null!;
        var database = Path.Combine(f.App.Root, "school", "school.sqlite"); await File.WriteAllTextAsync(database, "fictional damaged database");
        await f.Start();
        Assert.True(f.Model.StorageRecoveryNeeded); Assert.False(f.Model.RetentionRecoveryNeeded); Assert.Contains("復旧", f.Model.Status);
        Assert.Equal("保存データを利用できません", f.Model.StorageStatus.Title); Assert.Equal(StatusTone.Unavailable, f.Model.FileSummary.Tone);
        Assert.Empty(f.Model.Materials); Assert.Equal([2032], f.Model.SavedEventYears); Assert.NotEmpty(f.Model.Data.Events!);
        Assert.NotEqual("保存データを確認中", f.Model.EventsStatus(2032).Title); Assert.False(f.Model.CountdownLoading);
        Assert.True(await f.Model.SaveCountdownAsync(Personal())); await f.Settle(); Assert.NotEmpty(f.Fires(isPrivate: false));
        var calls = f.Handler.EventCalls; await f.Model.FetchEventsAsync(2032); Assert.Equal(calls + 1, f.Handler.EventCalls);
        Assert.Equal("fictional damaged database", await File.ReadAllTextAsync(database));

        await f.Model.RecoverStorageAsync(); f.App.Dispatcher.Drain(); await Observe(f.Model, () => !f.Model.Busy && f.Model.Materials.Count == 4);
        Assert.False(f.Model.StorageRecoveryNeeded); Assert.All(f.Model.Materials.Values, item => Assert.Null(item.Source));
        Assert.Equal("保存先を利用可能", f.Model.StorageStatus.Title); Assert.Equal(["3_IT"], f.Model.Preferences.SelectedClasses); Assert.Single(f.Model.Countdown.Registrations);
        var kept = Assert.Single(Directory.GetDirectories(Path.Combine(f.App.Root, "school-quarantine")));
        Assert.Equal("fictional damaged database", await File.ReadAllTextAsync(Path.Combine(kept, "school.sqlite")));
    }
    [Fact]
    public async Task OneDamagedEntryLeavesTheOtherMaterialsAndDataUsable()
    {
        await using var fixture = new Fixture(); await fixture.SeedExam(accepted: true);
        await using (var store = new SchoolDataStore(fixture.Root, fixture.Protector))
        {
            var lease = await store.BeginAsync();
            foreach (var key in new[] { "selection.Changes", "api.links", "attempt.Exam" }) await store.WriteAsync(lease, key, "fictional");
        }
        foreach (var key in new[] { "selection.Changes", "api.links", "attempt.Exam" }) SavedDataRecoveryTests.Tamper(fixture.Root, key);
        var model = fixture.Create(); await model.InitializeAsync();
        Assert.False(model.StorageRecoveryNeeded); Assert.NotNull(model.Data.Specials); Assert.NotEmpty(model.HomeEngine.Blocks(model.Today, "3_IT"));
        Assert.True(model.HasCurrentAnalysis(MaterialKind.Exam));
        var changes = model.Materials[MaterialKind.Changes]; Assert.True(changes.Damaged); Assert.True(changes.NeedsAttention(MaterialKind.Changes));
        Assert.Equal("保存内容を読み込めません", changes.AnalysisStatus(MaterialKind.Changes)); Assert.Contains("選び直して", changes.Presentation(MaterialKind.Changes, 2032).Detail);
        Assert.Equal([DataSet.Campus], model.DamagedData);
        Assert.Equal("保存データを読み込めません", model.SharedStatus(DataSet.Campus).Title); Assert.Equal("未取得", model.SharedStatus(DataSet.Times).Title);

        var path = Path.Combine(fixture.Root, "fictional.xlsx"); await File.WriteAllBytesAsync(path, XlsxChangeReaderTests.Workbook());
        await model.SelectAsync(MaterialKind.Changes, path);
        Assert.False(model.Materials[MaterialKind.Changes].Damaged); Assert.Equal(path, model.Materials[MaterialKind.Changes].Source!.Path);
    }
    [Fact]
    public async Task FailedNotificationCheckAndCollectionDoNotHideLoadedData()
    {
        await using var fixture = new Fixture(); await fixture.SeedExam(accepted: false);
        var model = fixture.Create(); WindowsNotifications.Latest!.BeforeAllowed = _ => throw new InvalidOperationException("Fictional Windows failure.");
        var snapshots = 0; model.SnapshotChanged += () => { if (model.Data.Specials is { Count: > 0 }) snapshots++; };
        await model.InitializeAsync();
        Assert.True(snapshots > 0); Assert.Equal("", model.Status); Assert.Contains("通知の確認を完了できませんでした", model.NotificationStatus);
        WindowsNotifications.Latest.BeforeAllowed = null; await model.InitializeLocalAsync();
        Assert.Equal("架空のOS通知", model.NotificationStatus); Assert.Single(WindowsNotifications.Delivered);
    }
    [Fact]
    public async Task DamagedSettingsLeaveTheDataReadableAndAreResetOnlyOnRequest()
    {
        await using var fixture = new Fixture(); await fixture.SeedExam(accepted: false);
        var file = Path.Combine(fixture.Root, "preferences.json"); await File.WriteAllTextAsync(file, "{fictional damage");
        var model = fixture.Create(); await model.InitializeAsync(); await model.RefreshAsync();
        Assert.False(model.PreferencesReady); Assert.True(model.PreferencesDamaged); Assert.NotNull(model.PreferencesMessage); Assert.NotEmpty(model.Data.Specials!);
        Assert.False(await model.SavePreferencesWithResultAsync(p => p with { International = true }));
        Assert.Empty(WindowsNotifications.Delivered); Assert.Equal("{fictional damage", await File.ReadAllTextAsync(file));
        await using (var store = new SchoolDataStore(fixture.Root, fixture.Protector))
            Assert.Single((await store.ReadAsync<NotificationBaseline>(await store.BeginAsync(), "notifications"))!.Pending!);

        await model.ResetPreferencesAsync();
        Assert.True(model.PreferencesReady); Assert.Null(model.PreferencesMessage); Assert.Contains("初期化しました", model.Status); Assert.NotEmpty(model.Data.Specials!);
        Assert.True(await model.SavePreferencesWithResultAsync(p => p with { SelectedClasses = ["3_IT"] }));
        Assert.Equal("{fictional damage", await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(fixture.Root, "preferences-recovery-*.json"))));
    }
    [Fact]
    public async Task SettingsThatCannotBeReadNowAreNotOfferedForAReset()
    {
        await using var fixture = new Fixture(); await fixture.Preferences(); var file = Path.Combine(fixture.Root, "preferences.json"); var backup = file + ".moved";
        File.Move(file, backup); Directory.CreateDirectory(file);
        var model = fixture.Create(); await model.InitializeAsync();
        Assert.False(model.PreferencesReady); Assert.False(model.PreferencesDamaged); Assert.NotNull(model.PreferencesMessage);
        await model.ResetPreferencesAsync(); Assert.True(Directory.Exists(file));
        Directory.Delete(file); File.Move(backup, file); await model.RetryPreferencesAsync();
        Assert.True(model.PreferencesReady); Assert.Equal(["3_IT"], model.Preferences.SelectedClasses);
    }

    [Theory]
    [InlineData("selectedClasses", "null")]
    [InlineData("changeClasses", "null")]
    [InlineData("timetableAnalysisClasses", "[null]")]
    [InlineData("changeAnalysisClasses", "null")]
    [InlineData("favoriteIds", "[null]")]
    [InlineData("hiddenIds", "null")]
    [InlineData("linkColors", "null")]
    public async Task NullPreferencesReachRecoveryBeforeTheFirstScreen(string field, string value)
    {
        await using var fixture = new Fixture(); await fixture.SeedExam(accepted: true);
        var file = Path.Combine(fixture.Root, "preferences.json");
        var json = $$"""{"language":"en","{{field}}":{{value}}}""";
        await File.WriteAllTextAsync(file, json);
        Assert.Equal("system", PreferencesStore.SavedLanguage(fixture.Root));
        var model = fixture.Create(); await model.InitializeAsync();
        Assert.True(model.PreferencesDamaged); Assert.NotEmpty(model.Data.Specials!);
        Assert.Equal(json, await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task MissingAnalysisAndRegistrationListsCannotActAsSuccessfulEmptyResults()
    {
        await using var fixture = new Fixture(); await fixture.SeedExam(accepted: true);
        await using (var store = new SchoolDataStore(fixture.Root, fixture.Protector))
        {
            var lease = await store.BeginAsync();
            var exam = await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Exam");
            await store.WriteAsync(lease, "analysis.Exam", exam! with { Special = null });
        }
        var file = Path.Combine(fixture.Root, "countdown.json");
        var json = System.Text.Json.JsonSerializer.Serialize(new { version = CountdownLibrary.CurrentVersion, automatic = new { enabled = false } });
        await File.WriteAllTextAsync(file, json);
        var model = fixture.Create(); await model.InitializeLocalAsync();
        Assert.True(model.Materials[MaterialKind.Exam].Damaged);
        Assert.NotNull(model.Materials[MaterialKind.Exam].Source);
        Assert.False(model.HasCurrentAnalysis(MaterialKind.Exam));
        Assert.Equal(CountdownStorageState.Corrupt, model.CountdownStorage);
        Assert.Equal(json, await File.ReadAllTextAsync(file));
    }
}
