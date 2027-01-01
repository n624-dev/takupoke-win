using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Takupoke.Infrastructure.Notifications;
using Takupoke.Core;
using Takupoke.Infrastructure.Materials;
using Takupoke.Infrastructure.Storage;
using Takupoke.Win;
using Takupoke.Win.Platform;
using Takupoke.Win.ViewModels;
using Xunit;

namespace Takupoke.Integration.Tests;

[CollectionDefinition("Application lifecycle", DisableParallelization = true)]
public sealed class AppLifecycleCollection { }

[Collection("Application lifecycle"), UiThread]
public sealed partial class AppLifecycleTests
{
    private sealed class Protector : IKeyProtector, IDisposable
    {
        private readonly EnvelopeCipher _cipher = new(RandomNumberGenerator.GetBytes(32));
        public byte[] Protect(byte[] key) => _cipher.Encrypt(key, "fictional-platform-key");
        public Action? BeforeUnprotect;
        public byte[] Unprotect(byte[] bytes)
        {
            BeforeUnprotect?.Invoke();
            return _cipher.Decrypt(bytes, "fictional-platform-key");
        }
        public void Dispose() => _cipher.Dispose();
    }
    private sealed class FakeIdentity : IFileIdentityProvider
    {
        public Action? Before;
        public int Reads;
        public string Identity(FileStream stream)
        {
            Interlocked.Increment(ref Reads);
            Interlocked.Exchange(ref Before, null)?.Invoke();
            return Path.GetFullPath(stream.Name);
        }
    }
    private sealed class EventStatusHandler : HttpMessageHandler
    {
        public HashSet<int> FailedYears { get; } = [2026];
        public int Metadata2026 { get; private set; }
        public int MetadataCalls { get; private set; }
        public TaskCompletionSource? MetadataStarted, MetadataRelease;
        public bool Updated;
        public bool Checking, Stale, MetadataFails, WrongVersion;
        public int EventCalls;
        public TimeProvider? MetadataClock;
        /// <summary>Published with event IDs. Null keeps the single fictional event.</summary>
        public IReadOnlyList<Takupoke.Infrastructure.Api.IdentifiedEvent>? Identified;
        public string EventBody(int year, bool identified = false) => Body(year, identified);
        private string Body(int year, bool identified) => identified ? System.Text.Encoding.UTF8.GetString(DataCodec.Encode(
            Takupoke.Infrastructure.Api.EventsPayload.WithIds(year, new('a',64), "\"fictional-new-source\"", Identified ??
                [new("fictional-event", Updated ? "架空更新行事" : "架空年度別行事", "行事メモ", [new($"{year}-04-01", $"{year}-04-01")])]))) : System.Text.Json.JsonSerializer.Serialize(new {
            version = "v1", schoolYear = year, sourcePdfSha256 = new string('a',64), sourcePdfETag = "\"fictional-new-source\"",
            events = new[] { new { startDate = $"{year}-04-01", endDate = $"{year}-04-01", title = Updated ? "架空更新行事" : "架空年度別行事", tag = "行事メモ" } } });
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Assert.Equal("example.invalid", request.RequestUri!.Host);
            Assert.Equal(HttpMethod.Get, request.Method);
            var query = System.Text.RegularExpressions.Regex.Match(request.RequestUri.Query, @"^\?schoolYear=([0-9]{4})(&format=v2)?$");
            Assert.True(query.Success, "Unexpected event query");
            var year = int.Parse(query.Groups[1].Value);
            var body = Body(year, query.Groups[2].Success);
            if (request.RequestUri.AbsolutePath == "/events/source-status")
            {
                MetadataCalls++; if (year == 2026) Metadata2026++;
                MetadataStarted?.TrySetResult();
                if (MetadataRelease is { } release) await release.Task.WaitAsync(token);
                if (MetadataFails) return new(System.Net.HttpStatusCode.ServiceUnavailable);
                var status = new Takupoke.Infrastructure.Api.EventSourceStatus("v1", year,
                    "sha256-" + (WrongVersion ? new string('c',64) : NotificationDiff.Digest(System.Text.Encoding.UTF8.GetBytes(body))), new('a',64),
                    "matched", "matched", MetadataClock?.GetUtcNow() ?? DateTimeOffset.UtcNow, null, null, Checking, Stale);
                return new(System.Net.HttpStatusCode.OK) { Content = new StringContent(
                    System.Text.Encoding.UTF8.GetString(DataCodec.Encode(status)), System.Text.Encoding.UTF8, "application/json") };
            }
            Assert.Equal("/events", request.RequestUri.AbsolutePath); Assert.True(query.Groups[2].Success);
            EventCalls++;
            if (FailedYears.Contains(year)) return new(System.Net.HttpStatusCode.ServiceUnavailable);
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
            response.Headers.ETag = new("\"" + NotificationDiff.Digest(System.Text.Encoding.UTF8.GetBytes(body)) + "\"", isWeak: true); return response;
        }
    }

    private sealed class RevisionClock : TimeProvider
    {
        public long Seconds;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HalfYearTickUpdatesOnlyUnreachableWeeks(bool overlap)
    {
        await using var fixture = new Fixture(); await fixture.Preferences();
        var clock = new HomeClockProvider(); var model = fixture.Create(clock: clock); await model.InitializeLocalAsync();
        var timer = Assert.Single(fixture.Dispatcher.Timers); var anchor = model.NavigationAnchor;
        var selected = overlap ? new DateOnly(2032, 10, 1).Monday() : anchor.Monday();
        model.OpenWeek(selected); clock.Now = clock.Now.AddDays(1); timer.Fire();
        Assert.Equal(anchor, model.NavigationAnchor); Assert.Equal(selected, model.WeekStart);
        Assert.False(model.PeriodChangedNotice);
        clock.Now = DateTimeOffset.Parse("2032-10-11T08:00:00+09:00"); timer.Fire();
        await Observe(model, () => !model.Busy && model.Materials.Count == 4);
        Assert.Equal(model.Today, model.NavigationAnchor);
        Assert.Equal(overlap ? selected : model.Today.Monday(), model.WeekStart);
        Assert.True(model.PeriodChangedNotice);
        model.DismissPeriodNotice(); Assert.False(model.PeriodChangedNotice);
        Assert.False(model.AutomaticRefreshPaused);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetentionPauseRechecksWithoutActivationAndRespectsUserStop(bool stopped)
    {
        await using var fixture = new Fixture(); await fixture.Preferences();
        var clock = new HomeClockProvider(); var model = fixture.Create(clock: clock); await model.InitializeLocalAsync();
        var timer = Assert.Single(fixture.Dispatcher.Timers);
        var path = Path.Combine(fixture.Root, "school-data-period.json"); var marker = await File.ReadAllBytesAsync(path);
        File.Delete(path); Directory.CreateDirectory(path); await model.RefreshAsync();
        Assert.True(model.AutomaticRefreshPaused); Assert.False(model.RetentionRecoveryNeeded); Assert.Empty(model.Materials);
        if (stopped) model.SuspendAutomaticRefresh();
        var epoch = model.PrivateEpoch; timer.Fire(); Assert.Equal(epoch, model.PrivateEpoch);
        clock.Now = clock.Now.AddMinutes(1); timer.Fire(); await Observe(model, () => !model.Busy);
        Assert.True(model.PrivateEpoch > epoch); Assert.True(model.AutomaticRefreshPaused);
        Directory.Delete(path); await File.WriteAllBytesAsync(path, marker); clock.Now = clock.Now.AddMinutes(1); timer.Fire();
        await Observe(model, () => !model.Busy);
        Assert.Equal(4, model.Materials.Count); Assert.False(model.RetentionRecoveryNeeded);
        Assert.Equal(stopped, model.AutomaticRefreshPaused);
    }

    private sealed class HomeClockProvider : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.Parse("2032-04-05T08:00:00+09:00");
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class RevisionHandler : HttpMessageHandler
    {
        public int Calls, Unexpected;
        public bool Fail;
        public string? Installed;
        public TaskCompletionSource? Started, Release;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            var revision = path.EndsWith("/revision", StringComparison.Ordinal);
            var campus = path.StartsWith("/v2/links/campus", StringComparison.Ordinal);
            var access = campus ? "campus" : "public";
            var current = campus ? new string('A', 43) : Installed ?? new string('A', 43);
            if (!campus) Interlocked.Increment(ref Calls);
            if (request.RequestUri.Host != "example.invalid" || path != "/v2/links/" + access + (revision ? "/revision" : "")
                || request.Method != HttpMethod.Get || request.Headers.Authorization is not null
                || request.Headers.IfNoneMatch.SingleOrDefault()?.Tag != (revision ? "\"" + current + "\"" : null))
            { Interlocked.Increment(ref Unexpected); throw new InvalidOperationException("Unexpected link request"); }
            if (!campus) Started?.TrySetResult();
            if (Release is { } wait) await wait.Task.WaitAsync(token);
            var response = new HttpResponseMessage(Fail ? System.Net.HttpStatusCode.ServiceUnavailable :
                revision ? System.Net.HttpStatusCode.NotModified : System.Net.HttpStatusCode.OK);
            if (!revision)
            {
                response.Content = new ByteArrayContent(DataCodec.Encode(new LinksPayload("v2", "sha256-" + new string('a',64), [], access)));
                response.Content.Headers.ContentType = new("application/json");
                response.Headers.Add("X-Links-Revision", current);
            }
            response.Headers.ETag = new("\"" + current + "\""); return response;
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string? _previousMode = Environment.GetEnvironmentVariable("TAKUPOKE_OFFLINE_TEST_MODE");
        private readonly string? _previousRoot = Environment.GetEnvironmentVariable("TAKUPOKE_DATA_ROOT");
        public readonly string Root = Path.Combine(Path.GetTempPath(), "takupoke-app-lifecycle-" + Guid.NewGuid().ToString("N"));
        public readonly Protector Protector = new();
        public readonly FakeIdentity Identity = new();
        public readonly DispatcherQueue Dispatcher = new();
        private readonly List<AppViewModel> _models = [];
        public Fixture()
        {
            Directory.CreateDirectory(Root);
            Environment.SetEnvironmentVariable("TAKUPOKE_OFFLINE_TEST_MODE", "1");
            Environment.SetEnvironmentVariable("TAKUPOKE_DATA_ROOT", Root);
            WindowsNotifications.Delivered.Clear();
        }
        public AppViewModel Create(PublicEventsStore? events = null, HttpClient? network = null,
            Uri? apiBaseUri = null, TimeProvider? clock = null, Func<TimeSpan, CancellationToken, Task>? sourceDelay = null)
        { var model = new AppViewModel(Dispatcher, Protector, Identity, events, network, apiBaseUri, clock, sourceDelay); WindowsNotifications.Latest!.Initialize(); _models.Add(model); return model; }
        public async Task Close(AppViewModel model) { _models.Remove(model); await model.DisposeAsync(); }
        public async Task Preferences(bool tray = false) => await new PreferencesStore(Root).SaveAsync(new()
        { SelectedClasses = ["3_IT"], DefaultSchoolYear = "2032", NotifySpecials = true, KeepInTray = tray });
        public async Task SeedExam(bool accepted, bool updated = false)
        {
            await Preferences();
            await using var store = new SchoolDataStore(Root, Protector);
            var lease = await store.BeginAsync(); var now = DateTimeOffset.UtcNow;
            var bytes = "%PDF-fictional-notification-source"u8.ToArray(); var digest = NotificationDiff.Digest(bytes);
            var source = new SourceRecord(Guid.NewGuid().ToString("N"), MaterialKind.Exam, Path.Combine(Root, "fictional.pdf"), "fictional-identity", "fictional.pdf", digest, bytes.Length, now, now, now);
            await store.SaveOriginalAsync(lease, source, bytes);
            var day = SchoolDate.InJapan(now); var times = new Dictionary<int, TimeRange> { [1] = new("09:00", "09:45") };
            var special = new SpecialAnalysis(MaterialKind.Exam, day.SchoolYear(), [day.Iso()], ["3_IT"], times,
                [new(day.Iso(), "3_IT", 1, 1, 1, times[1], ["架空科目A"], 1)], Scopes: [new(1,["3_IT"],[day.Iso()])]);
            await store.SaveAnalysisAsync(lease, new(source.Id, MaterialKind.Exam, MaterialCoordinator.ParserVersion(MaterialKind.Exam), digest, source.OriginalName, now, day.SchoolYear(), Special: special));
            await store.WriteAsync(lease, "notifications", new NotificationBaseline(SpecialDigests: new Dictionary<string, string> { ["exam"] = updated ? new string('a', 64) : digest },
                Pending: updated ? null : new Dictionary<string, PendingNotice> { ["exam"] = new(digest, 1) }));
            if (accepted) WindowsNotifications.Delivered.Add(("exam", WindowsNotice.Tag(digest)));
        }
        public void Trigger(bool create)
        {
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(Root, "school", "school.sqlite"), Pooling = false }.ToString());
            db.Open(); using var command = db.CreateCommand();
            command.CommandText = create ? "CREATE TRIGGER reject_notice_ack BEFORE UPDATE ON entry WHEN NEW.key='notifications' BEGIN SELECT RAISE(ABORT,'fictional persistence failure'); END;" : "DROP TRIGGER reject_notice_ack";
            command.ExecuteNonQuery();
        }
        public async ValueTask DisposeAsync()
        {
            Identity.Before = null;
            foreach (var model in _models) await model.DisposeAsync();
            Protector.Dispose();
            Environment.SetEnvironmentVariable("TAKUPOKE_OFFLINE_TEST_MODE", _previousMode);
            Environment.SetEnvironmentVariable("TAKUPOKE_DATA_ROOT", _previousRoot);
            Directory.Delete(Root, recursive: true);
        }
    }
    [Fact]
    public async Task HomeBoundaryNotificationsDoNotReplaceTheTimetablePeriodicClock()
    {
        await using var fixture = new Fixture(); await fixture.Preferences();
        var clock = new HomeClockProvider(); var model = fixture.Create(clock: clock);
        await model.InitializeLocalAsync();
        var timer = Assert.Single(fixture.Dispatcher.Timers);
        var start = clock.Now.AddHours(1);
        model.ConfigureHomeClock([new("A", start, start.AddHours(1)), new("B", start.AddHours(1), start.AddHours(2))]);
        var home = 0; var timetable = 0;
        model.HomeClockChanged += () => home++; model.ClockChanged += () => timetable++;
        clock.Now = clock.Now.AddSeconds(15); timer.Fire(); Assert.Equal(0, home); Assert.Equal(1, timetable);
        clock.Now = start; timer.Fire(); Assert.Equal(1, home);
        clock.Now = start.AddMinutes(30); timer.Fire(); Assert.Equal(1, home);
        clock.Now = start.AddHours(1); timer.Fire(); Assert.Equal(2, home);
        clock.Now = DateTimeOffset.Parse("2032-04-06T00:00:00+09:00"); timer.Fire(); Assert.Equal(3, home);
        Assert.True(timetable >= 4); Assert.Equal(new DateOnly(2032,4,6), model.Today);
        await model.SetLockedAsync(true);
        clock.Now = clock.Now.AddDays(1); timer.Fire(); Assert.Equal(3, home);
    }

    [Fact]
    public async Task ProjectionOwnersReuseAcceptedInputsAndDiscardPrivateReferencesOnLock()
    {
        await using var fixture = new Fixture(); await fixture.SeedExam(accepted: true);
        var model = fixture.Create(); await model.InitializeAsync();
        var original = model.HomeEngine; var presentation = model.Presentation;
        Assert.NotEmpty(original.Blocks(model.Today, "3_IT"));
        for (int i = 0; i < 100; i++) { Assert.Same(original, model.HomeEngine); Assert.Same(presentation, model.Presentation); }
        await model.SavePreferencesAsync(p => p with { FavoriteIds = ["fictional-favorite"] });
        Assert.Same(original, model.HomeEngine);
        await model.SavePreferencesAsync(p => p with { IncludesChanges = false });
        Assert.NotSame(original, model.Engine); Assert.Same(original, model.HomeEngine);
        await model.SavePreferencesAsync(p => p with { International = true });
        Assert.NotSame(original, model.HomeEngine);
        await model.SavePreferencesAsync(p => p with { International = false, IncludesChanges = true });
        Assert.Same(original, model.HomeEngine);
        await model.SetLockedAsync(true);
        Assert.NotSame(original, model.HomeEngine); Assert.NotSame(presentation, model.Presentation);
        Assert.Empty(model.HomeEngine.Blocks(model.Today,"3_IT"));
    }

    [Fact]
    public async Task ArtChangesDiscardOnlyTheAffectedTimetableProjection()
    {
        await using var fixture = new Fixture(); await fixture.Preferences();
        var model = fixture.Create(); await model.InitializeAsync();
        await model.SavePreferencesAsync(p => p with { SelectedClasses = ["1_CN"], ArtElective = "音楽" });
        var music = model.HomeEngine;
        await model.SavePreferencesAsync(p => p with { ArtElective = "書道" });
        Assert.NotSame(music, model.HomeEngine);
        await model.SavePreferencesAsync(p => p with { SelectedClasses = ["AI_1"] });
        var advanced = model.HomeEngine;
        await model.SavePreferencesAsync(p => p with { ArtElective = "美術" });
        Assert.Same(advanced, model.HomeEngine);
    }

    [Fact]
    public async Task LinkNavigationCoalescesAndCachedChecksAvoidBusyAndRedrawWithoutHidingErrorsOrRetention()
    {
        await using var fixture = new Fixture(); await fixture.Preferences();
        using var handler = new RevisionHandler
        {
            Started = new(TaskCreationOptions.RunContinuationsAsynchronously),
            Release = new(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        using var network = new HttpClient(handler); var clock = new RevisionClock();
        var model = fixture.Create(network: network, apiBaseUri: new("https://example.invalid/"), clock: clock);
        await model.InitializeAsync();
        var first = model.CheckLinkRevisionAsync();
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = model.CheckLinkRevisionAsync(force: true);
        Assert.Same(first, second); Assert.True(model.Busy); Assert.Equal(1, handler.Calls);
        handler.Release.SetResult(); await Task.WhenAll(first, second);
        Assert.False(model.Busy); Assert.Empty(model.RevisionFailures);
        int snapshots = 0, busyChanges = 0;
        model.SnapshotChanged += () => snapshots++;
        model.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(model.Busy)) busyChanges++; };
        for (int i = 0; i < 5; i++) await model.CheckLinkRevisionAsync();
        Assert.Equal(1, handler.Calls); Assert.Equal(0, snapshots); Assert.Equal(0, busyChanges);
        clock.Seconds = 299; await model.CheckLinkRevisionAsync(); Assert.Equal(1, handler.Calls);
        clock.Seconds = 300; await model.CheckLinkRevisionAsync(); Assert.Equal(2, handler.Calls);
        handler.Fail = true; await model.CheckLinkRevisionAsync(force: true);
        Assert.Equal(3, handler.Calls); Assert.Contains(Takupoke.Infrastructure.Api.DataSet.Links, model.RevisionFailures.Keys);
        await model.CheckLinkRevisionAsync(); Assert.Equal(3, handler.Calls);
        Assert.Contains(Takupoke.Infrastructure.Api.DataSet.Links, model.RevisionFailures.Keys);
        clock.Seconds = 359; await model.CheckLinkRevisionAsync(); Assert.Equal(3, handler.Calls);
        clock.Seconds = 360; handler.Fail = false; await model.CheckLinkRevisionAsync();
        Assert.Empty(model.RevisionFailures); Assert.Equal(4, handler.Calls);
        model.Cancel(); await model.CheckLinkRevisionAsync(); Assert.Equal(5, handler.Calls);
        Assert.True(model.AutomaticRefreshPaused);
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "school-data-period.json"), "{fictional broken marker");
        await model.CheckLinkRevisionAsync();
        Assert.Equal(5, handler.Calls); Assert.True(model.RetentionRecoveryNeeded);
        Assert.Null(model.Links); Assert.Empty(model.Revisions); Assert.Equal(0, handler.Unexpected);
    }

    [Fact]
    public async Task InstalledLinkRevisionChangeInvalidatesNavigationCache()
    {
        await using var fixture = new Fixture(); await fixture.Preferences();
        using var handler = new RevisionHandler(); using var network = new HttpClient(handler);
        var model = fixture.Create(network: network, apiBaseUri: new("https://example.invalid/"));
        await model.InitializeAsync(); await model.CheckLinkRevisionAsync(); Assert.Equal(1, handler.Calls);
        var installed = new string('B', 43);
        await using (var store = new SchoolDataStore(fixture.Root, fixture.Protector))
        {
            await store.WriteAsync(await store.BeginAsync(), "api.links.public", new Takupoke.Infrastructure.Api.SavedLinks(
                new("v2", "sha256-" + new string('a',64), [new("fake-category", "架空カテゴリ", 0, [])], "public"),
                "\"fake-installed-links\"", DateTimeOffset.UtcNow, installed));
        }
        handler.Installed = installed;
        await model.InitializeLocalAsync(); await model.CheckLinkRevisionAsync();
        Assert.Equal(2, handler.Calls); Assert.Empty(model.RevisionFailures);
        Assert.Equal(installed, model.LinksRecord?.Revision); Assert.Equal(0, handler.Unexpected);
    }

    [Fact]
    public async Task EventMetadataDoesNotOwnBusyAndConcurrentCallersShareOneActualRequest()
    {
        await using var fixture = new Fixture(); await fixture.Preferences();
        var events = new PublicEventsStore(fixture.Root);
        await events.SaveAsync(new(DateTimeOffset.UtcNow, new("v1", 2032, new('a',64), null,
            [new("2032-04-01", "2032-04-01", "架空保存行事", "行事メモ")]), "\"legacy-api\""));
        using var handler = new EventStatusHandler
        {
            MetadataStarted = new(TaskCreationOptions.RunContinuationsAsynchronously),
            MetadataRelease = new(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        using var network = new HttpClient(handler);
        var model = fixture.Create(events, network, new("https://example.invalid/"));
        await model.InitializeAsync();
        await handler.MetadataStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var first = model.CheckEventSourceAsync(2032); var manual = model.CheckEventSourceAsync(2032, force: true);
        Assert.Same(first, manual); Assert.False(model.Busy); Assert.Single(model.EventRecords);
        Assert.Single(model.Data.Events!); Assert.Equal(1, handler.MetadataCalls);
        handler.MetadataRelease.SetResult(); await Task.WhenAll(first, manual);
        Assert.Contains("配信版が一致しません", model.EventSourceMessage);
        await model.FetchEventsAsync(2032); await model.CheckEventSourceAsync(2032);
        Assert.Null(model.EventSourceMessage); Assert.Contains("最終成功確認", model.EventSourceDescription(2032));
    }

    [Fact]
    public async Task DelayedMetadataForOldEventBytesCannotOverrideNewSnapshot()
    {
        await using var fixture = new Fixture(); await fixture.Preferences();
        var events = new PublicEventsStore(fixture.Root);
        await events.SaveAsync(new(DateTimeOffset.UtcNow, new("v1", 2032, new('a',64), null,
            [new("2032-04-01", "2032-04-01", "架空保存行事", "行事メモ")]), "\"legacy-api\""));
        using var handler = new EventStatusHandler
        {
            MetadataStarted = new(TaskCreationOptions.RunContinuationsAsynchronously),
            MetadataRelease = new(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        using var network = new HttpClient(handler);
        var model = fixture.Create(events, network, new("https://example.invalid/"));
        await model.InitializeAsync(); await handler.MetadataStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var old = model.CheckEventSourceAsync(2032);
        handler.Updated = true;
        handler.MetadataStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await model.FetchEventsAsync(2032);
        await handler.MetadataStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(model.Busy); Assert.Equal("架空更新行事", model.EventRecords[2032].Payload.Events[0].Title);
        handler.MetadataRelease.SetResult(); await old; await model.CheckEventSourceAsync(2032);
        Assert.Null(model.EventSourceMessage);
        Assert.Contains("登録元と一致", model.EventSourceDescription(2032));
        Assert.Equal(2, handler.MetadataCalls);
    }

    [Fact]
    public async Task UnrelatedEventFetchKeepsWarningsGeneratedByRealApiAndSourceChecks()
    {
        await using var fixture = new Fixture(); await fixture.Preferences();
        var clock = new HomeClockProvider { Now = DateTimeOffset.Parse("2026-05-10T08:00:00+09:00") };
        var events = new PublicEventsStore(fixture.Root);
        await events.SaveAsync(new(clock.Now, new("v1", 2026, new string('a',64), "\"fictional-old-source\"",
            [new("2026-04-01", "2026-04-01", "架空保存行事", "行事メモ")]), "\"fictional-old-api\""));
        using var handler = new EventStatusHandler { MetadataClock = clock }; using var network = new HttpClient(handler);
        var model = fixture.Create(events, network, new("https://example.invalid/"), clock);
        await model.InitializeAsync();
        Assert.True(await model.CheckSavedEventsAsync());
        await model.CheckEventSourceAsync(2026);
        var sourceWarning = Assert.IsType<string>(model.EventSourceMessage);
        var failure = Assert.IsType<string>(model.EventsUpdateMessage);
        Assert.Contains("2026", failure); Assert.Equal(1, handler.Metadata2026);
        await model.FetchEventsAsync(2032); await model.CheckEventSourceAsync(2032);
        Assert.NotNull(model.EventsUpdateFor(2026)); Assert.Null(model.EventsUpdateFor(2032)); Assert.Null(model.EventsUpdateFor(null));
        Assert.DoesNotContain(model.ScheduleEventWarnings([2032]), line => line.Contains("2026"));
        Assert.Equal(sourceWarning, model.EventSourceMessage);
        Assert.Equal(failure, model.EventsUpdateMessage); Assert.Equal(1, handler.Metadata2026);
        handler.FailedYears.Clear(); await model.FetchEventsAsync(2026); await model.CheckEventSourceAsync(2026);
        Assert.Null(model.EventSourceMessage); Assert.Null(model.EventsUpdateMessage); Assert.Equal(2, handler.Metadata2026);
        await model.FetchEventsAsync(2033);
        handler.FailedYears.UnionWith([2026,2033]);
        Assert.True(await model.CheckSavedEventsAsync());
        await model.FetchEventsAsync(2032);
        Assert.Contains("2026", model.EventsUpdateMessage); Assert.Contains("2033", model.EventsUpdateMessage);
        handler.FailedYears.Remove(2026); await model.FetchEventsAsync(2026);
        Assert.DoesNotContain("2026", model.EventsUpdateMessage); Assert.Contains("2033", model.EventsUpdateMessage);
        handler.FailedYears.Clear(); await model.FetchEventsAsync(2033);
        Assert.Null(model.EventsUpdateMessage);
    }

    [Fact]
    public async Task IncompatibleLinksCacheStillDisplaysIndependentSavedLessons()
    {
        await using var fixture = new Fixture(); await fixture.SeedExam(accepted: false);
        await using (var store = new SchoolDataStore(fixture.Root, fixture.Protector))
        {
            var lease = await store.BeginAsync();
            await store.WriteAsync(lease, "api.links", "fictional incompatible links");
        }
        var model = fixture.Create(); await model.InitializeAsync();
        Assert.Equal(4, model.Materials.Count);
        Assert.NotNull(model.Data.Specials); Assert.Single(model.Data.Specials);
        Assert.Null(model.Links);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EventDirectoryEnumerationFailureDoesNotHideLessonsAndCanBeRetried(bool permission)
    {
        await using var fixture = new Fixture(); await fixture.SeedExam(accepted: false);
        var fail = true;
        IEnumerable<string> Enumerate(string directory)
        {
            if (fail) throw permission ? new UnauthorizedAccessException("fictional directory permission") : new IOException("fictional enumeration failure");
            return Directory.EnumerateFiles(directory, "*.json");
        }
        var events = new PublicEventsStore(fixture.Root, Enumerate);
        var year = SchoolDate.InJapan(DateTimeOffset.UtcNow).SchoolYear();
        await events.SaveAsync(new(DateTimeOffset.UtcNow, new("v1", year, new string('a',64), null,
            [new($"{year}-04-01", $"{year}-04-01", "架空行事", "行事メモ")]), null));
        var model = fixture.Create(events); await model.InitializeAsync();
        Assert.Equal(4, model.Materials.Count); Assert.NotNull(model.Data.Specials); Assert.Single(model.Data.Specials);
        Assert.NotNull(model.EventStorageMessage); Assert.Empty(model.EventRecords);
        fail = false;
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "public-events", (year + 1) + ".json"), "{fictional invalid");
        await model.RefreshAsync();
        Assert.Equal(4, model.Materials.Count); Assert.True(model.EventRecords.ContainsKey(year));
        Assert.Contains((year + 1).ToString(), model.EventStorageMessage);
        File.Delete(Path.Combine(fixture.Root, "public-events", (year + 1) + ".json"));
        await model.RefreshAsync();
        Assert.Null(model.EventStorageMessage);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 3)]
    [InlineData(true, 1)]
    [InlineData(true, 3)]
    public async Task ActualNotificationToggleKeepsTheLastEditDuringAnEarlierSave(bool initial, int roundTrips)
    {
        await using var fixture = new Fixture(); await fixture.Preferences();
        var model = fixture.Create(); await model.InitializeAsync();
        await model.SavePreferencesAsync(current => current with { NotifyChanges = initial });
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        WindowsNotifications.Latest!.BeforeAllowed = async token => { entered.TrySetResult(); await release.Task.WaitAsync(token); };
        var control = new ToggleSwitch { IsOn = initial }; var window = new MainWindow(model);
        window.BindToggle(control, current => current.NotifyChanges, (current, value) => current with { NotifyChanges = value, NotificationsSetupCompleted = true });
        var snapshots = 0; model.SnapshotChanged += () => Interlocked.Increment(ref snapshots);
        try
        {
            control.Change(!initial); Assert.Equal(0, snapshots); // Before native loading.
            control.Change(initial); control.IsLoaded = true; control.Change(initial); // Initial/duplicate.
            control.Change(!initial);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            for (var round = 0; round < roundTrips; round++) { control.Change(initial); control.Change(!initial); }
            control.Change(!initial); // Duplicate final event cannot add a write.
            release.TrySetResult();
            await model.SavePreferencesAsync(current => current); // Queue barrier after every real transition.
            Assert.Equal(2 + 2 * roundTrips, snapshots);
            Assert.Equal(!initial, model.Preferences.NotifyChanges);
            Assert.Equal(!initial, (await new PreferencesStore(fixture.Root).LoadAsync()).NotifyChanges);
            await fixture.Close(model); var reopened = fixture.Create(); await reopened.InitializeAsync();
            Assert.Equal(!initial, reopened.Preferences.NotifyChanges);
        }
        finally { release.TrySetResult(); }
    }
    [Fact]
    public async Task CompletingAnEarlierYearSaveKeepsANewerUnsubmittedDraft()
    {
        await using var fixture = new Fixture(); await fixture.Preferences();
        var model = fixture.Create(); await model.InitializeAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        WindowsNotifications.Latest!.BeforeAllowed = async token => { entered.TrySetResult(); await release.Task.WaitAsync(token); };
        var window = new MainWindow(model); window.EditSchoolYear("2032");
        var saving = window.SaveSchoolYear("2032");
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            window.EditSchoolYear("2033");
            release.TrySetResult(); await saving;
            Assert.Equal("2032", model.Preferences.DefaultSchoolYear);
            Assert.Equal("2033", window.SchoolYearDraft);
        }
        finally { release.TrySetResult(); await saving; }
    }

    [Fact]
    public async Task StartupRegistrationRollsBackIfThePreferenceFileCannotBeSaved()
    {
        await using var fixture = new Fixture(); await fixture.Preferences();
        var model = fixture.Create(); await model.InitializeAsync();
        Assert.False(model.Preferences.AutoStart);
        var path = Path.Combine(fixture.Root, "preferences.json"); var backup = path + ".fictional-preserved";
        var registered = false;
        File.Move(path, backup); Directory.CreateDirectory(path);
        try
        {
            await model.SavePlatformPreferencesAsync(current => current with { AutoStart = true },
                value => { registered = value.AutoStart; return Task.CompletedTask; });
            Assert.False(registered);
            Assert.False(model.Preferences.AutoStart);
        }
        finally { Directory.Delete(path); File.Move(backup, path); }
        await model.SavePlatformPreferencesAsync(current => current with { AutoStart = true },
            value => { registered = value.AutoStart; return Task.CompletedTask; });
        Assert.True(registered); Assert.True(model.Preferences.AutoStart);
        await fixture.Close(model); var reopened = fixture.Create(); await reopened.InitializeAsync();
        Assert.True(reopened.Preferences.AutoStart);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartupFailureRestoresTheOldStateOrRetainsAnExplicitWarning(bool rollbackFails)
    {
        await using var fixture = new Fixture(); await fixture.Preferences();
        var model = fixture.Create(); await model.InitializeAsync();
        var path = Path.Combine(fixture.Root, "preferences.json"); var original = await File.ReadAllBytesAsync(path);
        var registered = false; var calls = new List<bool>();
        await model.SavePlatformPreferencesAsync(current => current with { AutoStart = true }, value =>
        {
            calls.Add(value.AutoStart);
            if (!value.AutoStart && rollbackFails) throw new IOException("fictional rollback failure");
            registered = value.AutoStart;
            if (value.AutoStart) throw new IOException("fictional partially applied startup failure");
            return Task.CompletedTask;
        });
        Assert.Equal(new[] { true, false }, calls);
        Assert.Equal(rollbackFails, registered); Assert.False(model.Preferences.AutoStart);
        Assert.NotNull(model.PlatformPreferenceMessage); Assert.Equal(original, await File.ReadAllBytesAsync(path));
        if (rollbackFails) Assert.Contains("Windows側", model.PlatformPreferenceMessage);
        await model.SavePlatformPreferencesAsync(current => current with { AutoStart = true }, value =>
        { registered = value.AutoStart; return Task.CompletedTask; });
        Assert.True(registered); Assert.True(model.Preferences.AutoStart); Assert.Null(model.PlatformPreferenceMessage);
    }
    [Fact]
    public async Task FailedYearSaveKeepsItsDraftAndSuccessfulUnchangedSaveClearsIt()
    {
        await using var fixture = new Fixture(); await fixture.Preferences();
        var model = fixture.Create(); await model.InitializeAsync();
        var window = new MainWindow(model); window.EditSchoolYear("2033");
        var path = Path.Combine(fixture.Root, "preferences.json"); var backup = path + ".fictional-preserved";
        File.Move(path, backup); Directory.CreateDirectory(path);
        try { await window.SaveSchoolYear("2033"); Assert.Equal("2033", window.SchoolYearDraft); Assert.Equal("2032", model.Preferences.DefaultSchoolYear); }
        finally { Directory.Delete(path); File.Move(backup, path); }
        await window.SaveSchoolYear("2033"); Assert.Null(window.SchoolYearDraft); Assert.Equal("2033", model.Preferences.DefaultSchoolYear);
        await fixture.Close(model); var reopened = fixture.Create(); await reopened.InitializeAsync(); Assert.Equal("2033", reopened.Preferences.DefaultSchoolYear);
    }

    private sealed class ReadGate(FakeIdentity identity) : IDisposable
    {
        private readonly ManualResetEventSlim _release = new();
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Hold() => identity.Before = () => { Entered.SetResult(); if (!_release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Fictional OS read was not released."); };
        public void Release() => _release.Set();
        public void Dispose() { _release.Set(); _release.Dispose(); }
    }
    private static async Task Observe(AppViewModel model, Func<bool> condition)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Changed() { if (condition()) completion.TrySetResult(); }
        model.SnapshotChanged += Changed;
        try { Changed(); await completion.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
        finally { model.SnapshotChanged -= Changed; }
    }
    private static async Task<AppViewModel> ReadyChanges(Fixture fixture, bool tray = false)
    {
        await fixture.Preferences(tray);
        var model = fixture.Create(); await model.InitializeAsync();
        var file = Path.Combine(fixture.Root, "fictional.xlsx");
        await File.WriteAllBytesAsync(file, XlsxChangeReaderTests.Workbook());
        await model.SelectAsync(MaterialKind.Changes, file);
        Assert.NotNull(model.Data.Changes);
        return model;
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnlockDuringUnfinishedReadReloadsAfterCancellationWithEitherTraySetting(bool tray)
    {
        await using var fixture = new Fixture(); var model = await ReadyChanges(fixture, tray);
        using var gate = new ReadGate(fixture.Identity); gate.Hold();
        var operation = model.RefreshAsync(); await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await model.SetLockedAsync(true); Assert.Empty(model.Materials); Assert.Null(model.Data.Changes);
        await model.SetLockedAsync(false); Assert.True(model.Busy); Assert.Empty(model.Materials);
        gate.Release(); await operation;
        fixture.Dispatcher.Drain();
        await Observe(model, () => !model.Busy && model.Data.Changes is not null);
        Assert.False(model.Locked); Assert.Equal(tray, model.Preferences.KeepInTray);
        Assert.NotNull(model.Materials[MaterialKind.Changes].Analysis);
    }
    [Fact]
    public async Task FinishingBeforeUnlockAndRemainingLockedNeverApplyTheCancelledSnapshot()
    {
        await using var fixture = new Fixture(); var model = await ReadyChanges(fixture);
        using var gate = new ReadGate(fixture.Identity); gate.Hold();
        var operation = model.RefreshAsync(); await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await model.SetLockedAsync(true); gate.Release(); await operation; fixture.Dispatcher.Drain();
        await Until(() => !model.ReadingFile(MaterialKind.Changes));
        Assert.True(model.Locked); Assert.False(model.Busy); Assert.Null(model.Data.Changes); Assert.Empty(model.Materials);
        await model.SetLockedAsync(false);
        Assert.NotNull(model.Data.Changes);
    }
    [Fact]
    public async Task UserStopSurvivesUnlockUntilTheAppReturns()
    {
        await using var fixture = new Fixture(); var model = await ReadyChanges(fixture, tray: true);
        model.SuspendAutomaticRefresh();
        var reads = fixture.Identity.Reads;
        await model.SetLockedAsync(true);
        await model.SetLockedAsync(false);
        await model.RefreshAutomaticallyAsync(force: true);
        Assert.True(model.AutomaticRefreshPaused);
        Assert.Equal(reads, fixture.Identity.Reads);
        Assert.NotNull(model.Data.Changes);
        await model.ResumeAutomaticRefreshAsync();
        Assert.False(model.AutomaticRefreshPaused); Assert.NotNull(model.Data.Changes);
        Assert.True(fixture.Identity.Reads > reads);
    }

    [Theory]
    [InlineData("manual")]
    [InlineData("files")]
    [InlineData("status")]
    [InlineData("select")]
    [InlineData("fetch")]
    [InlineData("reparse")]
    [InlineData("return")]
    public async Task UserStopSurvivesSleepUntilAnExplicitActionResumesChecks(string action)
    {
        await using var fixture = new Fixture(); var model = await ReadyChanges(fixture);
        var reads = fixture.Identity.Reads;
        model.SuspendAutomaticRefresh();
        model.Cancel(); // Windows suspended.
        await model.ResumeAfterSystemPauseAsync();
        Assert.True(model.AutomaticRefreshPaused); Assert.Equal(reads, fixture.Identity.Reads);
        await (action switch
        {
            "manual" => model.RefreshAsync(),
            "files" => model.CheckFilesAsync(),
            "status" => model.CheckStatusAsync(),
            "select" => model.SelectAsync(MaterialKind.Changes, Path.Combine(fixture.Root, "fictional.xlsx")),
            "fetch" => model.CheckFileAsync(MaterialKind.Changes),
            "reparse" => model.ReparseAsync(MaterialKind.Changes),
            "return" => model.ResumeAutomaticRefreshAsync(refresh: false),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        });
        Assert.False(model.AutomaticRefreshPaused);
        reads = fixture.Identity.Reads;
        model.Cancel();
        await model.ResumeAfterSystemPauseAsync();
        Assert.False(model.AutomaticRefreshPaused); Assert.True(fixture.Identity.Reads > reads);
    }

    [Fact]
    public async Task ExplicitStopDiscardsTheQueuedUnlockRefreshUntilExplicitResume()
    {
        await using var fixture = new Fixture(); var model = await ReadyChanges(fixture);
        using var gate = new ReadGate(fixture.Identity); gate.Hold();
        var operation = model.RefreshAsync(); await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await model.SetLockedAsync(true); await model.SetLockedAsync(false); model.SuspendAutomaticRefresh();
        gate.Release(); await operation; fixture.Dispatcher.Drain();
        Assert.True(model.AutomaticRefreshPaused); Assert.Null(model.Data.Changes); Assert.Empty(model.Materials);
        await model.ResumeAutomaticRefreshAsync(force: true);
        Assert.False(model.AutomaticRefreshPaused); Assert.NotNull(model.Data.Changes);
    }
    [Fact]
    public async Task QueuedUnlockUsesTheNewRetentionLeaseAndKeepsTheOriginalFile()
    {
        await using var fixture = new Fixture(); var model = await ReadyChanges(fixture);
        using var gate = new ReadGate(fixture.Identity); gate.Hold();
        var operation = model.RefreshAsync(); await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await model.SetLockedAsync(true); await model.SetLockedAsync(false);
        var period = SchoolDataPeriod.FromInstant(DateTimeOffset.UtcNow);
        await DataCodec.AtomicWriteAsync(Path.Combine(fixture.Root, "school-data-period.json"), DataCodec.Encode(new RetentionMarker(1, period.SchoolYear - 1, period.Half)));
        gate.Release(); await operation; fixture.Dispatcher.Drain();
        await Observe(model, () => !model.Busy && model.Materials.Count == 4);
        Assert.Null(model.Data.Changes); Assert.All(model.Materials.Values, value => Assert.Null(value.Source));
        Assert.True(File.Exists(Path.Combine(fixture.Root, "fictional.xlsx")));
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SamePeriodStartupReconcilesPendingWithoutClearingAcceptedOsHistory(bool accepted)
    {
        await using var fixture = new Fixture(); await fixture.SeedExam(accepted);
        var model = fixture.Create(); await model.InitializeAsync(); var sink = WindowsNotifications.Latest!;
        Assert.Equal(0, sink.Clears); Assert.Equal(accepted ? 0 : 1, sink.Shows);
        await fixture.Close(model);
        await using var store = new SchoolDataStore(fixture.Root, fixture.Protector);
        Assert.Empty((await store.ReadAsync<NotificationBaseline>(await store.BeginAsync(), "notifications"))!.Pending!);
    }
    [Theory]
    [InlineData("timer")]
    [InlineData("settings")]
    [InlineData("enable")]
    public async Task RegistrationFailureKeepsExamBaselineAndRecoveryNotifiesOnce(string trigger)
    {
        await using var fixture = new Fixture(); await fixture.SeedExam(accepted: false, updated: true);
        var model = fixture.Create(); var sink = WindowsNotifications.Latest!;
        sink.FailRegistration();
        var checks = 0;
        sink.BeforeAllowed = _ => { checks++; return Task.CompletedTask; };
        await model.InitializeAsync();
        if (trigger == "enable") await model.SavePreferencesAsync(p => p with { NotifyChanges = false });
        Assert.Equal(0, checks);
        Assert.Equal(0, sink.Shows);
        await using (var store = new SchoolDataStore(fixture.Root, fixture.Protector))
        {
            var baseline = await store.ReadAsync<NotificationBaseline>(await store.BeginAsync(), "notifications");
            Assert.Equal(new string('a', 64), baseline!.SpecialDigests!["exam"]);
        }
        var refreshed = false;
        model.StatusChanged += () => refreshed |= sink.IsRegistered;
        if (trigger == "timer") fixture.Dispatcher.Timers.Single().Fire();
        else if (trigger == "settings") model.TryRegisterNotifications(userRequested: true);
        else await model.SavePreferencesAsync(p => p with { NotifyChanges = true });
        await model.NotificationRecovery.WaitAsync(TimeSpan.FromSeconds(10));
        if (trigger != "enable") Assert.True(refreshed);
        Assert.Equal(trigger != "timer", sink.UserRequested);
        Assert.Equal(1, checks);
        Assert.Equal(1, sink.Shows);
        await model.SavePreferencesAsync(p => p);
        Assert.Equal(2, checks);
        Assert.Equal(1, sink.Shows);
    }
    [Fact]
    public async Task EnablingExamNotificationsRecoversRegistrationWithoutReplayingDisabledUpdates()
    {
        await using var fixture = new Fixture(); await fixture.SeedExam(accepted: false, updated: true);
        var model = fixture.Create(); var sink = WindowsNotifications.Latest!;
        sink.FailRegistration();
        var checks = 0;
        sink.BeforeAllowed = _ => { checks++; return Task.CompletedTask; };
        await model.InitializeAsync();
        await model.SavePreferencesAsync(p => p with { NotifySpecials = false });
        Assert.False(sink.IsRegistered);
        Assert.Equal(0, checks);
        Assert.Equal(0, sink.Shows);
        await using (var store = new SchoolDataStore(fixture.Root, fixture.Protector))
        {
            var baseline = await store.ReadAsync<NotificationBaseline>(await store.BeginAsync(), "notifications");
            Assert.Equal(model.Materials[MaterialKind.Exam].Analysis!.SourceDigest, baseline!.SpecialDigests!["exam"]);
        }
        await model.SavePreferencesAsync(p => p with { NotifySpecials = true });
        await model.NotificationRecovery.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(sink.IsRegistered);
        Assert.True(sink.UserRequested);
        Assert.Equal(1, checks);
        Assert.Equal(0, sink.Shows);
        await model.SavePreferencesAsync(p => p);
        Assert.Equal(2, checks);
        Assert.Equal(0, sink.Shows);
    }
    [Fact]
    public async Task RemovingExamDuringRegistrationFailureDropsBaselineAndPendingNotice()
    {
        await using var fixture = new Fixture(); await fixture.SeedExam(accepted: false);
        var model = fixture.Create(); var sink = WindowsNotifications.Latest!;
        sink.FailRegistration();
        await model.InitializeAsync();
        await using var store = new SchoolDataStore(fixture.Root, fixture.Protector);
        var lease = await store.BeginAsync();
        var before = await store.ReadAsync<NotificationBaseline>(lease, "notifications");
        Assert.True(before!.SpecialDigests!.ContainsKey("exam"));
        Assert.True(before.Pending!.ContainsKey("exam"));

        await model.RemoveMaterialAsync(MaterialKind.Exam);
        Assert.True(sink.RegistrationPending);
        Assert.Null(model.Materials[MaterialKind.Exam].Source);
        var after = await store.ReadAsync<NotificationBaseline>(lease, "notifications");
        Assert.False(after!.SpecialDigests!.ContainsKey("exam"));
        Assert.False(after.Pending!.ContainsKey("exam"));
        Assert.Equal(0, sink.Shows);
    }
    [Fact]
    public async Task ClosingWithRegistrationPendingStopsRetries()
    {
        await using var fixture = new Fixture();
        var model = fixture.Create(); var sink = WindowsNotifications.Latest!;
        sink.FailRegistration();
        await model.InitializeAsync();
        await fixture.Close(model);
        model.TryRegisterNotifications(userRequested: true);
        Assert.Null(sink.UserRequested);
    }
    [Fact]
    public async Task AcceptedNoticeWithFailedPendingSaveIsAcknowledgedOnRestartWithoutResending()
    {
        await using var fixture = new Fixture(); await fixture.SeedExam(accepted: false);
        var model = fixture.Create(); var sink = WindowsNotifications.Latest!; sink.AfterAccepted = () => fixture.Trigger(true);
        await model.InitializeAsync(); Assert.Equal(1, sink.Shows); Assert.Single(WindowsNotifications.Delivered);
        await fixture.Close(model); fixture.Trigger(false);
        var reopened = fixture.Create(); await reopened.InitializeAsync();
        Assert.Equal(0, WindowsNotifications.Latest!.Clears); Assert.Equal(0, WindowsNotifications.Latest!.Shows);
        await fixture.Close(reopened);
        await using var store = new SchoolDataStore(fixture.Root, fixture.Protector);
        Assert.Empty((await store.ReadAsync<NotificationBaseline>(await store.BeginAsync(), "notifications"))!.Pending!);
    }
    [Fact]
    public async Task ActualRetentionChangeClearsOsHistoryAndOldPending()
    {
        await using var fixture = new Fixture(); await fixture.SeedExam(accepted: true);
        var period = SchoolDataPeriod.FromInstant(DateTimeOffset.UtcNow);
        await DataCodec.AtomicWriteAsync(Path.Combine(fixture.Root, "school-data-period.json"), DataCodec.Encode(new RetentionMarker(1, period.SchoolYear - 1, period.Half)));
        var model = fixture.Create(); await model.InitializeAsync();
        Assert.Equal(1, WindowsNotifications.Latest!.Clears); Assert.Equal(0, WindowsNotifications.Latest!.Shows);
        Assert.Empty(WindowsNotifications.Delivered); Assert.All(model.Materials.Values, value => Assert.Null(value.Source));
    }
    [Fact]
    public async Task UnansweredNotificationRemovalDoesNotBlockTheNewTerm()
    {
        await using var fixture = new Fixture(); await fixture.SeedExam(accepted: true);
        var model = fixture.Create(); await model.InitializeAsync();
        var sink = WindowsNotifications.Latest!;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        sink.ClearResponse = release.Task;
        try
        {
            var period = SchoolDataPeriod.FromInstant(DateTimeOffset.UtcNow);
            await DataCodec.AtomicWriteAsync(Path.Combine(fixture.Root, "school-data-period.json"),
                DataCodec.Encode(new RetentionMarker(1, period.SchoolYear - 1, period.Half)));
            await model.RefreshAsync().WaitAsync(TimeSpan.FromSeconds(10));
            await model.RefreshAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(model.Busy); Assert.False(model.RetentionReadFailed);
            Assert.NotEmpty(model.Materials); Assert.Equal(1, sink.Clears);
            Assert.All(model.Materials.Values, item => Assert.Null(item.Source));
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task RetentionClearStillRunsWhenTheOldOperationIsCancelledBeforeReload()
    {
        await using var fixture = new Fixture(); await fixture.SeedExam(accepted: true);
        var model = fixture.Create(); await model.InitializeAsync(); Assert.Single(WindowsNotifications.Delivered);
        var period = SchoolDataPeriod.FromInstant(DateTimeOffset.UtcNow);
        await DataCodec.AtomicWriteAsync(Path.Combine(fixture.Root, "school-data-period.json"), DataCodec.Encode(new RetentionMarker(1, period.SchoolYear - 1, period.Half)));
        await model.RefreshAsync();
        Assert.Equal(1, WindowsNotifications.Latest!.Clears); Assert.Empty(WindowsNotifications.Delivered);
        Assert.Null(model.Data.Changes); Assert.Empty(model.Materials);
    }
    [Theory]
    [InlineData("opening", 1)]
    [InlineData("opening", 3)]
    [InlineData("weekday", 1)]
    [InlineData("timetable-class", 1)]
    [InlineData("change-class", 1)]
    public async Task ActualSelectionHandlerPreservesRoundTripsDuringNotificationWaitAndRestart(string setting, int roundTrips)
    {
        await using var fixture = new Fixture(); await fixture.Preferences(); var model = fixture.Create(); await model.InitializeAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        WindowsNotifications.Latest!.BeforeAllowed = async token => { entered.TrySetResult(); await release.Task.WaitAsync(token); };
        var control = new ComboBox(); var window = new MainWindow(model);
        if (setting.EndsWith("class")) window.Bind(control, "", () => (true, control.SelectedClass),
            (current, value) => setting == "timetable-class" ? current with { TimetableAnalysisClasses = value.Length == 0 ? [] : [value] } : current with { ChangeAnalysisClasses = value.Length == 0 ? [] : [value] });
        else window.Bind(control, 0, () => (control.SelectedIndex is >= 0 and <= 5, control.SelectedIndex),
            (current, value) => setting == "opening" ? current with { OpeningMode = (LinkOpeningMode)value } : current with { TimetableAnalysisWeekday = value });
        var changes = 0; model.SnapshotChanged += () => Interlocked.Increment(ref changes);
        control.SelectedIndex = 1; control.SelectedClass = "3_IT"; control.Change(); Assert.Equal(0, changes); // Not loaded.
        control.SelectedIndex = 0; control.SelectedClass = ""; control.IsLoaded = true; control.Change(); Assert.Equal(0, changes); // Initial/duplicate.
        control.SelectedIndex = 1; control.SelectedClass = "3_IT"; control.Change();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        control.SelectedIndex = 0; control.SelectedClass = ""; control.Change();
        for (var round = 1; round < roundTrips; round++)
        {
            control.SelectedIndex = 1; control.SelectedClass = "3_IT"; control.Change();
            control.SelectedIndex = 0; control.SelectedClass = ""; control.Change();
        }
        control.Change(); // Duplicate must not enqueue another write.
        release.SetResult(); await Observe(model, () => Volatile.Read(ref changes) == 2 * roundTrips);
        Assert.Equal(0, control.SelectedIndex); Assert.Equal("", control.SelectedClass);
        await fixture.Close(model); var reopened = fixture.Create(); await reopened.InitializeAsync();
        Assert.Equal(LinkOpeningMode.InApp, reopened.Preferences.OpeningMode); Assert.Equal(0, reopened.Preferences.TimetableAnalysisWeekday);
        Assert.Empty(reopened.Preferences.TimetableAnalysisClasses); Assert.Empty(reopened.Preferences.ChangeAnalysisClasses);
    }
    [Fact]
    public async Task SelectionSaveFailureKeepsPreferencesAndCanBeRetriedAfterRebuildingTheControl()
    {
        await using var fixture = new Fixture(); await fixture.Preferences(); var model = fixture.Create(); await model.InitializeAsync();
        var path = Path.Combine(fixture.Root, "preferences.json"); var backup = path + ".fictional-backup";
        var original = await File.ReadAllBytesAsync(path); File.Move(path, backup); Directory.CreateDirectory(path);
        ComboBox Bind()
        {
            var control = new ComboBox { IsLoaded = true };
            new MainWindow(model).Bind(control, 0, () => (control.SelectedIndex is >= 0 and <= 1, control.SelectedIndex),
                (current, value) => current with { OpeningMode = (LinkOpeningMode)value });
            return control;
        }
        var failed = Bind(); failed.SelectedIndex = 1; failed.Change();
        await Observe(model, () => model.Status.Contains("保存できません"));
        Assert.Equal(LinkOpeningMode.InApp, model.Preferences.OpeningMode); Assert.Equal(original, await File.ReadAllBytesAsync(backup));
        Directory.Delete(path); File.Move(backup, path);
        var retried = Bind(); retried.SelectedIndex = 1; retried.Change();
        await Observe(model, () => model.Preferences.OpeningMode == LinkOpeningMode.External);
        await fixture.Close(model); var reopened = fixture.Create(); await reopened.InitializeAsync();
        Assert.Equal(LinkOpeningMode.External, reopened.Preferences.OpeningMode);
    }
    [Fact]
    public async Task CorruptRetentionSuspendsPrivateViewsWithoutClearingOsHistoryUntilConfirmedRecovery()
    {
        await using var fixture = new Fixture(); await fixture.SeedExam(accepted: true);
        var model = fixture.Create(); await model.InitializeAsync();
        Assert.NotNull(model.Data.Specials); Assert.Single(WindowsNotifications.Delivered);
        var marker = Path.Combine(fixture.Root, "school-data-period.json");
        await File.WriteAllTextAsync(marker, "{fictional-corrupt-marker");
        var original = Path.Combine(fixture.Root, "fictional-original.pdf");
        await File.WriteAllTextAsync(original, "fictional original bytes");
        for (var i = 0; i < 3; i++)
        {
            await model.RefreshAsync(); fixture.Dispatcher.Drain();
            Assert.True(model.RetentionRecoveryNeeded); Assert.False(model.Busy);
            Assert.Empty(model.Materials); Assert.Null(model.Data.Specials);
            Assert.Equal(0, WindowsNotifications.Latest!.Clears); Assert.Single(WindowsNotifications.Delivered);
            Assert.Equal("{fictional-corrupt-marker", await File.ReadAllTextAsync(marker));
        }
        await model.RecoverRetentionAsync(); fixture.Dispatcher.Drain();
        await Observe(model, () => !model.Busy && model.Materials.Count == 4);
        Assert.False(model.RetentionRecoveryNeeded); Assert.Equal(1, WindowsNotifications.Latest!.Clears);
        Assert.Empty(WindowsNotifications.Delivered); Assert.All(model.Materials.Values, item => Assert.Null(item.Source));
        Assert.Equal(["3_IT"], model.Preferences.SelectedClasses);
        Assert.Equal("fictional original bytes", await File.ReadAllTextAsync(original));
        await fixture.Close(model); var reopened = fixture.Create(); await reopened.InitializeAsync();
        Assert.False(reopened.RetentionRecoveryNeeded); Assert.Equal(4, reopened.Materials.Count);
    }
    [Theory]
    [InlineData(MaterialKind.Exam)]
    [InlineData(MaterialKind.ExamReturn)]
    public async Task SelectedSpecialWithoutFirstAnalysisRequiresAttentionOnBothScheduleViews(MaterialKind kind)
    {
        await using var fixture = new Fixture(); await fixture.Preferences();
        await using (var store = new SchoolDataStore(fixture.Root, fixture.Protector))
        {
            var lease = await store.BeginAsync(); var now = DateTimeOffset.UtcNow;
            var bytes = "%PDF-fictional-unanalysed"u8.ToArray();
            var source = new SourceRecord(Guid.NewGuid().ToString("N"), kind, Path.Combine(fixture.Root, "fictional-missing.pdf"),
                "fictional-identity", "fictional.pdf", NotificationDiff.Digest(bytes), bytes.Length, now, now, now);
            await store.SaveOriginalAsync(lease, source, bytes);
        }
        var model = fixture.Create(); await model.InitializeAsync();
        var selected = model.Materials[kind];
        Assert.NotNull(selected.Source); Assert.Null(selected.Analysis); Assert.Null(selected.ParseAttempt);
        Assert.True(selected.NeedsAttention(kind, model.Today.SchoolYear()));
        Assert.False(new MaterialSnapshot(null, null, null, null).NeedsAttention(kind, model.Today.SchoolYear()));
        Assert.DoesNotContain("前回", selected.AnalysisStatus(kind, model.Today.SchoolYear()));
    }


    [Fact]
    public async Task PastEventYearsStayOutOfAutomaticChecks()
    {
        await using var f = new StatusFixture(); await f.Start();
        f.Server.Events.FailedYears.Clear(); await f.Model.FetchEventsAsync(2026);
        var calls = f.Server.Events.EventCalls;
        f.Server.Events.FailedYears.Add(2026);
        Assert.False(await f.Model.CheckSavedEventsAsync());
        Assert.Equal(calls, f.Server.Events.EventCalls); Assert.Null(f.Model.EventsUpdateFor(2026));
        await f.Model.FetchEventsAsync(2026); Assert.NotNull(f.Model.EventsUpdateFor(2026));
    }

    [Fact]
    public async Task SchoolYearSaveUsesTheParserRulesBeforeChangingPreferences()
    {
        await using var fixture = new Fixture(); await fixture.Preferences();
        var model = fixture.Create(); await model.InitializeAsync(); var window = new MainWindow(model);
        foreach (var text in new[] { "+2032", "２０３２", "1899", "9999" })
        {
            window.EditSchoolYear(text); await window.SaveSchoolYear(text);
            Assert.Equal(text, window.SchoolYearDraft); Assert.Equal("2032", model.Preferences.DefaultSchoolYear);
        }
        await window.SaveSchoolYear(" 02033 ");
        Assert.Equal("2033", (await new PreferencesStore(fixture.Root).LoadAsync()).DefaultSchoolYear);
        await window.SaveSchoolYear(" "); Assert.Null(model.Preferences.DefaultSchoolYear);
    }

    [Fact]
    public async Task OfflineNotificationsRespectRegistrationPermissionAndWindowsTagLength()
    {
        await using var fixture = new Fixture();
        using var sink = new WindowsNotifications();
        Assert.False(await sink.IsAllowedAsync(default));
        sink.Initialize(); Assert.True(await sink.IsAllowedAsync(default));
        var target = ScheduleNotice.Create("changes", new('a', 64), new('b', 64), [new(2032, 4, 6)]);
        Assert.True(await sink.ShowAsync("changes", "0123456789abcdef1", 1, target, default));
        Assert.True(await sink.ContainsAsync("changes", "0123456789abcdef2", default));
        Assert.False(await sink.ContainsAsync("exam", "0123456789abcdef2", default));
        sink.Enabled = false; Assert.False(await sink.IsAllowedAsync(default));
    }
}
