using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Authentication;
using Takupoke.Infrastructure.Materials;
using Takupoke.Infrastructure.Notifications;
using Takupoke.Infrastructure.Storage;
using Xunit;

namespace Takupoke.Integration.Tests;

public sealed class SavedDataRecoveryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "takupoke-saved-data-" + Guid.NewGuid().ToString("N"));
    private readonly Protector _protector = new();
    [Fact]
    public async Task FirstSetupIsResumableBeforeAnyOtherPreferenceIsChanged()
    {
        var store = new PreferencesStore(_root);
        var initial = await store.LoadAsync();
        Assert.False(initial.SetupCompleted);
        Assert.Equal(-1, initial.SetupIndex());
        await store.SaveAsync(initial.AtSetupStep(0));
        var interrupted = await store.LoadAsync();
        Assert.False(interrupted.SetupCompleted);
        Assert.Equal(0, interrupted.SetupIndex());
        await store.SaveAsync(interrupted.FinishSetup());
        var finished = await store.LoadAsync();
        Assert.True(finished.SetupCompleted);
        Assert.Equal(-1, finished.SetupIndex());
    }

    [Theory]
    [InlineData("")]
    [InlineData(",\"setupStep\":\"\"")]
    public async Task SetupRestoresEveryStepAndClearsOnlyProgressOnFinish(string optional)
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "preferences.json");
        await File.WriteAllTextAsync(path, "{\"setupCompleted\":true,\"mainColor\":\"green\"" + optional + "}");
        var store = new PreferencesStore(_root);
        var saved = await store.LoadAsync();
        await store.SaveAsync(saved);
        saved = await store.LoadAsync();
        Assert.True(saved.SetupCompleted);
        Assert.Equal(-1, saved.SetupIndex());
        foreach (var index in new[] { 0, 1, 2, 3, 4, 5, 4 })
        {
            await store.SaveAsync(saved.AtSetupStep(index));
            saved = await store.LoadAsync();
            Assert.Equal(index, saved.SetupIndex());
            Assert.True(saved.SetupCompleted);
        }
        await store.SaveAsync(saved.FinishSetup());
        saved = await store.LoadAsync();
        Assert.Equal(-1, saved.SetupIndex());
        Assert.True(saved.SetupCompleted);
        Assert.Equal("green", saved.MainColor);
        Assert.DoesNotContain("setupStep", await File.ReadAllTextAsync(path));
    }

    private sealed class Protector : IKeyProtector, IDisposable
    {
        private readonly EnvelopeCipher _cipher = new(RandomNumberGenerator.GetBytes(32));
        public bool Fail { get; set; }
        public byte[] Protect(byte[] bytes) => Fail ? throw new IOException("Fictional key write failure") : _cipher.Encrypt(bytes, "fictional-key");
        public byte[] Unprotect(byte[] bytes) => _cipher.Decrypt(bytes, "fictional-key");
        public void Dispose() => _cipher.Dispose();
    }
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.Parse("2032-04-05T08:00:00+09:00");
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class FakeIdentity : IFileIdentityProvider { public string Identity(FileStream stream) => "fictional-identity"; }
    private string Database => Path.Combine(_root, "school", "school.sqlite");
    private string Quarantine => Path.Combine(_root, "school-quarantine");
    public void Dispose() { _protector.Dispose(); if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    /// <summary>Breaks one encrypted entry without touching the database around it.</summary>
    internal static void Tamper(string root, string key, string table = "entry", string column = "payload")
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(root, "school", "school.sqlite"), Pooling = false }.ToString());
        db.Open(); using var command = db.CreateCommand();
        var bytes = new byte[64]; bytes[0] = 1; // Keep the envelope version; fail the authentication.
        command.CommandText = $"UPDATE {table} SET {column}=$bytes" + (table == "entry" ? " WHERE key=$key" : ""); command.Parameters.AddWithValue("$bytes", bytes); command.Parameters.AddWithValue("$key", key);
        Assert.True(command.ExecuteNonQuery() > 0);
    }
    private long Count(string sql)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString());
        db.Open(); using var command = db.CreateCommand(); command.CommandText = sql; return Convert.ToInt64(command.ExecuteScalar());
    }

    [Theory]
    [InlineData("database")]
    [InlineData("missing")]
    [InlineData("key")]
    public async Task DamagedStoreIsReplacedOnlyOnRequestAndItsFilesAreKeptUntilThePeriodEnds(string damage)
    {
        var clock = new Clock(); await using var store = new SchoolDataStore(_root, _protector, clock);
        await store.WriteAsync(await store.BeginAsync(), "fictional", "架空学校データA"); Assert.False(store.Damaged);
        Assert.False(await store.RecoverDamagedAsync());
        Assert.Equal("架空学校データA", await store.ReadAsync<string>(await store.BeginAsync(), "fictional"));
        await File.WriteAllTextAsync(Path.Combine(_root, "preferences.json"), "fictional settings");
        var key = Path.Combine(_root, "school", "key.dpapi"); byte[]? broken = damage == "missing" ? null : "fictional damaged bytes"u8.ToArray();
        if (damage == "missing") File.Delete(Database); else await File.WriteAllBytesAsync(damage == "key" ? key : Database, broken!);
        await using var reopened = new SchoolDataStore(_root, _protector, clock);
        for (var i = 0; i < 2; i++)
        {
            await Assert.ThrowsAnyAsync<Exception>(async () => await reopened.ReadAsync<string>(await reopened.BeginAsync(), "fictional"));
            Assert.True(reopened.Damaged); Assert.False(Directory.Exists(Quarantine));
        }
        // An interrupted reset leaves the old files aside and can be repeated.
        _protector.Fail = true; await Assert.ThrowsAsync<IOException>(() => reopened.RecoverDamagedAsync()); _protector.Fail = false;
        var kept = Assert.Single(Directory.GetDirectories(Quarantine));
        await Assert.ThrowsAsync<InvalidDataException>(() => reopened.BeginAsync()); Assert.True(reopened.Damaged);
        Assert.True(await reopened.RecoverDamagedAsync()); Assert.False(reopened.Damaged);
        Assert.Null(await reopened.ReadAsync<string>(await reopened.BeginAsync(), "fictional"));
        Assert.Equal(kept, Assert.Single(Directory.GetDirectories(Quarantine)));
        if (broken is not null) Assert.Equal(broken, await File.ReadAllBytesAsync(Path.Combine(kept, damage == "key" ? "key.dpapi" : "school.sqlite")));
        Assert.Equal("fictional settings", await File.ReadAllTextAsync(Path.Combine(_root, "preferences.json")));
        clock.Now = clock.Now.AddMonths(8); _ = await reopened.BeginAsync();
        Assert.False(Directory.Exists(Quarantine));
    }
    [Fact]
    public async Task DataOfANewerVersionIsNotOfferedForAReset()
    {
        await using var store = new SchoolDataStore(_root, _protector); var lease = await store.BeginAsync();
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString()))
        { db.Open(); using var command = db.CreateCommand(); command.CommandText = "PRAGMA user_version=2"; command.ExecuteNonQuery(); }
        await Assert.ThrowsAsync<NotSupportedException>(() => store.ReadAsync<string>(lease, "fictional")); Assert.False(store.Damaged);
        await Assert.ThrowsAsync<NotSupportedException>(() => store.RecoverDamagedAsync()); Assert.False(Directory.Exists(Quarantine));
    }

    private async Task<(MaterialCoordinator Coordinator, string Path)> Changes(SchoolDataStore store)
    {
        var path = Path.Combine(_root, "fictional.xlsx"); Directory.CreateDirectory(_root); await File.WriteAllBytesAsync(path, XlsxChangeReaderTests.Workbook());
        var coordinator = new MaterialCoordinator(store, new(new FakeIdentity()));
        Assert.True((await coordinator.SelectAsync(MaterialKind.Changes, path, 2032)).Parsed);
        return (coordinator, path);
    }
    [Fact]
    public async Task DamagedSelectionIsReportedKeepsEveryOriginalAndIsReplacedBySelectingAgain()
    {
        await using var store = new SchoolDataStore(_root, _protector); var (coordinator, path) = await Changes(store); var lease = await store.BeginAsync();
        Tamper(_root, "selection.Changes");
        await Assert.ThrowsAsync<SchoolDataStore.InvalidPayloadException>(() => store.ReadAsync<SourceRecord>(lease, "selection.Changes")); Assert.False(store.Damaged);
        Assert.Contains("選び直して", (await coordinator.RefreshAsync(MaterialKind.Changes, 2032)).Error);
        await store.CollectOriginalsAsync(lease); Assert.Equal(1, Count("SELECT count(*) FROM original"));
        Assert.True((await coordinator.SelectAsync(MaterialKind.Changes, path, 2032)).Parsed);
        Assert.Equal(path, (await store.ReadAsync<SourceRecord>(lease, "selection.Changes"))!.Path);
        Assert.Equal(1, Count("SELECT count(*) FROM entry WHERE key LIKE 'damaged.selection.Changes.%'"));
        Assert.Equal(1, Count("SELECT count(*) FROM original"));
    }
    [Fact]
    public async Task DamagedResultIsAnalyzedAgainAndADamagedOriginalIsReported()
    {
        await using var store = new SchoolDataStore(_root, _protector); var (coordinator, _) = await Changes(store); var lease = await store.BeginAsync();
        Tamper(_root, "analysis.Changes"); Tamper(_root, "attempt.Changes");
        var result = await coordinator.RefreshAsync(MaterialKind.Changes, 2032);
        Assert.True(result.Parsed); Assert.True(result.Reanalyzed); Assert.Single((await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes"))!.Changes!);
        Tamper(_root, "", "original", "content");
        Assert.Contains("原本", (await coordinator.ReparseAsync(MaterialKind.Changes, 2032)).Error);
        Assert.Single((await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes"))!.Changes!);
    }
    [Fact]
    public async Task NullRowInCachedAnalysisIsRebuiltFromTheWorkbook()
    {
        await using var store = new SchoolDataStore(_root, _protector);
        var (coordinator, _) = await Changes(store); var lease = await store.BeginAsync();
        var saved = (await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes"))!;
        await store.WriteAsync(lease, "analysis.Changes", saved with { Changes = [null!] });
        Assert.True((await coordinator.RefreshAsync(MaterialKind.Changes, 2032)).Reanalyzed);
        Assert.NotNull(Assert.Single((await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes"))!.Changes!));
    }

    [Fact]
    public async Task UnexpectedParserFailureBelongsToThatFileOnly()
    {
        await using var store = new SchoolDataStore(_root, _protector); var (coordinator, path) = await Changes(store); var lease = await store.BeginAsync();
        var saved = (await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes"))!;
        coordinator = new MaterialCoordinator(store, new(new FakeIdentity()))
        {
            ResolveChanges = (_, _, _) => throw new InvalidOperationException("fictional parser failure")
        };
        await File.WriteAllBytesAsync(path, XlsxChangeReaderTests.ContentWorkbook("変更", "架空備考A", edit: sheet =>
        {
            System.Xml.Linq.XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            sheet.Descendants(ns + "c").Single(cell => (string?)cell.Attribute("r") == "B2").Descendants(ns + "t").Single().Value = "全";
        }));
        var result = await coordinator.RefreshAsync(MaterialKind.Changes, 2032);
        Assert.False(result.Parsed); Assert.Contains("解析できませんでした", result.Error);
        var attempt = await store.ReadAsync<MaterialAttempt>(lease, "attempt.Changes");
        Assert.Equal((result.Error, MaterialCoordinator.ParserVersion(MaterialKind.Changes)), (attempt!.Failure, attempt.ParserVersion));
        Assert.Equal(DataCodec.Encode(saved), DataCodec.Encode(await store.ReadAsync<MaterialAnalysis>(lease, "analysis.Changes")));
    }

    private sealed class Sink : INotificationSink
    {
        public HashSet<string> Failing = []; public List<string> Sent = [], Cleared = [];
        private void Check(string kind) { if (Failing.Contains(kind)) throw new InvalidOperationException("Fictional Windows failure."); }
        public Task<bool> IsAllowedAsync(CancellationToken token) => Task.FromResult(true);
        public Task<bool> ContainsAsync(string kind, string fingerprint, CancellationToken token) => Task.FromResult(false);
        public Task<bool> ShowAsync(string kind, string fingerprint, int count, ScheduleNotice target, CancellationToken token) { Check(kind); Sent.Add(kind); return Task.FromResult(true); }
        public Task ClearAsync(CancellationToken token) => Task.CompletedTask;
        public Task ClearKindAsync(string kind, CancellationToken token) { Check(kind); Cleared.Add(kind); return Task.CompletedTask; }
    }
    private static readonly DateOnly Today = SchoolDate.InJapan(DateTimeOffset.UtcNow);
    private static readonly UserPreferences Settings = new() { SelectedClasses = ["3_IT"], NotifyChanges = true, NotifySpecials = true };
    private static ScheduleData Data(string subject) => new(Changes: [new(Today.Iso(), "3_IT", "1", "架空科目", subject, "", "", "", "架空原文", "")]);
    private static Dictionary<MaterialKind, string> Digests(string digest) => new() { [MaterialKind.Exam] = digest, [MaterialKind.ExamReturn] = digest };

    [Fact]
    public async Task DamagedNotificationBaselineIsRebuiltSilentlyAndNotifiesTheNextChange()
    {
        await using var store = new SchoolDataStore(_root, _protector); var sink = new Sink(); var notifications = new NotificationCoordinator(store, sink);
        await notifications.CheckAsync(Data("架空A"), Digests("fake-a"), Settings, Today);
        Tamper(_root, "notifications");
        await notifications.CheckAsync(Data("架空B"), Digests("fake-b"), Settings, Today); Assert.Empty(sink.Sent);
        Assert.Equal(1, Count("SELECT count(*) FROM entry WHERE key LIKE 'damaged.notifications.%'"));
        await notifications.CheckAsync(Data("架空C"), Digests("fake-c"), Settings, Today);
        Assert.Equal(["changes", "exam", "examReturn"], sink.Sent.Order());
    }
    [Fact]
    public async Task OneFailingKindStaysPendingWithoutStoppingOrRepeatingTheOthers()
    {
        await using var store = new SchoolDataStore(_root, _protector); var sink = new Sink { Failing = ["changes"] }; var notifications = new NotificationCoordinator(store, sink);
        await notifications.CheckAsync(Data("架空A"), Digests("fake-a"), Settings, Today);
        await Assert.ThrowsAsync<InvalidOperationException>(() => notifications.CheckAsync(Data("架空B"), Digests("fake-b"), Settings, Today));
        Assert.Equal(["exam", "examReturn"], sink.Sent.Order());
        Assert.Equal("changes", Assert.Single((await store.ReadAsync<NotificationBaseline>(await store.BeginAsync(), "notifications"))!.Pending!).Key);
        sink.Failing = []; sink.Sent.Clear();
        await notifications.CheckAsync(Data("架空B"), Digests("fake-b"), Settings, Today); Assert.Equal(["changes"], sink.Sent);
        // Turning one kind off can fail in Windows as well.
        sink.Failing = ["changes"]; sink.Sent.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(() => notifications.CheckAsync(Data("架空B"), Digests("fake-c"), Settings with { NotifyChanges = false }, Today));
        Assert.Equal(["exam", "examReturn"], sink.Sent.Order());
    }

    [Fact]
    public async Task AcceptedLinksCanBeReadAgainEvenWhenTheirSavedFormExceedsTheResponseLimit()
    {
        var links = Enumerable.Range(0, 800).Select(i => new LinkItem("fictional-" + i, "fictional", "架空リンク", "https://example.invalid/", i == 0 ? "fictional-new-color" : "teal",
            true, 0, false, 0, [], string.Concat(Enumerable.Repeat("架<", 600)))).ToArray();
        var list = new LinksPayload("v1", "sha256-" + new string('a', 64), [new("fictional", "架空カテゴリ", 0, links)]);
        var response = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(list, new System.Text.Json.JsonSerializerOptions(DataCodec.Options) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        Assert.InRange(response.Length, 1, 3_000_000); Assert.True(DataCodec.Encode(list).Length > 3_000_000);
        await using var store = new SchoolDataStore(_root, _protector); var lease = await store.BeginAsync();
        await store.WriteAsync(lease, "api.links", new SavedLinks(ApiPayloads.Links(response), "\"fictional\"", DateTimeOffset.UtcNow, new('A', 43)));
        using var http = new HttpClient(); var updater = new SharedDataUpdater(new(http, new("https://example.invalid/")), store);
        Assert.Equal(800, (await updater.LoadLinksAsync(lease, DataSet.Campus))!.Payload.Items.Count()); Assert.False(await updater.IsDamagedAsync(DataSet.Campus, lease));
        Assert.Throws<ApiException>(() => ApiPayloads.Links(new byte[3_000_001]));
    }
    [Fact]
    public async Task LargestAcceptedEventListCanBeSavedAndReadAgain()
    {
        var events = Enumerable.Range(0, 2000).Select(i => new IdentifiedEvent(("e" + i).PadRight(128, 'x'), new('<', 200), "行事（時間割変更）", [new("2032-04-01", "2032-04-01")])).ToArray();
        var payload = EventsPayload.WithIds(2032, new('a', 64), '"' + new string('<', 254) + '"', events);
        var response = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(payload, new System.Text.Json.JsonSerializerOptions(DataCodec.Options) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        Assert.InRange(response.Length, 1, 1_000_000);
        await new PublicEventsStore(_root).SaveAsync(new(DateTimeOffset.UtcNow, ApiPayloads.Events(response, 2032), '"' + new string('<', 254) + '"', "sha256-" + new string('a', 64)));
        Assert.Equal(2000, (await new PublicEventsStore(_root).LoadAsync(2032))!.Payload.IdentifiedEvents!.Count);
    }

    [Fact]
    public async Task DamagedSettingsAreKeptBesideTheNewOnesAndUnreadableOnesAreNeverReset()
    {
        var store = new PreferencesStore(_root); Directory.CreateDirectory(_root); var file = Path.Combine(_root, "preferences.json");
        Assert.False(await store.PreserveCorruptFileAndResetAsync());
        await store.SaveAsync(new() { FavoriteIds = ["fictional-link"] }); Assert.False(await store.PreserveCorruptFileAndResetAsync());
        await File.WriteAllTextAsync(file, "{fictional damage");
        Assert.True((await Assert.ThrowsAsync<PreferencesStore.ReadException>(() => store.LoadAsync())).Damaged);
        Assert.Equal("{fictional damage", await File.ReadAllTextAsync(file));
        Assert.True(await store.PreserveCorruptFileAndResetAsync());
        Assert.Equal("{fictional damage", await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(_root, "preferences-recovery-*.json"))));
        Assert.Empty((await store.LoadAsync()).FavoriteIds);
        File.Delete(file); Directory.CreateDirectory(file);
        Assert.False((await Assert.ThrowsAsync<PreferencesStore.ReadException>(() => store.LoadAsync())).Damaged);
        Assert.False((await Assert.ThrowsAsync<PreferencesStore.ReadException>(() => store.PreserveCorruptFileAndResetAsync())).Damaged);
        Assert.Single(Directory.GetFiles(_root, "preferences-recovery-*.json"));
    }

    private sealed class Server(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => answer(request, token); }
    /// <summary>Sends a byte now and then and never ends.</summary>
    private sealed class Trickle : Stream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) { await Task.Delay(20, token); buffer.Span[0] = (byte)' '; return 1; }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { } public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException(); public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
    private static async Task<string> Exchange(HttpClient http, CancellationToken token = default)
    { var attempt = OidcClient.CreateAttempt(); return await new OidcClient(http).ExchangeAsync(new(OidcClient.RedirectUri + "?code=fake-code&state=" + attempt.State), attempt, token); }

    [Theory]
    [InlineData("offline", ApiFailure.AuthenticationUnavailable)]
    [InlineData("503", ApiFailure.AuthenticationUnavailable)]
    [InlineData("429", ApiFailure.AuthenticationUnavailable)]
    [InlineData("400", ApiFailure.Authentication)]
    [InlineData("malformed", ApiFailure.Authentication)]
    [InlineData("jwks", ApiFailure.AuthenticationUnavailable)]
    public async Task SignInDistinguishesAnUnreachableServerFromARejectedAccount(string answer, ApiFailure expected)
    {
        using var http = new HttpClient(new Server((request, _) => answer switch
        {
            "offline" => throw new HttpRequestException("Fictional connection failure."),
            "malformed" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{") }),
            "jwks" when request.Method == HttpMethod.Post => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                "{\"expires_in\":300,\"scope\":\"openid mapping.read\",\"access_token\":\"fake-token\",\"token_type\":\"Bearer\",\"id_token\":\"fake\"}") }),
            "jwks" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)),
            _ => Task.FromResult(new HttpResponseMessage((HttpStatusCode)int.Parse(answer)))
        }));
        Assert.Equal(expected, (await Assert.ThrowsAsync<ApiException>(() => Exchange(http))).Failure);
    }
    [Fact]
    public async Task SignInEndsAtItsDeadlineWhileTheAnswerTricklesAndAUserCancelStaysACancel()
    {
        using var http = new HttpClient(new Server((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Trickle()) }))) { Timeout = TimeSpan.FromMilliseconds(300) };
        Assert.Equal(ApiFailure.AuthenticationUnavailable, (await Assert.ThrowsAsync<ApiException>(() => Exchange(http)).WaitAsync(TimeSpan.FromSeconds(20))).Failure);
        using var slow = new HttpClient(new Server((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Trickle()) })));
        using var user = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Exchange(slow, user.Token)).WaitAsync(TimeSpan.FromSeconds(20));
    }
    [Fact]
    public void BrowserAnswerAccessDeniedIsACancelAndForgedAnswersAreIgnored()
    {
        var attempt = OidcClient.CreateAttempt(); ApiFailure? Failure(string query) => OidcClient.CallbackFailure(new(OidcClient.RedirectUri + query), attempt);
        Assert.Equal(ApiFailure.SignInCancelled, Failure("?error=access_denied&state=" + attempt.State));
        Assert.Equal(ApiFailure.Authentication, Failure("?error=server_error&error_description=access_denied&state=" + attempt.State));
        Assert.Null(Failure("?error=access_denied&state=forged")); Assert.Null(Failure("?code=fake-code&state=" + attempt.State));
    }
}
