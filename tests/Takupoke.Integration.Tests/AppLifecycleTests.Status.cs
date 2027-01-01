using System.Net;
using System.Text;
using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Storage;
using Takupoke.Win.Platform;
using Takupoke.Win.ViewModels;
using Xunit;

namespace Takupoke.Integration.Tests;

public sealed partial class AppLifecycleTests
{
    /// <summary>Answers every address the status screen reads. Nothing leaves the process.</summary>
    private sealed class StatusServer(string root, HomeClockProvider clock) : HttpMessageHandler
    {
        public readonly EventStatusHandler Events = new() { MetadataClock = clock };
        private readonly HttpMessageInvoker _shared = new(new OfflineTestNetwork(root));
        private HttpMessageInvoker EventClient => new(Events, disposeHandler: false);
        public readonly List<string> Requests = [];
        public int Authorized;
        public bool StatusFails, MonitoringFails, RevisionsFail;
        public string MonitorState = "operational";
        public TaskCompletionSource? StatusRelease;
        public DepartmentSyllabusServer? Departments;
        public void Publish(string revision) => File.WriteAllText(Path.Combine(root, "offline-auth-revision.txt"), revision);
        public string EventVersion => "sha256-" + NotificationDiff.Digest(Encoding.UTF8.GetBytes(Events.EventBody(2032, identified: true)));
        private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
            { Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
        private object Functional(string service, string[] features, bool events)
        {
            var now = clock.Now; var until = now.AddMinutes(3);
            return new { schemaVersion = 1, service, checkedAt = now, validUntil = until,
                features = features.Select(id => new { id, required = true, state = "ok", checkedAt = now, validUntil = until, lastSuccessfulAt = now }),
                data = events ? new { events = new { checkedAt = now, validUntil = until, versions = new[] { new { schoolYear = 2032, format = "v2", dataVersion = EventVersion,
                    sourceState = "matched", sourceCheckedAt = now, reviewState = "reviewed", reviewCheckedAt = now } } } } : null };
        }
        private object Monitoring() => new { data = new { id = "267223", type = "status_page", relationships = new {
                resources = new { data = new[] { new { id = "9028864", type = "status_page_resource" }, new { id = "9028865", type = "status_page_resource" } } },
                status_reports = new { data = new[] { new { id = "fictional-report", type = "status_report" } } } } },
            included = new object[] {
                new { id = "9028864", type = "status_page_resource", attributes = new { resource_type = "Monitor", status = MonitorState, availability = 0.999,
                    status_history = new[] { new { day = "2032-04-04", status = "downtime", downtime_duration = 90, maintenance_duration = 30 } } } },
                new { id = "9028865", type = "status_page_resource", attributes = new { resource_type = "Monitor", status = "operational" } },
                new { id = "fictional-report", type = "status_report", attributes = new { title = "架空の障害", starts_at = "2032-04-04T00:00:00Z",
                    affected_resources = new[] { new { status_page_resource_id = "9028864", status = "resolved" } } } } } };
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            lock (Requests) { Requests.Add(uri.Host + uri.AbsolutePath); if (request.Headers.Authorization is not null) Authorized++; }
            if (uri.Host != "example.invalid" && StatusRelease is { } release) await release.Task.WaitAsync(token);
            switch (uri.Host + uri.AbsolutePath)
            {
                case "status.n624.jp/index.json": return MonitoringFails ? new(HttpStatusCode.ServiceUnavailable) : Json(Monitoring());
                case "takupoke-api.n624.jp/status":
                    return StatusFails ? new(HttpStatusCode.ServiceUnavailable) : Json(Functional("takupoke-api", ["events", "links", "timetable-times"], true));
                case "takuma-gakunin.n624.jp/status": return StatusFails ? new(HttpStatusCode.ServiceUnavailable) : Json(Functional("takunin", ["database", "oidc"], false));
            }
            Assert.Equal("example.invalid", uri.Host);
            if (uri.AbsolutePath.StartsWith("/events", StringComparison.Ordinal)) return await EventClient.SendAsync(request, token);
            if (RevisionsFail) return new(HttpStatusCode.ServiceUnavailable);
            if (Departments is { } departments && uri.AbsolutePath.StartsWith("/v3/", StringComparison.Ordinal)) return await departments.AnswerAsync(request, token);
            request.RequestUri = new("https://takupoke-api.n624.jp" + uri.PathAndQuery);
            return await _shared.SendAsync(request, token);
        }
    }
    private sealed class StatusFixture : IAsyncDisposable
    {
        public readonly Fixture App = new();
        public readonly HomeClockProvider Clock = new();
        public readonly StatusServer Server;
        public AppViewModel Model = null!;
        public string Workbook => Path.Combine(App.Root, "fictional.xlsx");
        public StatusFixture()
        {
            Server = new(App.Root, Clock); File.WriteAllText(Path.Combine(App.Root, "offline-auth-mode.txt"), "ready"); Server.Publish(new('B', 43));
        }
        public async Task Start()
        {
            if (Model is null) await App.Preferences(); else await App.Close(Model);
            // The app disposes its HTTP client when it closes.
            Model = App.Create(network: new(Server, disposeHandler: false), apiBaseUri: new("https://example.invalid/"), clock: Clock);
            await Model.InitializeLocalAsync();
        }
        public async Task Fill()
        {
            await Start();
            await File.WriteAllBytesAsync(Workbook, XlsxChangeReaderTests.Workbook());
            await Model.SelectAsync(MaterialKind.Changes, Workbook); Assert.NotNull(Model.Data.Changes);
            BrowserAuthenticator.SignIn = () => "fake-offline-access";
            await Model.CheckLinkRevisionAsync(includeSyllabus: true);
            await Model.UpdateTimesAsync(); BrowserAuthenticator.SignIn = null;
            Assert.All(Model.SharedUpdateResults, result => Assert.True(result.Updated)); Assert.Equal(DataSet.Times, Assert.Single(Model.SharedUpdateResults).Kind);
            Assert.All(new[] { DataSet.Links, DataSet.Campus, DataSet.Syllabus }, kind => Assert.True(Model.Revisions[kind].Downloaded));
            await Model.FetchEventsAsync(2032); await Model.CheckEventSourceAsync(2032, force: true);
            Assert.True(Model.EventRecords.ContainsKey(2032));
            Server.Requests.Clear(); Server.Authorized = 0;
        }
        public ReadGate Hold() { var gate = new ReadGate(App.Identity); gate.Hold(); return gate; }
        public async ValueTask DisposeAsync() { BrowserAuthenticator.SignIn = null; await App.DisposeAsync(); Server.Dispose(); }
    }
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task OneStatusCheckCoversFilesDistributedDataEventsAndServicesWithoutSigningIn()
    {
        await using var f = new StatusFixture(); await f.Fill();
        f.Model.EventsYearText = "2031"; Assert.Equal(2031, f.Model.StatusYear);
        f.Model.EventsYearText = "9999"; Assert.Null(f.Model.StatusYear);
        f.Model.EventsYearText = ""; Assert.Equal(2032, f.Model.StatusYear);
        Assert.All(new[] { DataSet.Links, DataSet.Campus, DataSet.Syllabus, DataSet.Times }, kind => Assert.Equal("取得済み", f.Model.SharedStatus(kind).Title));
        var steps = new HashSet<string>(); var rowSteps = new HashSet<string>();
        f.Model.StatusChanged += () =>
        {
            if (f.Model.StatusFiles?.ProgressDetail is { } detail) steps.Add(detail);
            rowSteps.Add(f.Model.MaterialState(MaterialKind.Changes).Title);
        };
        await f.Model.CheckStatusAsync();
        var result = Assert.IsType<StatusCheckResult>(f.Model.StatusResult);
        Assert.Equal(("確認が完了しました。", StatusTone.Good), (result.Headline, result.Tone));
        Assert.Equal(["1ファイルを確認しました。変更はありません。", "学校行事を確認しました。"], result.Details);
        Assert.Contains("時間割変更を取得中", rowSteps); Assert.Contains("時間割変更の変更を確認中", rowSteps);
        Assert.Contains("時間割変更を取得中", steps); Assert.Contains("時間割変更の変更を確認中", steps);
        Assert.Equal(0, f.Server.Authorized); Assert.False(f.Model.StatusChecking); Assert.Null(f.Model.FileCheck);
        Assert.All(new[] { DataSet.Links, DataSet.Campus, DataSet.Syllabus, DataSet.Times }, kind => Assert.Equal("更新確認済み", f.Model.SharedStatus(kind).Title));
        Assert.Equal(StatusTone.Good, f.Model.ServiceStatus(PublicService.Api).Tone); Assert.Empty(f.Model.ServiceWarnings);
        Assert.Equal(("配信版と一致", "確認済み"), (f.Model.EventsRevision(2032).Title, f.Model.EventsReview(2032).Title));
        Assert.Equal(EventSourceEvidence.Matched, f.Model.EventsSource(2032)!.Evidence); Assert.Null(f.Model.EventsWarning);
        var monitor = f.Model.RetainedMonitor(PublicService.Api)!.Value.Monitor;
        Assert.Equal((90d, 30d), (monitor.History[0].Downtime, monitor.History[0].Maintenance)); Assert.True(monitor.Incidents[0].Resolved);
    }

    [Fact]
    public async Task StatusCheckOnlyDownloadsAutomaticDataWithoutSavedData()
    {
        await using var f = new StatusFixture(); await f.Start(); await f.Model.CheckStatusAsync();
        Assert.Equal(StatusTone.Good, f.Model.StatusResult!.Tone); Assert.Empty(f.Model.StatusResult.Details);
        Assert.Equal(0, f.Server.Authorized); Assert.DoesNotContain(f.Server.Requests, path => path.Contains("/events"));
        Assert.NotNull(f.Model.LinksRecord); Assert.NotNull(f.Model.CampusRecord); Assert.NotNull(f.Model.SyllabusRecord);
        Assert.Null(f.Model.TimesRecord); Assert.Empty(f.Model.Mappings!.Subjects); Assert.Empty(f.Model.EventRecords);
    }

    [Fact]
    public async Task StatusCheckNamesWhatNeedsAttentionAndKeepsTheSavedData()
    {
        await using var f = new StatusFixture(); await f.Fill();
        f.Server.Publish(new('C', 43)); f.Server.Events.FailedYears.Add(2032); File.Delete(f.Workbook);
        await f.Model.CheckStatusAsync(); var result = f.Model.StatusResult!;
        Assert.Equal(("確認が必要なデータがあります。", StatusTone.Attention), (result.Headline, result.Tone));
        Assert.Equal(["時間割変更は確認できませんでした。", "授業時刻に更新があります。学校アカウントで更新できます。", "学校行事を確認できませんでした。"], result.Details);
        Assert.NotNull(f.Model.Data.Changes); Assert.NotNull(f.Model.LinksRecord); Assert.True(f.Model.EventRecords.ContainsKey(2032));
        Assert.True(f.Model.DataSummary.NeedsAttention); Assert.Equal(0, f.Server.Authorized);
        // The next check answers for itself.
        f.Server.Publish(new('B', 43)); f.Server.Events.FailedYears.Remove(2032); await File.WriteAllBytesAsync(f.Workbook, XlsxChangeReaderTests.Workbook());
        f.Server.RevisionsFail = true; await f.Model.CheckStatusAsync();
        Assert.Contains("リンク一覧、学内限定のリンク、シラバス、授業時刻の更新状況を確認できませんでした。", f.Model.StatusResult!.Details); Assert.Equal(2, f.Model.StatusResult.Details.Count(line => !line.Contains("リンク一覧")));
        f.Server.RevisionsFail = false; await f.Model.CheckStatusAsync(); Assert.Equal(StatusTone.Good, f.Model.StatusResult!.Tone);
    }

    [Fact]
    public async Task StoppingAStatusCheckKeepsDataAndAutomaticChecks()
    {
        await using var f = new StatusFixture(); await f.Fill(); using var gate = f.Hold();
        var check = f.Model.CheckStatusAsync(); await gate.Entered.Task.WaitAsync(Soon);
        Assert.True(f.Model.StatusChecking); f.Model.CancelStatusCheck(); Assert.True(f.Model.StatusCheckStopping);
        await f.Model.CheckStatusAsync(); // A second request while one runs does nothing.
        gate.Release(); await check.WaitAsync(Soon);
        Assert.Equal(("更新状況の確認を中止しました。", StatusTone.Neutral), (f.Model.StatusResult!.Headline, f.Model.StatusResult.Tone));
        Assert.Equal(["更新確認を中止しました。0/1ファイルの確認が完了しています。"], f.Model.StatusResult.Details);
        Assert.False(f.Model.StatusChecking); Assert.False(f.Model.AutomaticRefreshPaused); Assert.NotNull(f.Model.Data.Changes); Assert.NotNull(f.Model.LinksRecord);
        Assert.DoesNotContain(f.Server.Requests, path => path.EndsWith("-revision"));
        await f.Model.CheckStatusAsync(); Assert.Equal(StatusTone.Good, f.Model.StatusResult!.Tone);
    }

    [Fact]
    public async Task StoppingAQueuedStatusCheckLeavesTheEarlierOperationAlone()
    {
        await using var f = new StatusFixture(); await f.Fill(); using var gate = f.Hold();
        var earlier = f.Model.RefreshAsync(); await gate.Entered.Task.WaitAsync(Soon);
        var check = f.Model.CheckStatusAsync();
        Assert.Equal("時間割変更は前の処理の終了を待っています。", f.Model.StatusFiles!.ProgressDetail);
        f.Model.CancelStatusCheck(); Assert.True(f.Model.StatusFiles.Finished); Assert.False(earlier.IsCompleted);
        gate.Release(); await Task.WhenAll(earlier, check).WaitAsync(Soon);
        Assert.Equal("資料と更新情報を確認しました。", f.Model.Status); Assert.Equal(StatusTone.Neutral, f.Model.StatusResult!.Tone);
        Assert.NotNull(f.Model.Data.Changes); Assert.DoesNotContain(f.Server.Requests, path => path.EndsWith("-revision"));
    }

    [Fact]
    public async Task LockingDuringAStatusCheckEndsItWithoutShowingPrivateData()
    {
        await using var f = new StatusFixture(); await f.Fill(); using var gate = f.Hold();
        var check = f.Model.CheckStatusAsync(); await gate.Entered.Task.WaitAsync(Soon);
        await f.Model.SetLockedAsync(true); gate.Release(); await check.WaitAsync(Soon); f.App.Dispatcher.Drain();
        Assert.False(f.Model.StatusChecking); Assert.Equal(StatusTone.Neutral, f.Model.StatusResult!.Tone);
        Assert.Empty(f.Model.Materials); Assert.Null(f.Model.Data.Changes); Assert.Null(f.Model.LinksRecord);
        await f.Model.CheckStatusAsync(); await f.Model.CheckFilesAsync(); Assert.Null(f.Model.FileCheck);
        await f.Model.SetLockedAsync(false); f.App.Dispatcher.Drain(); await Observe(f.Model, () => !f.Model.Busy && f.Model.Data.Changes is not null);
        await f.Model.CheckStatusAsync(); Assert.Equal(StatusTone.Good, f.Model.StatusResult!.Tone);
    }

    [Fact]
    public async Task FileChecksReportWhatActuallyHappenedAndStaySeparateFromTheStatusPage()
    {
        await using var f = new StatusFixture(); await f.Fill();
        async Task<FileCheckOutcome> Check() { await f.Model.CheckFileAsync(MaterialKind.Changes); return f.Model.SingleFileCheck(MaterialKind.Changes)!.Outcome(MaterialKind.Changes); }
        Assert.Equal(FileCheckOutcome.Unchanged, await Check());
        await f.Model.CheckFilesAsync(); var page = f.Model.FileCheck!; Assert.Equal("1ファイルを確認しました。変更はありません。", page.ResultMessage);
        // A result saved by an older parser is read again although the file is the same.
        await using (var store = new SchoolDataStore(f.App.Root, f.App.Protector, f.Clock))
            await store.SaveAnalysisAsync(await store.BeginAsync(), f.Model.Materials[MaterialKind.Changes].Analysis! with { ParserVersion = 1 });
        Assert.Equal(FileCheckOutcome.Reanalyzed, await Check()); Assert.Equal(FileCheckOutcome.Unchanged, await Check());
        await File.WriteAllBytesAsync(f.Workbook, Takupoke.Testing.FictionalChangeWorkbook.Valid()); Assert.Equal(FileCheckOutcome.Updated, await Check());
        File.Delete(f.Workbook); Assert.Equal(FileCheckOutcome.Failed, await Check()); Assert.NotNull(f.Model.Data.Changes);
        var report = f.Model.FileReport(); Assert.Contains("時間割変更", report); Assert.Contains("失敗", report);
        Assert.DoesNotContain("fictional", report); Assert.DoesNotContain(f.App.Root, report);
        await f.Model.CheckStatusAsync(); Assert.Same(page, f.Model.FileCheck); Assert.Equal(StatusTone.Good, page.ResultTone); Assert.NotSame(page, f.Model.StatusFiles);
    }

    [Fact]
    public async Task AFileChosenAgainBeforeItsCheckStartsIsReportedAsReplaced()
    {
        await using var f = new StatusFixture(); await f.Fill();
        var other = Path.Combine(f.App.Root, "fictional-other.xlsx"); await File.WriteAllBytesAsync(other, XlsxChangeReaderTests.Workbook());
        using var gate = f.Hold(); var earlier = f.Model.RefreshAsync(); await gate.Entered.Task.WaitAsync(Soon);
        var select = f.Model.SelectAsync(MaterialKind.Changes, other); var check = f.Model.CheckFileAsync(MaterialKind.Changes);
        gate.Release(); await Task.WhenAll(earlier, select, check).WaitAsync(Soon);
        Assert.Equal(FileCheckOutcome.Replaced, f.Model.SingleFileCheck(MaterialKind.Changes)!.Outcome(MaterialKind.Changes));
        Assert.Equal(other, f.Model.Materials[MaterialKind.Changes].Source!.Path);
    }

    [Fact]
    public async Task ServiceInformationIsSharedExpiresAndNeverClaimsMoreThanItKnows()
    {
        await using var f = new StatusFixture(); await f.Start();
        f.Server.StatusRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = f.Model.RefreshServicesAsync(); Assert.Same(first, f.Model.RefreshServicesAsync()); Assert.True(f.Model.ServicesChecking); Assert.False(f.Model.Busy);
        f.Server.StatusRelease.SetResult(); await first.WaitAsync(Soon); Assert.Equal(3, f.Server.Requests.Count);
        Assert.Equal("利用可能", f.Model.FeatureStatus(PublicService.Authentication, "oidc").Title); Assert.Equal(f.Clock.Now.AddMinutes(3), f.Model.NextStatusExpiry);
        f.Clock.Now = f.Clock.Now.AddMinutes(3);
        Assert.Equal(StatusTone.Unknown, f.Model.ServiceStatus(PublicService.Api).Tone); Assert.Equal(StatusTone.Unknown, f.Model.FeatureStatus(PublicService.Api, "links").Tone);
        Assert.NotNull(f.Model.RetainedMonitor(PublicService.Api)); Assert.Null(f.Model.NextStatusExpiry);
        f.Server.MonitorState = "downtime"; await f.Model.RefreshServicesAsync(); Assert.Equal(["たくポケAPI"], f.Model.ServiceWarnings);
        f.Server.MonitoringFails = f.Server.StatusFails = true; await f.Model.RefreshServicesAsync();
        Assert.True(f.Model.MonitoringFailed); Assert.Equal(StatusTone.Unknown, f.Model.ServiceStatus(PublicService.Api).Tone); Assert.Empty(f.Model.ServiceWarnings);
    }

    [Fact]
    public async Task ThePublishersReviewIsRememberedAfterItExpiresAndAcrossRestarts()
    {
        await using var f = new StatusFixture(); await f.Fill(); await f.Model.CheckStatusAsync(); var at = f.Clock.Now;
        f.Clock.Now = at.AddHours(1); Assert.Equal(at, f.Model.EventsReviewedAt(2032));
        await f.Start(); f.Server.StatusFails = true; await f.Model.RefreshServicesAsync();
        Assert.Equal(at, f.Model.EventsReviewedAt(2032)); Assert.Equal("配信版と一致", f.Model.EventsRevision(2032).Title);
        // An old record that differs from the saved data does not prove that a newer version exists.
        f.Server.Events.Updated = true; await f.Model.FetchEventsAsync(2032);
        Assert.Null(f.Model.EventsReviewedAt(2032)); Assert.Equal(StatusPresentation.Unconfirmed, f.Model.EventsRevision(2032));
        await File.WriteAllTextAsync(Path.Combine(f.App.Root, "public-events", "publisher-status.json"), "{fictional broken");
        await f.Start(); await f.Model.RefreshServicesAsync(); Assert.Null(f.Model.EventsReviewedAt(2032)); Assert.True(f.Model.EventRecords.ContainsKey(2032));
        f.Server.StatusFails = false; await f.Model.RefreshServicesAsync(); Assert.Equal(f.Clock.Now, f.Model.EventsReviewedAt(2032));
    }

    [Fact]
    public async Task SyllabusDataAndDepartmentSurviveRestartsAndDamagedDataIsOfferedAgain()
    {
        await using var f = new StatusFixture(); await f.Fill();
        SyllabusDestination Open() => SyllabusLookup.Destination("架空科目A", "3_IT", f.Model.Preferences.SyllabusDepartment, 2032, f.Model.SyllabusRecord?.Data);
        Assert.IsType<SyllabusDestination.NeedsDepartment>(Open());
        var file = Path.Combine(f.App.Root, "preferences.json"); Assert.DoesNotContain("syllabusDepartment", await File.ReadAllTextAsync(file));
        await f.Model.SavePreferencesAsync(current => current with { SyllabusDepartment = "37" });
        await f.Start(); Assert.Contains("subject_code=fake-1&year=2030", Assert.IsType<SyllabusDestination.Subject>(Open()).Url.Query);
        await f.Model.SetLockedAsync(true); Assert.Null(f.Model.SyllabusRecord); await f.Model.SetLockedAsync(false); Assert.NotNull(f.Model.SyllabusRecord);
        await using (var store = new SchoolDataStore(f.App.Root, f.App.Protector, f.Clock))
            await store.WriteAsync(await store.BeginAsync(), "api.syllabus", new SavedSyllabus(new('B', 43), f.Clock.Now, new(3, 39, [])));
        await f.Start(); Assert.IsType<SyllabusDestination.NeedsData>(Open()); Assert.NotNull(f.Model.LinksRecord);
        await f.Model.RefreshSyllabusAsync();
        Assert.Equal([DataSet.Syllabus], f.Model.Revisions.Where(pair => pair.Value.Downloaded).Select(pair => pair.Key)); Assert.IsType<SyllabusDestination.Subject>(Open());
        await f.Model.SavePreferencesAsync(current => current with { SyllabusDepartment = "" }); Assert.DoesNotContain("syllabusDepartment", await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task LaterRevisionFailureDoesNotChangeAnEarlierStatusAnswer()
    {
        await using var f = new StatusFixture(); await f.Fill();
        f.Server.StatusRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var check = f.Model.CheckStatusAsync();
        try
        {
            await Until(() => !f.Model.Busy && f.Model.RevisionCheckedAt(DataSet.Links) is not null && f.Model.StatusFiles!.Finished);
            f.Server.RevisionsFail = true;
            await f.Model.CheckLinkRevisionAsync(force: true);
            Assert.Contains(DataSet.Links, f.Model.RevisionFailures.Keys);
        }
        finally { f.Server.StatusRelease.TrySetResult(); }
        await check.WaitAsync(Soon);
        Assert.Equal(StatusTone.Good, f.Model.StatusResult!.Tone);
        Assert.DoesNotContain(f.Model.StatusResult.Details, line => line.Contains("リンク一覧"));
    }

    [Fact]
    public async Task QueuedStatusCancellationAndAnotherSelectionFinishBeforeTheProviderReturns()
    {
        await using var f = new StatusFixture(); await f.Fill(); using var gate = f.Hold();
        var earlier = f.Model.RefreshAsync(); await gate.Entered.Task.WaitAsync(Soon);
        try
        {
            var check = f.Model.CheckStatusAsync();
            f.Model.CancelStatusCheck(); await check.WaitAsync(Soon);
            Assert.False(f.Model.StatusChecking); Assert.True(f.Model.ReadingFile(MaterialKind.Changes));
            await f.Model.SelectAsync(MaterialKind.Exam, Path.Combine(f.App.Root, "missing.pdf")).WaitAsync(Soon);
            Assert.NotNull(f.Model.Materials[MaterialKind.Exam].AcquisitionAttempt!.Failure);
            Assert.False(earlier.IsCompleted);
        }
        finally { gate.Release(); await earlier.WaitAsync(Soon); }
    }

    [Fact]
    public async Task FileTimeoutLeavesTheProviderBusyButCannotPublishItsLateResult()
    {
        await using var f = new StatusFixture(); await f.Fill(); using var gate = f.Hold();
        f.Model.FileReadTimeout = TimeSpan.FromSeconds(1);
        var before = f.Model.Materials[MaterialKind.Changes].Source;
        var check = f.Model.CheckFilesAsync(); await gate.Entered.Task.WaitAsync(Soon);
        try
        {
            await check.WaitAsync(Soon);
            Assert.Equal(FileCheckOutcome.TimedOut, f.Model.FileCheck!.Outcome(MaterialKind.Changes));
            Assert.True(f.Model.ReadingFile(MaterialKind.Changes)); Assert.False(f.Model.Busy);
        }
        finally { gate.Release(); }
        await Until(() => !f.Model.ReadingFile(MaterialKind.Changes));
        Assert.Equal(before, f.Model.Materials[MaterialKind.Changes].Source);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WaitingCheckUsesTheExactReplacementResultEvenOnTheSamePath(bool valid)
    {
        await using var f = new StatusFixture(); await f.Fill();
        if (!valid) await File.WriteAllBytesAsync(f.Workbook, Takupoke.Testing.FictionalChangeWorkbook.Create());
        using var gate = f.Hold();
        var replace = f.Model.SelectAsync(MaterialKind.Changes, f.Workbook); await gate.Entered.Task.WaitAsync(Soon);
        var check = f.Model.CheckFileAsync(MaterialKind.Changes);
        Assert.False(check.IsCompleted);
        var reads = f.App.Identity.Reads;
        gate.Release(); await Task.WhenAll(check, replace).WaitAsync(Soon);
        Assert.Equal(valid ? FileCheckOutcome.Replaced : FileCheckOutcome.Failed, f.Model.SingleFileCheck(MaterialKind.Changes)!.Outcome(MaterialKind.Changes));
        Assert.Equal(reads + 1, f.App.Identity.Reads);
    }

    [Fact]
    public async Task CancellingACheckDiscardsOnlyEarlierPendingRefreshes()
    {
        await using var f = new StatusFixture(); await f.Fill(); using var gate = f.Hold();
        var check = f.Model.CheckFilesAsync(); await gate.Entered.Task.WaitAsync(Soon);
        await f.Model.RefreshAutomaticallyAsync(force: true);
        f.Model.CancelFileCheck(f.Model.FileCheck!);
        await check.WaitAsync(Soon); f.App.Dispatcher.Drain();
        Assert.False(f.Model.Busy); Assert.False(f.Model.AutomaticRefreshPaused);
        gate.Release(); await Until(() => !f.Model.ReadingFile(MaterialKind.Changes));
        var reads = f.App.Identity.Reads;
        await f.Model.RefreshAutomaticallyAsync(force: true);
        Assert.True(f.App.Identity.Reads > reads);
    }

    [Fact]
    public async Task CancelDoesNotPoisonTheNextEditorSession()
    {
        await using var f = new StatusFixture(); await f.Fill();
        f.Model.Cancel();
        Assert.Equal(2032, (await f.Model.OpenChangeEditorAsync()).SchoolYear);
    }

    [Fact]
    public async Task PickerResultCannotCrossThePeriodEvenBeforeTheTimerTicks()
    {
        await using var f = new StatusFixture(); await f.Fill();
        var opened = f.Model.SelectionContext;
        f.Clock.Now = DateTimeOffset.Parse("2032-10-02T08:00:00+09:00");
        await f.Model.SelectAsync(MaterialKind.Changes, f.Workbook, opened);
        await f.Start(); Assert.Null(f.Model.Materials[MaterialKind.Changes].Source);
    }

    [Fact]
    public async Task HomeSettingsAndStatusAgreeBeforeTheFirstDownloadAndAfterFailure()
    {
        await using var f = new StatusFixture(); await f.Start(); await f.Model.CheckStatusAsync();
        Assert.All(Enum.GetValues<DataSet>(), kind => Assert.False(f.Model.HasUpdate(kind)));
        BrowserAuthenticator.SignIn = () => "fake-offline-access";
        await f.Model.UpdateTimesAsync(); f.Server.Publish(new('C', 43));
        await f.Model.CheckStatusAsync();
        Assert.Equal([DataSet.Times], Enum.GetValues<DataSet>().Where(f.Model.HasUpdate));
        Assert.Contains(f.Model.StatusResult!.Details, line => line.Contains("授業時刻"));
        f.Server.RevisionsFail = true; await f.Model.CheckStatusAsync();
        Assert.True(f.Model.SharedCheckFailed); Assert.False(f.Model.HasUpdate(DataSet.Times));
    }

    [Fact]
    public async Task ReplacementWaitingForAReadCannotEnterTheNewPeriod()
    {
        await using var f = new StatusFixture(); await f.Fill();
        using var gate = f.Hold();
        var read = f.Model.CheckFilesAsync();
        await gate.Entered.Task.WaitAsync(Soon);
        var select = f.Model.SelectAsync(MaterialKind.Changes, f.Workbook);
        f.Clock.Now = f.Model.SelectionContext.Period.EndsAt;
        gate.Release();
        await Task.WhenAll(read, select).WaitAsync(Soon);
        await f.Start();
        Assert.Null(f.Model.Materials[MaterialKind.Changes].Source);
        Assert.Null(f.Model.Data.Changes);
        Assert.True(File.Exists(f.Workbook));
    }

    [Fact]
    public async Task StoppingTheFirstRefreshDiscardsTheQueuedStartupReadAcrossClockRollback()
    {
        await using var f = new StatusFixture(); await f.Fill(); await f.Start();
        using var gate = f.Hold();
        var operation = f.Model.RefreshAutomaticallyAsync(force: true);
        await gate.Entered.Task.WaitAsync(Soon);
        await f.Model.RefreshAutomaticallyAsync(force: true);
        var day = f.Model.Today;
        var home = 0; var table = 0;
        f.Model.ConfigureHomeClock([]); f.Model.HomeClockChanged += () => home++; f.Model.ClockChanged += () => table++;
        f.Clock.Now = f.Clock.Now.AddDays(-1); f.App.Dispatcher.Timers.Last().Fire();
        Assert.Equal(day.AddDays(-1), f.Model.Today); Assert.Equal(1, home); Assert.Equal(1, table);
        f.Model.SuspendAutomaticRefresh();
        await operation.WaitAsync(Soon);
        gate.Release(); await Until(() => !f.Model.ReadingFile(MaterialKind.Changes));
        var reads = f.App.Identity.Reads;
        f.App.Dispatcher.Drain(); await f.Model.RefreshAutomaticallyAsync(force: true);
        Assert.Equal(reads, f.App.Identity.Reads);
        Assert.False(f.Model.Busy); Assert.True(f.Model.AutomaticRefreshPaused);
    }

    [Fact]
    public async Task WaitingCheckReportsAReplacementWriteFailureAndKeepsThePreviousSelection()
    {
        await using var f = new StatusFixture(); await f.Fill(); f.App.Dispatcher.Drain();
        var before = f.Model.Materials[MaterialKind.Changes].Source;
        using var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(f.App.Root, "school", "school.sqlite")};Pooling=False");
        db.Open(); using var command = db.CreateCommand();
        command.CommandText = "CREATE TRIGGER refuse_candidate BEFORE UPDATE ON entry " +
            "WHEN NEW.key='analysis.Changes' BEGIN SELECT RAISE(ABORT,'fictional refusal'); END;";
        command.ExecuteNonQuery();
        var reading = false;
        f.Model.StatusChanged += () => reading |= f.Model.ReadingFile(MaterialKind.Changes);
        using var gate = f.Hold();
        var replace = f.Model.SelectAsync(MaterialKind.Changes, f.Workbook);
        await gate.Entered.Task.WaitAsync(Soon); f.App.Dispatcher.Drain();
        Assert.True(reading);
        var check = f.Model.CheckFileAsync(MaterialKind.Changes);
        gate.Release(); await Task.WhenAll(check, replace).WaitAsync(Soon);
        Assert.Equal(FileCheckOutcome.Failed, f.Model.SingleFileCheck(MaterialKind.Changes)!.Outcome(MaterialKind.Changes));
        Assert.Equal(before, f.Model.Materials[MaterialKind.Changes].Source);
    }
}
