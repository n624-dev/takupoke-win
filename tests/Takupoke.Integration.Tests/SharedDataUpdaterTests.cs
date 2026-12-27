using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Storage;
using Xunit;

namespace Takupoke.Integration.Tests;

public sealed class SharedDataUpdaterTests
{
    [Fact]
    public async Task LinksThatFailDecryptionAreReportedAsDamagedAndNotAsNeverDownloaded()
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-update-tests-" + Guid.NewGuid().ToString("N"));
        using var protector = new Protector();
        try
        {
            await using var store = new SchoolDataStore(root, protector);
            var lease = await store.BeginAsync(); await store.WriteAsync(lease, "api.links", "fictional format");
            await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                { DataSource = Path.Combine(root, "school", "school.sqlite"), Pooling = false }.ToString()))
            {
                await connection.OpenAsync();
                using var command = connection.CreateCommand();
                command.CommandText = "UPDATE entry SET payload = $bytes WHERE key = 'api.links'";
                var tampered = new byte[64]; tampered[0] = 1; // Keep the envelope version; fail AES authentication.
                command.Parameters.AddWithValue("$bytes", tampered); await command.ExecuteNonQueryAsync();
            }
            var handler = new Handler(); using var http = new HttpClient(handler);
            var updater = new SharedDataUpdater(new(http, new("https://example.invalid/")), store);
            Assert.Null(await updater.LoadLinksAsync(lease));
            Assert.True(await updater.IsDamagedAsync(DataSet.Links, lease));
            Assert.False(await updater.IsDamagedAsync(DataSet.Times, lease));
            Assert.True((await updater.CheckDetailedAsync(DataSet.Links)).Revisions[DataSet.Links].Changed);
            // A failed download leaves the damage visible; a saved one ends it.
            Assert.Equal(ApiFailure.Unavailable, (await updater.UpdateAsync(_ => Task.FromResult("fake-token"))).Single(r => r.Kind == DataSet.Links).Failure);
            Assert.True(await updater.IsDamagedAsync(DataSet.Links, lease));
            handler.ValidLinksDownload = true;
            Assert.True((await updater.UpdateAsync(_ => Task.FromResult("fake-token"))).Single(r => r.Kind == DataSet.Links).Updated);
            Assert.False(await updater.IsDamagedAsync(DataSet.Links, lease)); Assert.NotNull(await updater.LoadLinksAsync(lease));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("\"fictional incompatible links\"")]
    [InlineData("{\"revision\":\"invalid\",\"payload\":{}}")]
    [InlineData("{\"revision\":\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\",\"apiETag\":\"\\\"fictional\\\"\",\"payload\":{}}")]
    public async Task InvalidLinksCacheDoesNotBlockChecksOrAuthenticatedReplacement(string json)
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-update-tests-" + Guid.NewGuid().ToString("N"));
        using var protector = new Protector();
        try
        {
            await using var store = new SchoolDataStore(root, protector);
            var lease = await store.BeginAsync();
            var corrupt = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(json);
            await store.WriteAsync(lease, "api.links", corrupt);
            var handler = new Handler { ValidLinksDownload = true }; using var http = new HttpClient(handler);
            var updater = new SharedDataUpdater(new(http, new("https://example.invalid/")), store);
            var check = await updater.CheckDetailedAsync(DataSet.Links);
            Assert.True(check.Revisions[DataSet.Links].Changed);
            Assert.Equal(DataCodec.Encode(corrupt), DataCodec.Encode(await store.ReadAsync<System.Text.Json.JsonElement>(lease, "api.links")));
            await Assert.ThrowsAsync<OperationCanceledException>(() => updater.UpdateAsync(_ => throw new OperationCanceledException()));
            Assert.Equal(DataCodec.Encode(corrupt), DataCodec.Encode(await store.ReadAsync<System.Text.Json.JsonElement>(lease, "api.links")));
            var result = await updater.UpdateAsync(_ => Task.FromResult("fake-token"));
            Assert.True(result.Single(r => r.Kind == DataSet.Links).Updated);
            var saved = await store.ReadAsync<SavedLinks>(lease, "api.links");
            Assert.Equal(Revision, saved!.Revision);
            Assert.Equal("架空カテゴリ", saved.Payload.Validated().Categories.Single().Label);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("\"fictional invalid cache\"")]
    [InlineData("{\"revision\":\"invalid\",\"data\":{\"schemaVersion\":1,\"days\":[]}}")]
    [InlineData("{\"revision\":\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\",\"data\":{\"schemaVersion\":2,\"days\":[]}}")]
    [InlineData("{\"revision\":\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\",\"data\":{\"schemaVersion\":1,\"days\":null}}")]
    public async Task CorruptTimeCacheCanBeReplacedAfterAuthentication(string json)
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-update-tests-" + Guid.NewGuid().ToString("N"));
        using var protector = new Protector();
        try
        {
            await using var store = new SchoolDataStore(root, protector);
            var lease = await store.BeginAsync();
            var corrupt = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(json);
            await store.WriteAsync(lease, "api.times", corrupt);
            var handler = new Handler(); using var http = new HttpClient(handler);
            var updater = new SharedDataUpdater(new(http, new("https://example.invalid/")), store);
            Assert.Null(await updater.LoadTimesAsync(lease));
            var check = await updater.CheckDetailedAsync(DataSet.Times);
            Assert.True(check.Revisions[DataSet.Times].Changed);
            Assert.Equal(corrupt.GetRawText(), (await store.ReadAsync<System.Text.Json.JsonElement>(lease, "api.times")).GetRawText());
            await Assert.ThrowsAsync<OperationCanceledException>(() => updater.UpdateAsync(_ => throw new OperationCanceledException()));
            Assert.Equal(corrupt.GetRawText(), (await store.ReadAsync<System.Text.Json.JsonElement>(lease, "api.times")).GetRawText());
            var result = await updater.UpdateAsync(_ => Task.FromResult("fake-token"));
            Assert.True(result.Single(r => r.Kind == DataSet.Times).Updated);
            Assert.Equal(Revision, (await updater.LoadTimesAsync(lease))!.Revision);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task FailedTimeRequestPreservesCorruptCacheAndDatabaseFailuresStillStop()
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-update-tests-" + Guid.NewGuid().ToString("N"));
        using var protector = new Protector();
        try
        {
            await using var store = new SchoolDataStore(root, protector); var lease = await store.BeginAsync();
            await store.WriteAsync(lease, "api.times", "fictional corrupt cache");
            var handler = new Handler { FailedRevision = DataSet.Times }; using var http = new HttpClient(handler);
            var updater = new SharedDataUpdater(new(http, new("https://example.invalid/")), store);
            var result = await updater.UpdateAsync(_ => Task.FromResult("fake-token"));
            Assert.False(result.Single(r => r.Kind == DataSet.Times).Updated);
            Assert.Equal("fictional corrupt cache", await store.ReadAsync<string>(lease, "api.times"));
            handler.FailedRevision = null; handler.FailTimesDownload = true;
            result = await updater.UpdateAsync(_ => Task.FromResult("fake-token"));
            Assert.False(result.Single(r => r.Kind == DataSet.Times).Updated);
            Assert.Equal("fictional corrupt cache", await store.ReadAsync<string>(lease, "api.times"));
            handler.FailTimesDownload = false;
            using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                { DataSource = Path.Combine(root, "school", "school.sqlite"), Pooling = false }.ToString()))
            {
                await connection.OpenAsync();
                using var command = connection.CreateCommand();
                command.CommandText = "CREATE TRIGGER fictional_save_failure BEFORE UPDATE ON entry WHEN NEW.key='api.times' BEGIN SELECT RAISE(ABORT, 'fictional write failure'); END;";
                await command.ExecuteNonQueryAsync();
            }
            result = await updater.UpdateAsync(_ => Task.FromResult("fake-token"));
            Assert.Equal(ApiFailure.Storage, result.Single(r => r.Kind == DataSet.Times).Failure);
            Assert.False(result.Single(r => r.Kind == DataSet.Times).Updated);
            Assert.Equal("fictional corrupt cache", await store.ReadAsync<string>(lease, "api.times"));
            await File.WriteAllTextAsync(Path.Combine(root, "school", "school.sqlite"), "fictional damaged database");
            await Assert.ThrowsAnyAsync<Exception>(() => updater.LoadTimesAsync(lease));
            Assert.Equal("fictional damaged database", await File.ReadAllTextAsync(Path.Combine(root, "school", "school.sqlite")));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private const string Revision = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private sealed class Protector : IKeyProtector, IDisposable
    {
        private readonly EnvelopeCipher _cipher = new(RandomNumberGenerator.GetBytes(32));
        public byte[] Protect(byte[] key) => _cipher.Encrypt(key, "fake-key");
        public byte[] Unprotect(byte[] bytes) => _cipher.Decrypt(bytes, "fake-key");
        public void Dispose() => _cipher.Dispose();
    }
    private sealed class Handler : HttpMessageHandler
    {
        public DataSet? FailedRevision { get; set; }
        public bool FailTimesDownload { get; set; }
        public bool ValidLinksDownload { get; set; }
        public CancellationTokenSource? CancelRevision { get; set; }
        public List<string> RevisionPaths { get; } = [];
        public int PublicRequests { get; private set; }
        public int AuthenticatedRequests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("example.invalid", request.RequestUri!.Host);
            var path = request.RequestUri.AbsolutePath;
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") };
            if (path.EndsWith("-revision", StringComparison.Ordinal))
            {
                Assert.Null(request.Headers.Authorization); PublicRequests++;
                RevisionPaths.Add(path);
                if (CancelRevision is { } cancellation) { cancellation.Cancel(); throw new OperationCanceledException(token); }
                if (FailedRevision is { } failed && path == "/" + ApiClient.RevisionPath(failed)) response.StatusCode = HttpStatusCode.ServiceUnavailable;
                response.Headers.ETag = new('"' + Revision + '"');
            }
            else
            {
                Assert.Equal("fake-token", request.Headers.Authorization?.Parameter); AuthenticatedRequests++;
                if (path == "/links")
                {
                    if (!ValidLinksDownload) response.StatusCode = HttpStatusCode.ServiceUnavailable;
                    else
                    {
                        response.Content = new StringContent("{\"version\":\"v1\",\"linksVersion\":\"sha256-" + new string('a', 64) + "\",\"categories\":[{\"id\":\"fictional\",\"label\":\"架空カテゴリ\",\"sortOrder\":0,\"buttons\":[]}]}", Encoding.UTF8, "application/json");
                        response.Headers.TryAddWithoutValidation("X-Links-Revision", Revision);
                        response.Headers.ETag = new("\"fake-links\"");
                    }
                }
                else if (path == "/timetable-times")
                {
                    if (FailTimesDownload) response.StatusCode = HttpStatusCode.ServiceUnavailable;
                    response.Content = new StringContent("{\"schemaVersion\":1,\"days\":[]}", Encoding.UTF8, "application/json");
                    response.Headers.TryAddWithoutValidation("X-Timetable-Times-Revision", Revision);
                    response.Headers.ETag = new("\"fake-times\"");
                }
                else if (path == "/syllabus")
                {
                    response.Content = new StringContent("{\"schemaVersion\":1,\"schoolId\":39,\"departments\":[{\"departmentId\":\"37\",\"openingYear\":2032,\"subjects\":[{\"subjectCode\":\"fake-1\",\"linkParameter\":\"subject_code\",\"name\":\"架空科目A\",\"category\":\"専門\",\"requirement\":\"必修\",\"grades\":[3],\"quarters\":[\"1Q\"],\"linkYear\":2030}]}]}", Encoding.UTF8, "application/json");
                    response.Headers.TryAddWithoutValidation("X-Syllabus-Revision", Revision);
                }
                else
                {
                    response.Content = new ByteArrayContent(ApiClientTests.MappingZip());
                    response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
                    response.Headers.TryAddWithoutValidation("X-Mapping-Version", "fake-v1");
                    response.Headers.TryAddWithoutValidation("X-Mapping-Revision", Revision);
                    response.Headers.ETag = new("\"fake-mapping\"");
                }
            }
            return Task.FromResult(response);
        }
    }
    [Fact]
    public async Task SingleAuthenticationAndFailureOfOneDatasetDoesNotRollBackOthers()
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-update-tests-" + Guid.NewGuid().ToString("N"));
        using var protector = new Protector();
        try
        {
            await using var store = new SchoolDataStore(root, protector);
            var handler = new Handler(); using var http = new HttpClient(handler);
            var updater = new SharedDataUpdater(new(http, new("https://example.invalid/")), store);
            var authentications = 0;
            Assert.Equal(4, (await updater.CheckAsync()).Count);
            Assert.Equal(0, authentications);
            var result = await updater.UpdateAsync(_ => { authentications++; return Task.FromResult("fake-token"); });
            Assert.Equal(1, authentications);
            Assert.False(result.Single(r => r.Kind == DataSet.Links).Updated);
            Assert.True(result.Single(r => r.Kind == DataSet.Mapping).Updated);
            Assert.True(result.Single(r => r.Kind == DataSet.Times).Updated);
            Assert.True(result.Single(r => r.Kind == DataSet.Syllabus).Updated);
            var lease = await store.BeginAsync();
            Assert.NotNull(await store.ReadAsync<SavedMapping>(lease, "api.mapping"));
            Assert.NotNull(await store.ReadAsync<SavedTimes>(lease, "api.times"));
            Assert.Null(await store.ReadAsync<SavedLinks>(lease, "api.links"));
            Assert.Equal("架空科目A", (await updater.LoadSyllabusAsync(lease))!.Data.Departments[0].Subjects[0].Name);
            Assert.Equal(4, handler.AuthenticatedRequests);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [Fact]
    public async Task AuthenticationCancellationLeavesPreviouslySavedDataUntouched()
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-update-tests-" + Guid.NewGuid().ToString("N"));
        using var protector = new Protector();
        try
        {
            await using var store = new SchoolDataStore(root, protector);
            var lease = await store.BeginAsync();
            var saved = new SavedTimes(Revision, DateTimeOffset.UtcNow, new(1, []));
            await store.WriteAsync(lease, "api.times", saved);
            var handler = new Handler(); using var http = new HttpClient(handler);
            var updater = new SharedDataUpdater(new(http, new("https://example.invalid/")), store);
            await Assert.ThrowsAsync<OperationCanceledException>(() => updater.UpdateAsync(_ => throw new OperationCanceledException()));
            Assert.Equal(saved.Revision, (await store.ReadAsync<SavedTimes>(lease, "api.times"))!.Revision);
            Assert.Equal(0, handler.AuthenticatedRequests);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [Fact]
    public async Task CurrentRevisionsRequireNeitherAuthenticationNorDownloads()
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-update-tests-" + Guid.NewGuid().ToString("N"));
        using var protector = new Protector();
        try
        {
            await using var store = new SchoolDataStore(root, protector); var lease = await store.BeginAsync();
            await store.WriteAsync(lease, "api.links", new SavedLinks(new("v1", "sha256-" + new string('a', 64), [new("fake-category", "架空カテゴリ", 0, [])]), "\"fake-links\"", DateTimeOffset.UtcNow, Revision));
            await store.WriteAsync(lease, "api.mapping", new SavedMapping(Revision, "fake-v1", 1, "\"fake-mapping\"", new string('a', 64), "2032-04-01T00:00:00Z", DateTimeOffset.UtcNow, new([], [], [])));
            await store.WriteAsync(lease, "api.times", new SavedTimes(Revision, DateTimeOffset.UtcNow, new(1, [])));
            await store.WriteAsync(lease, "api.syllabus", new SavedSyllabus(Revision, DateTimeOffset.UtcNow, new(1, 39, [])));
            var handler = new Handler(); using var http = new HttpClient(handler);
            var updater = new SharedDataUpdater(new(http, new("https://example.invalid/")), store);
            var result = await updater.UpdateAsync(_ => throw new InvalidOperationException("Current data must not authenticate."));
            Assert.Equal(4, result.Count); Assert.All(result, item => { Assert.False(item.Updated); Assert.Null(item.Failure); });
            Assert.Equal(4, handler.PublicRequests); Assert.Equal(0, handler.AuthenticatedRequests);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task PublicFailureIsReportedIndependentlyAndRetryClearsOnlyItsFailure()
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-update-tests-" + Guid.NewGuid().ToString("N"));
        using var protector = new Protector();
        try
        {
            await using var store = new SchoolDataStore(root, protector);
            var handler = new Handler(); using var http = new HttpClient(handler);
            var updater = new SharedDataUpdater(new(http, new("https://example.invalid/")), store);
            var known = await updater.CheckDetailedAsync();
            Assert.Equal(4, known.Revisions.Count); Assert.Empty(known.Failures);

            handler.FailedRevision = DataSet.Links;
            var failed = await updater.CheckDetailedAsync();
            Assert.Equal(3, failed.Revisions.Count);
            Assert.Equal(ApiFailure.Unavailable, failed.Failures[DataSet.Links]);
            known = known.Merge(failed);
            Assert.True(known.Revisions[DataSet.Links].Changed);
            Assert.Equal(Revision, known.Revisions[DataSet.Links].Revision);

            handler.FailedRevision = DataSet.Mapping;
            known = known.Merge(await updater.CheckDetailedAsync(DataSet.Mapping));
            Assert.Equal(2, known.Failures.Count);
            handler.FailedRevision = null;
            handler.RevisionPaths.Clear();
            known = known.Merge(await updater.CheckDetailedAsync(DataSet.Links));
            Assert.Equal(["/links-revision"], handler.RevisionPaths);
            Assert.False(known.Failures.ContainsKey(DataSet.Links));
            Assert.Equal(ApiFailure.Unavailable, known.Failures[DataSet.Mapping]);
            Assert.Equal(4, known.Revisions.Count);
            Assert.Equal(0, handler.AuthenticatedRequests);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task PublicCheckCancellationPropagatesWithoutReplacingKnownState()
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-update-tests-" + Guid.NewGuid().ToString("N"));
        using var protector = new Protector();
        try
        {
            await using var store = new SchoolDataStore(root, protector);
            var handler = new Handler(); using var http = new HttpClient(handler);
            var updater = new SharedDataUpdater(new(http, new("https://example.invalid/")), store);
            var known = await updater.CheckDetailedAsync();
            using var cancellation = new CancellationTokenSource();
            handler.CancelRevision = cancellation;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updater.CheckDetailedAsync(cancellation.Token));
            Assert.Equal(4, known.Revisions.Count); Assert.Empty(known.Failures);
            handler.CancelRevision = null;
            Assert.Equal(4, (await updater.CheckDetailedAsync()).Revisions.Count);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }


    [Theory]
    [InlineData("\"fictional invalid mapping\"")]
    [InlineData("{\"revision\":\"invalid\",\"rules\":{\"subjects\":[],\"teachers\":[],\"rooms\":[]}}")]
    [InlineData("{\"revision\":\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\",\"schemaVersion\":2,\"rules\":null}")]
    public async Task CorruptMappingCanBeAuthenticatedAndReplacedWithoutPrematureDeletion(string json)
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-mapping-tests-" + Guid.NewGuid().ToString("N"));
        using var protector = new Protector();
        try
        {
            await using var store = new SchoolDataStore(root, protector); var lease = await store.BeginAsync();
            var corrupt = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(json);
            await store.WriteAsync(lease, "api.mapping", corrupt);
            using var http = new HttpClient(new Handler());
            var updater = new SharedDataUpdater(new(http, new("https://example.invalid/")), store);
            Assert.Null(await updater.LoadMappingAsync(lease));
            Assert.True((await updater.CheckDetailedAsync(DataSet.Mapping)).Revisions[DataSet.Mapping].Changed);
            await Assert.ThrowsAsync<OperationCanceledException>(() => updater.UpdateAsync(_ => throw new OperationCanceledException()));
            Assert.Equal(corrupt.GetRawText(), (await store.ReadAsync<System.Text.Json.JsonElement>(lease, "api.mapping")).GetRawText());
            Assert.True((await updater.UpdateAsync(_ => Task.FromResult("fake-token"))).Single(r => r.Kind == DataSet.Mapping).Updated);
            Assert.Equal(Revision, (await updater.LoadMappingAsync(lease))!.Revision);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }


    [Fact]
    public async Task NullTeacherContextClassInCacheDoesNotBlockAuthenticatedRepair()
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-mapping-tests-" + Guid.NewGuid().ToString("N"));
        using var protector = new Protector();
        try
        {
            await using var store = new SchoolDataStore(root, protector); var lease = await store.BeginAsync();
            var saved = ApiPayloads.Mapping(ApiClientTests.MappingZip(), "fake-v1", Revision, "\"fake-mapping\"", DateTimeOffset.UtcNow);
            var corrupt = saved with { Rules = saved.Rules with { TeacherContexts = [saved.Rules.TeacherContexts![0] with { ClassName = null! }] } };
            await store.WriteAsync(lease, "api.mapping", corrupt);
            using var http = new HttpClient(new Handler()); var updater = new SharedDataUpdater(new(http, new("https://example.invalid/")), store);
            Assert.Null(await updater.LoadMappingAsync(lease));
            Assert.Equal(DataCodec.Encode(corrupt), System.Text.Encoding.UTF8.GetBytes((await store.ReadAsync<System.Text.Json.JsonElement>(lease, "api.mapping")).GetRawText()));
            Assert.True((await updater.UpdateAsync(_ => Task.FromResult("fake-token"))).Single(r => r.Kind == DataSet.Mapping).Updated);
            Assert.NotNull(await updater.LoadMappingAsync(lease));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
