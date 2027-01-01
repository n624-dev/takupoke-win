using System.Net;
using System.Security.Cryptography;
using System.Text;
using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Storage;
using Xunit;

namespace Takupoke.Integration.Tests;

/// <summary>Answers like the v3 API for the departments it is given. Every subject and teacher is fictional.</summary>
internal sealed class DepartmentSyllabusServer
{
    internal sealed record Distribution(string Revision, int Year, string? Body = null);
    public readonly Dictionary<string, Distribution> Departments = [];
    public readonly List<string> Requests = [];
    public HttpStatusCode? Failure;
    /// <summary>Holds the requests of one department until they are cancelled or released.</summary>
    public (string Department, TaskCompletionSource Release)? Hold;
    public readonly TaskCompletionSource Held = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Publish(string department, char revision, int year, string name = "架空科目A") =>
        Departments[department] = new(new(revision, 43), year, Json(department, year, name));
    public static string Json(string department, int year, string name) => $$"""
        {"schemaVersion":3,"schoolId":1,"departmentId":"{{department}}","openingYear":{{year}},"fictionalField":1,"subjects":[{"subjectCode":"F1","linkParameter":"subject_code",
        "linkYear":{{year}},"name":"{{name}}","category":"架空区分","requirement":"","grades":[3],"teachers":["架空教員A"],"creditType":"","credits":1.5,"term":"","weeklyHours":"",
        "classFormat":"","overview":"架空概要","method":"","notes":"","textbook":"","goals":"","plan":[],"evaluation":{"columns":[],"rows":[]},"rubric":{"columns":[],"rows":[]},"fictionalField":[null]}]}
        """;

    public async Task<HttpResponseMessage> AnswerAsync(HttpRequestMessage request, CancellationToken token)
    {
        var path = request.RequestUri!.AbsolutePath;
        Assert.StartsWith("/v3/syllabus/", path); Assert.Null(request.Headers.Authorization);
        var parts = path["/v3/syllabus/".Length..].Split('/'); var checking = parts.Length == 2;
        lock (Requests) Requests.Add(string.Join('/', parts));
        if (Hold is { } hold && hold.Department == parts[0]) { Held.TrySetResult(); await hold.Release.Task.WaitAsync(token); }
        if (Failure is { } failure) return new(failure);
        if (!Departments.TryGetValue(parts[0], out var item)) return new(HttpStatusCode.NotFound) { Content = new StringContent("{}") };
        var same = checking && request.Headers.IfNoneMatch.SingleOrDefault()?.Tag == $"\"{item.Revision}\"";
        var response = new HttpResponseMessage(same ? HttpStatusCode.NotModified : HttpStatusCode.OK);
        response.Headers.Add("X-Syllabus-Year", item.Year.ToString());
        if (checking) { response.Headers.ETag = new($"\"{item.Revision}\""); return response; }
        response.Headers.ETag = new("\"" + new string('0', 64) + "\""); response.Headers.Add("X-Syllabus-Revision", item.Revision);
        response.Content = new StringContent(item.Body!, Encoding.UTF8, "application/json");
        return response;
    }
    public string[] Take() { lock (Requests) { var taken = Requests.ToArray(); Requests.Clear(); return taken; } }
}

public sealed class DepartmentSyllabusUpdaterTests
{
    private sealed class Protector : IKeyProtector, IDisposable
    {
        private readonly EnvelopeCipher _cipher = new(RandomNumberGenerator.GetBytes(32));
        public byte[] Protect(byte[] key) => _cipher.Encrypt(key, "fictional-platform-key");
        public byte[] Unprotect(byte[] bytes) => _cipher.Decrypt(bytes, "fictional-platform-key");
        public void Dispose() => _cipher.Dispose();
    }
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.Parse("2032-04-05T08:00:00+09:00");
        public override DateTimeOffset GetUtcNow() => Now;
        public override long GetTimestamp() => Now.UtcTicks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }
    private sealed class Handler(DepartmentSyllabusServer server) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => server.AnswerAsync(request, token);
    }
    private sealed class Fixture : IAsyncDisposable
    {
        public readonly string Root = Path.Combine(Path.GetTempPath(), "takupoke-department-tests-" + Guid.NewGuid().ToString("N"));
        public readonly DepartmentSyllabusServer Server = new();
        public readonly Clock Clock = new();
        private readonly Protector _protector = new();
        private readonly HttpClient _http;
        public SchoolDataStore Store;
        public DepartmentSyllabusUpdater Updater;
        public string Setting = "37";
        public string[] Classes = ["3_IT"];
        public Fixture() { _http = new(new Handler(Server)); (Store, Updater) = Open(); }
        private (SchoolDataStore, DepartmentSyllabusUpdater) Open()
        {
            var store = new SchoolDataStore(Root, _protector, Clock);
            return (store, new(new(_http, new("https://example.invalid/"), Clock), store, Clock));
        }
        public SyllabusScope Scope() => new(Setting, Classes, SchoolDate.InJapan(Clock.Now).SchoolYear());
        public Task<DepartmentSyllabusCheck?> Refresh(bool force = false) => Updater.RefreshAsync(Scope, force);
        public async Task Restart() { await Store.DisposeAsync(); (Store, Updater) = Open(); await Updater.LoadAsync(await Store.BeginAsync()); }
        public string? Shown => Updater.Library is { } library && library.Belongs(Scope().DepartmentId, Scope().SchoolYear) ? library.Entries[0].Subject.Name : null;
        public async ValueTask DisposeAsync()
        {
            await Store.DisposeAsync(); _http.Dispose(); _protector.Dispose();
            if (Directory.Exists(Root)) Directory.Delete(Root, true);
        }
    }

    [Fact]
    public async Task TheTextIsObtainedOnlyWhenTheRevisionOfThisYearDiffers()
    {
        await using var f = new Fixture(); f.Server.Publish("37", 'A', 2032); f.Server.Publish("51", 'A', 2032);
        Assert.True((await f.Refresh())!.Updated); Assert.Equal(["37/revision", "37"], f.Server.Take());
        var subject = f.Updater.Library!.Entries[0].Subject;
        Assert.Equal(1.5, subject.Credits); Assert.Null(subject.AlteredFields); Assert.Equal("架空概要", subject.Overview);
        Assert.Null(await f.Refresh()); Assert.Empty(f.Server.Take());
        f.Clock.Now = f.Clock.Now.AddSeconds(299); Assert.Null(await f.Refresh()); Assert.Empty(f.Server.Take());
        f.Clock.Now = f.Clock.Now.AddSeconds(1); Assert.True(await f.Refresh() is { Updated: false, Failure: null } same && same.CheckedAt == f.Clock.Now); Assert.Equal(["37/revision"], f.Server.Take());
        f.Server.Publish("37", 'B', 2032, "FictionalB"); Assert.True((await f.Refresh(force: true))!.Updated); Assert.Equal("FictionalB", f.Shown);
        // Only encrypted data reaches the disk.
        foreach (var file in Directory.EnumerateFiles(f.Root, "*", SearchOption.AllDirectories))
            Assert.DoesNotContain("FictionalB", Encoding.UTF8.GetString(await File.ReadAllBytesAsync(file)));
    }

    [Fact]
    public async Task AnotherSchoolYearIsNeverUsed()
    {
        await using var f = new Fixture(); f.Server.Publish("37", 'A', 2031);
        Assert.True(await f.Refresh() is { Updated: false, Failure: null }); Assert.Equal(["37/revision"], f.Server.Take()); Assert.Null(f.Updater.Library);
        // It is not a failure, so the next automatic check waits for five minutes.
        f.Clock.Now = f.Clock.Now.AddSeconds(299); Assert.Null(await f.Refresh());
        f.Clock.Now = f.Clock.Now.AddSeconds(1); f.Server.Publish("37", 'B', 2032); Assert.True((await f.Refresh())!.Updated);
        // A body that is for another year than its revision said is refused, and the previous one stays.
        f.Server.Departments["37"] = new(new('C', 43), 2032, DepartmentSyllabusServer.Json("37", 2031, "架空科目C"));
        Assert.Equal(ApiFailure.InvalidResponse, (await f.Refresh(force: true))!.Failure); Assert.Equal("架空科目A", f.Shown);
        f.Server.Departments["37"] = new(new('C', 43), 2032, DepartmentSyllabusServer.Json("51", 2032, "架空科目C"));
        Assert.Equal(ApiFailure.InvalidResponse, (await f.Refresh(force: true))!.Failure); Assert.Equal("架空科目A", f.Shown);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    [InlineData(HttpStatusCode.Forbidden, true)]
    [InlineData(HttpStatusCode.NotFound, false)]
    public async Task FailuresAndNothingDistributedKeepTheSavedData(HttpStatusCode status, bool failed)
    {
        await using var f = new Fixture(); f.Server.Publish("37", 'A', 2032); await f.Refresh();
        var confirmed = f.Clock.Now; f.Clock.Now = f.Clock.Now.AddMinutes(10); f.Server.Failure = status;
        var check = (await f.Refresh())!; Assert.Equal(failed ? ApiFailure.Unavailable : (ApiFailure?)null, check.Failure); Assert.Equal(confirmed, check.CheckedAt); Assert.Equal("架空科目A", f.Shown);
        // After a restart the saved data and the last check stand until the next one.
        await f.Restart(); Assert.Equal("架空科目A", f.Shown); Assert.Equal((check.Failure, check.CheckedAt), (f.Updater.LastCheck!.Failure, f.Updater.LastCheck.CheckedAt));
        await f.Refresh(force: true); f.Server.Take();
        f.Clock.Now = f.Clock.Now.AddSeconds(59); await f.Refresh(); Assert.Empty(f.Server.Take());
        f.Clock.Now = f.Clock.Now.AddSeconds(1); await f.Refresh(); Assert.Equal(failed ? 1 : 0, f.Server.Take().Length);
    }

    [Fact]
    public async Task AChangedDepartmentIsCheckedAtOnceAndReplacesTheSavedOne()
    {
        await using var f = new Fixture(); f.Server.Publish("37", 'A', 2032); f.Server.Publish("51", 'A', 2032, "架空科目B");
        await f.Refresh(); f.Server.Take();
        f.Setting = "50"; Assert.Null(f.Shown); Assert.True(await f.Refresh() is { Failure: null }); Assert.Equal(["50/revision"], f.Server.Take()); Assert.Null(f.Shown);
        f.Setting = "37"; Assert.Equal("架空科目A", f.Shown);
        // The class decides once the setting is cleared. The equal revision of another department is not mistaken for it.
        f.Setting = ""; Assert.True((await f.Refresh())!.Updated); Assert.Equal(["51/revision", "51"], f.Server.Take()); Assert.Equal("架空科目B", f.Shown);
        await f.Restart(); f.Setting = "37"; Assert.Null(f.Shown); f.Setting = ""; Assert.Equal("架空科目B", f.Shown);
    }

    [Fact]
    public async Task AChangedDepartmentDoesNotWaitForTheRequestBefore()
    {
        await using var f = new Fixture(); f.Server.Publish("37", 'A', 2032); f.Server.Publish("51", 'A', 2032, "架空科目B");
        f.Server.Hold = ("37", new(TaskCreationOptions.RunContinuationsAsynchronously));
        var before = f.Refresh(); await f.Server.Held.Task.WaitAsync(TimeSpan.FromSeconds(10));
        f.Setting = "51"; Assert.True((await f.Refresh().WaitAsync(TimeSpan.FromSeconds(10)))!.Updated);
        Assert.Null(await before); Assert.Equal("架空科目B", f.Shown);
        // The app's own cancellation is not hidden.
        f.Setting = "37"; using var stop = new CancellationTokenSource(); var stopped = f.Updater.RefreshAsync(f.Scope, true, stop.Token);
        stop.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stopped);
    }

    [Fact]
    public async Task WithoutADepartmentOnlyTheRevisionIsAsked()
    {
        await using var f = new Fixture { Setting = "", Classes = ["1_2"] }; f.Server.Failure = HttpStatusCode.ServiceUnavailable;
        Assert.True(await f.Refresh() is { Distributed: false, Failure: null }); Assert.Equal(["49/revision"], f.Server.Take());
        f.Clock.Now = f.Clock.Now.AddSeconds(60); f.Server.Failure = null; f.Server.Publish("49", 'A', 2031); Assert.False((await f.Refresh())!.Distributed);
        f.Server.Publish("49", 'B', 2032); Assert.True((await f.Refresh(force: true))!.Distributed);
        Assert.Equal(["49/revision", "49/revision"], f.Server.Take()); Assert.Null(f.Updater.Library);
        f.Server.Failure = HttpStatusCode.ServiceUnavailable; Assert.True(await f.Refresh(force: true) is { Distributed: true, Failure: null });
    }

    [Fact]
    public async Task UnreadableSavedDataIsReplacedWithoutTouchingTheRest()
    {
        await using var f = new Fixture(); f.Server.Publish("37", 'A', 2032); await f.Refresh();
        var lease = await f.Store.BeginAsync(); await f.Store.WriteAsync(lease, "api.syllabus", "fictional other data");
        await f.Store.WriteAsync(lease, DepartmentSyllabusUpdater.DataKey, new { revision = new string('A', 43), fetchedAt = f.Clock.Now, data = new { schemaVersion = 4 } });
        await f.Restart(); Assert.True(f.Updater.Damaged); Assert.Null(f.Shown);
        f.Server.Take(); Assert.True((await f.Refresh())!.Updated); Assert.Equal(["37/revision", "37"], f.Server.Take());
        Assert.False(f.Updater.Damaged); Assert.Equal("架空科目A", f.Shown);
        Assert.Equal("fictional other data", await f.Store.ReadAsync<string>(await f.Store.BeginAsync(), "api.syllabus"));
    }

    [Theory]
    [InlineData("2032-09-30T23:59:00+09:00", "2032-10-01T00:00:00+09:00")]
    [InlineData("2033-03-31T23:59:00+09:00", "2033-04-01T00:00:00+09:00")]
    public async Task TheSavedSyllabusEndsWithEachHalfYear(string last, string next)
    {
        await using var f = new Fixture(); f.Clock.Now = DateTimeOffset.Parse(last); f.Server.Publish("37", 'A', 2032);
        f.Store.RetentionChanged += f.Updater.Clear;
        await f.Refresh(); Assert.NotNull(f.Shown); f.Server.Take();
        f.Clock.Now = DateTimeOffset.Parse(next); var check = await f.Refresh();
        Assert.Equal(next.StartsWith("2032", StringComparison.Ordinal), check!.Updated);
        Assert.Equal(check.Updated ? new[] { "37/revision", "37" } : new[] { "37/revision" }, f.Server.Take());
        if (!check.Updated) Assert.Null(await f.Store.ReadAsync<SavedDepartmentSyllabus>(await f.Store.BeginAsync(), DepartmentSyllabusUpdater.DataKey));
    }

    [Fact]
    public async Task ALockedOrClearedStoreForgetsTheDataInMemory()
    {
        await using var f = new Fixture(); f.Server.Publish("37", 'A', 2032); await f.Refresh();
        f.Updater.Clear(); Assert.Null(f.Updater.Library); Assert.Null(f.Updater.LastCheck);
        await f.Updater.LoadAsync(await f.Store.BeginAsync()); Assert.Equal("架空科目A", f.Shown);
        f.Server.Hold = ("37", new(TaskCreationOptions.RunContinuationsAsynchronously)); var running = f.Refresh(force: true);
        await f.Server.Held.Task.WaitAsync(TimeSpan.FromSeconds(10)); f.Updater.Clear(); f.Server.Hold.Value.Release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running); Assert.Null(f.Updater.Library);
    }
}
