using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Storage;
using Takupoke.Win.Platform;
using Xunit;

namespace Takupoke.Integration.Tests;

public sealed partial class AppLifecycleTests
{
    /// <summary>The next reads find the file used by another program.</summary>
    private static Func<int> Blocked(StatusFixture f, int times)
    {
        var reads = 0;
        void Read() { reads++; f.App.Identity.Before = Read; if (reads <= times) throw new IOException("Fictional sharing violation."); }
        f.App.Identity.Before = Read; return () => reads;
    }
    private static async Task Until(Func<bool> condition) { for (var wait = 0; wait < 500 && !condition(); wait++) await Task.Delay(20); Assert.True(condition()); }
    private static string? Failure(StatusFixture f) => f.Model.Materials[MaterialKind.Changes].AcquisitionAttempt!.Failure;

    [Fact]
    public async Task AFileInUseIsReadAgainAtMostTwice()
    {
        await using var f = new StatusFixture(); await f.Fill(); f.Model.FileRetryDelay = TimeSpan.FromMilliseconds(150); var digest = f.Model.Materials[MaterialKind.Changes].Source!.Digest;
        var reads = Blocked(f, 1); await f.Model.CheckFileAsync(MaterialKind.Changes);
        Assert.Equal(FileCheckOutcome.Failed, f.Model.SingleFileCheck(MaterialKind.Changes)!.Outcome(MaterialKind.Changes)); Assert.NotNull(Failure(f));
        await Until(() => Failure(f) is null); Assert.Equal(digest, f.Model.Materials[MaterialKind.Changes].Source!.Digest);

        reads = Blocked(f, 100); await f.Model.CheckFileAsync(MaterialKind.Changes); await Until(() => reads() == 3 && !f.Model.Busy);
        await Task.Delay(500); Assert.Equal(3, reads()); Assert.NotNull(Failure(f)); Assert.NotNull(f.Model.Data.Changes);
    }

    [Fact]
    public async Task AMissingFileOrAStoppedCheckIsNotReadAgain()
    {
        await using var f = new StatusFixture(); await f.Fill(); f.Model.FileRetryDelay = TimeSpan.FromMilliseconds(150);
        var reads = Blocked(f, 100); await f.Model.CheckFileAsync(MaterialKind.Changes); f.Model.SuspendAutomaticRefresh();
        await Task.Delay(500); Assert.Equal(1, reads());
        await f.Model.ResumeAutomaticRefreshAsync(refresh: false); reads = Blocked(f, 0); File.Move(f.Workbook, f.Workbook + ".away");
        await f.Model.CheckFileAsync(MaterialKind.Changes); Assert.NotNull(Failure(f)); File.Move(f.Workbook + ".away", f.Workbook);
        await Task.Delay(500); Assert.Equal(0, reads()); Assert.NotNull(Failure(f));
    }

    [Fact]
    public async Task TheLastComparisonWithTheDistributedDataSurvivesARestart()
    {
        await using var f = new StatusFixture(); await f.Fill(); var at = f.Clock.Now;
        f.Clock.Now = at.AddHours(1); await f.Start();
        Assert.All(new[] { DataSet.Links, DataSet.Campus, DataSet.Syllabus, DataSet.Times }, kind => { Assert.Equal("更新確認済み", f.Model.SharedStatus(kind).Title); Assert.Equal(at, f.Model.RevisionCheckedAt(kind)); });
        f.Server.Publish(new('C', 43)); await f.Model.CheckStatusAsync(); await f.Start();
        Assert.Equal("更新あり", f.Model.SharedStatus(DataSet.Times).Title);
        Assert.Equal(new string('C', 43), f.Model.LinksRecord!.Revision);
        Assert.Equal("更新確認済み", f.Model.SharedStatus(DataSet.Links).Title); Assert.Equal(at.AddHours(1), f.Model.RevisionCheckedAt(DataSet.Links));
        // A failure after it keeps the time of the last success.
        f.Clock.Now = at.AddHours(2); f.Server.RevisionsFail = true; await f.Model.CheckStatusAsync(); await f.Start();
        Assert.Equal("要確認", f.Model.SharedStatus(DataSet.Links).Title); Assert.Equal(at.AddHours(1), f.Model.RevisionCheckedAt(DataSet.Links));
        await f.Model.SetLockedAsync(true); Assert.Null(f.Model.RevisionCheckedAt(DataSet.Links)); await f.Model.SetLockedAsync(false);
        Assert.Equal(at.AddHours(1), f.Model.RevisionCheckedAt(DataSet.Links));

        // The note belongs to the version it was made for, and a damaged one means nothing.
        async Task Store(Func<SchoolDataStore, SchoolLease, Task> edit) { await using var store = new SchoolDataStore(f.App.Root, f.App.Protector, f.Clock); await edit(store, await store.BeginAsync()); }
        await f.App.Close(f.Model);
        await Store((store, lease) => store.WriteAsync(lease, SavedRevisionChecks.Key, new SavedRevisionChecks([new(DataSet.Links, new('D', 43), new('D', 43), at, null)])));
        f.Model = null!; await f.Start(); Assert.Equal("保存済み・更新未確認", f.Model.SharedStatus(DataSet.Links).Title); await f.App.Close(f.Model);
        SavedDataRecoveryTests.Tamper(f.App.Root, SavedRevisionChecks.Key); f.Model = null!; await f.Start();
        Assert.Equal("保存済み・更新未確認", f.Model.SharedStatus(DataSet.Links).Title); Assert.NotNull(f.Model.LinksRecord);
        f.Server.RevisionsFail = false; await f.Model.CheckStatusAsync(); Assert.Equal(f.Clock.Now, f.Model.RevisionCheckedAt(DataSet.Links));
    }

    [Fact]
    public async Task OnlyLessonTimesStartAuthentication()
    {
        await using var f = new StatusFixture(); await f.Start();
        BrowserAuthenticator.SignIn = () => throw new InvalidOperationException("Unexpected authentication.");
        await f.Model.CheckLinkRevisionAsync(includeSyllabus: true);
        Assert.Equal(0, f.Server.Authorized);
        Assert.NotNull(f.Model.LinksRecord); Assert.NotNull(f.Model.CampusRecord);
        Assert.NotNull(f.Model.SyllabusRecord); Assert.Null(f.Model.TimesRecord);
        Assert.Equal(["/v2/links/campus", "/v2/links/public", "/v2/syllabus", "/v3/syllabus/51/revision"], f.Server.Requests.Select(path => path["example.invalid".Length..]).Order());
        await f.Model.CheckLinkRevisionAsync(force: true); Assert.Equal(0, f.Server.Authorized);
        BrowserAuthenticator.SignIn = () => "fake-offline-access";
        await f.Model.UpdateTimesAsync(); Assert.Equal(1, f.Server.Authorized);
        Assert.NotNull(f.Model.TimesRecord);
        BrowserAuthenticator.SignIn = null;
    }

    [Fact]
    public async Task PublicChecksAndFooterExpiryKeepAccountFailureUntilTheNextDownload()
    {
        await using var f = new StatusFixture(); await f.Start();
        BrowserAuthenticator.SignIn = () => throw new ApiException(ApiFailure.Authentication);
        await f.Model.UpdateTimesAsync();
        var failure = new ApiException(ApiFailure.Authentication).Message;
        Assert.Equal(failure, f.Model.SharedUpdateMessage);
        f.Model.DismissStatus();
        await f.Model.CheckLinkRevisionAsync(force: true);
        await f.Model.CheckStatusAsync();
        Assert.Equal(failure, f.Model.SharedUpdateMessage);
        BrowserAuthenticator.SignIn = () => "fake-offline-access";
        await f.Model.UpdateTimesAsync();
        Assert.Null(f.Model.SharedUpdateMessage);
        Assert.NotNull(f.Model.TimesRecord);
    }

    [Fact]
    public async Task ALongTimeWithoutAnEventCheckIsNoticedAcrossRestarts()
    {
        await using var f = new StatusFixture(); await f.Fill(); f.Server.Events.MetadataFails = true;
        await f.Model.CheckEventSourceAsync(2032, force: true); Assert.Null(f.Model.EventsWarning);
        f.Clock.Now = f.Clock.Now.AddHours(47); await f.Start(); await f.Model.CheckEventSourceAsync(2032, force: true); Assert.Null(f.Model.EventsWarning);
        f.Clock.Now = f.Clock.Now.AddHours(1); await f.Start(); await f.Model.CheckEventSourceAsync(2032, force: true); Assert.Contains("しばらくできていません", f.Model.EventsWarning);
        f.Server.Events.MetadataFails = false; await f.Model.CheckEventSourceAsync(2032, force: true); Assert.Null(f.Model.EventsWarning);
        Assert.Empty(Directory.GetFiles(Path.Combine(f.App.Root, "public-events"), "source-failure-*"));
    }

    [Fact]
    public async Task DamagedClassOriginsAreReplacedOnlyByANewChoiceAndKeptAside()
    {
        await using var f = new CountdownFixture(); await f.SeedClassExam(); await f.Start();
        var classes = new CountdownAutomatic { Enabled = true, Mode = CountdownExamMode.SelectedClass }; var key = f.Model.PreviewCountdownAutomatic(classes)!.ExamProgress!.Key;
        Assert.True(await f.Model.SaveCountdownAutomaticAsync(classes, new(key, new(2032, 4, 3)))); await f.App.Close(f.Model); f.Model = null!;
        SavedDataRecoveryTests.Tamper(f.App.Root, CountdownClassOrigins.Key); await f.Start();
        Assert.False(f.Model.CountdownClassOriginsReadable); Assert.True(f.Model.CountdownClassOriginsDamaged);
        Assert.True(await f.Model.SaveCountdownAutomaticAsync(classes)); Assert.True(f.Model.CountdownClassOriginsDamaged);
        Assert.True(await f.Model.SaveCountdownAutomaticAsync(classes, new(key, new(2032, 4, 2)))); Assert.False(f.Model.CountdownClassOriginsDamaged);
        await f.Start(); Assert.True(f.Model.CountdownClassOriginsReadable); Assert.Equal(new DateOnly(2032, 4, 2), f.Model.PreviewCountdownAutomatic(classes)!.ExamProgress!.Origin.Date);
        using var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(f.App.Root, "school", "school.sqlite")};Pooling=False"); db.Open();
        using var count = db.CreateCommand(); count.CommandText = "SELECT count(*) FROM entry WHERE key LIKE 'damaged.countdown.origins.%'"; Assert.Equal(1L, count.ExecuteScalar());
        await f.Model.SetLockedAsync(true); Assert.False(f.Model.CountdownClassOriginsDamaged);
    }

    [Fact]
    public async Task IndividualStopCancelsItsRetryAndAReplacementIsNotReadTwice()
    {
        await using var f = new StatusFixture(); await f.Fill(); f.Model.FileRetryDelay = TimeSpan.FromMilliseconds(200);
        var reads = Blocked(f, 1);
        await f.Model.CheckFileAsync(MaterialKind.Changes);
        var first = f.Model.SingleFileCheck(MaterialKind.Changes)!;
        Assert.False(first.Finished); Assert.Null(first.ResultMessage);
        f.Model.CancelFileCheck(first);
        await Until(() => first.Finished); await Task.Delay(400);
        Assert.Equal(1, reads()); Assert.Equal(FileCheckOutcome.Cancelled, first.Outcome(MaterialKind.Changes));
        reads = Blocked(f, 1);
        await f.Model.CheckFileAsync(MaterialKind.Changes);
        await f.Model.SelectAsync(MaterialKind.Changes, f.Workbook);
        await Until(() => !f.Model.Busy);
        Assert.Equal(3, reads());
        Assert.Equal(FileCheckOutcome.Replaced, f.Model.SingleFileCheck(MaterialKind.Changes)!.Outcome(MaterialKind.Changes));
    }
}
