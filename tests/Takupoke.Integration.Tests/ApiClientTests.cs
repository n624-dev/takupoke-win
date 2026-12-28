using System.IO.Compression;
using System.Net;
using System.Text;
using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Storage;
using Xunit;

namespace Takupoke.Integration.Tests;

[CollectionDefinition("Request deadline timing", DisableParallelization = true)]
public sealed class ApiClientDeadlineCollection { }

[Collection("Request deadline timing")]
public sealed class ApiClientTests
{
    private const string Revision = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Assert.Equal("example.invalid", request.RequestUri!.Host);
            return Task.FromResult(send(request));
        }
    }
    private static HttpResponseMessage Response(HttpStatusCode status, string body = "", string type = "application/json", params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, type) };
        foreach (var pair in headers) response.Headers.TryAddWithoutValidation(pair.Name, pair.Value);
        return response;
    }
    private static ApiClient Client(HttpClient http, TimeProvider? clock = null) => new(http, new("https://example.invalid/"), clock);
    private sealed class WaitingHandler : HttpMessageHandler
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("example.invalid", request.RequestUri!.Host);
            Started.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException("The fake request must be cancelled.");
        }
    }
    private sealed class WaitingBodyStream : Stream
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        { Started.TrySetResult(); await Task.Delay(Timeout.Infinite, cancellationToken); return 0; }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
    [Theory]
    [InlineData("revision", false)]
    [InlineData("download", false)]
    [InlineData("events", false)]
    [InlineData("revision", true)]
    [InlineData("download", true)]
    [InlineData("events", true)]
    public async Task RequestDeadlineIncludesTheBodyAndKeepsUserCancellationDistinct(string kind, bool cancel)
    {
        using var body = new WaitingBodyStream();
        using var http = new HttpClient(new Handler(_ =>
        {
            var response = Response(HttpStatusCode.OK, "", "application/json", ("X-Links-Revision", Revision), ("ETag", "\"" + Revision + "\""));
            response.Content = new StreamContent(body);
            response.Content.Headers.ContentType = new("application/json");
            return response;
        })) { Timeout = TimeSpan.FromMilliseconds(cancel ? 3000 : 250) };
        using var cancellation = new CancellationTokenSource();
        var request = Request(Client(http), kind, cancellation.Token);
        try
        {
            await body.Started.Task.WaitAsync(TimeSpan.FromSeconds(1));
            if (cancel)
            {
                cancellation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request.WaitAsync(TimeSpan.FromSeconds(2)));
            }
            else
            {
                var failure = await Assert.ThrowsAsync<ApiException>(() => request.WaitAsync(TimeSpan.FromSeconds(2)));
                Assert.Equal(ApiFailure.Unavailable, failure.Failure);
            }
        }
        finally
        {
            cancellation.Cancel();
            try { await request; } catch (Exception error) when (error is ApiException or OperationCanceledException) { }
        }
    }
    private static Task Request(ApiClient client, string kind, CancellationToken token) => kind switch
    {
        "revision" => client.CheckRevisionAsync(DataSet.Links, null, token),
        "download" => client.DownloadLinksAsync(DataSet.Links, token),
        _ => client.DownloadEventsAsync(2032, null, token)
    };
    [Theory]
    [InlineData("revision")]
    [InlineData("download")]
    [InlineData("events")]
    public async Task HttpTimeoutIsReportedAsCommunicationFailure(string kind)
    {
        using var http = new HttpClient(new WaitingHandler()) { Timeout = TimeSpan.FromMilliseconds(50) };
        var failure = await Assert.ThrowsAsync<ApiException>(() => Request(Client(http), kind, CancellationToken.None));
        Assert.Equal(ApiFailure.Unavailable, failure.Failure);
    }
    [Theory]
    [InlineData("revision")]
    [InlineData("download")]
    [InlineData("events")]
    public async Task CallerCanCancelAnActiveRequestWithoutReportingCommunicationFailure(string kind)
    {
        var handler = new WaitingHandler();
        using var http = new HttpClient(handler);
        using var cancellation = new CancellationTokenSource();
        var request = Request(Client(http), kind, cancellation.Token);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
    }
    [Fact]
    public async Task PublicRevisionNeverSendsAuthenticationAndUsesInstalledRevision()
    {
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.Null(request.Headers.Authorization);
            Assert.Equal("/v2/links/public/revision", request.RequestUri!.AbsolutePath);
            Assert.Equal("local-http-v1", Assert.Single(request.Headers.GetValues("X-Takupoke-Link-Capabilities")));
            Assert.Equal('"' + Revision + '"', Assert.Single(request.Headers.IfNoneMatch).Tag);
            return Response(HttpStatusCode.NotModified);
        }));
        Assert.False((await Client(http).CheckRevisionAsync(DataSet.Links, Revision)).Changed);
    }
    [Theory]
    [InlineData("nonempty", "\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\"")]
    [InlineData("", "\"invalid-revision\"")]
    public async Task RejectsRevisionBodyOrMalformedIdentifier(string body, string etag)
    {
        using var http = new HttpClient(new Handler(_ => Response(HttpStatusCode.OK, body, headers: [("ETag", etag)])));
        Assert.Equal(ApiFailure.InvalidResponse, (await Assert.ThrowsAsync<ApiException>(() => Client(http).CheckRevisionAsync(DataSet.Links, null))).Failure);
    }
    [Fact]
    public async Task ChangedDuringDownloadDoesNotProduceNewPayload()
    {
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            return Response(HttpStatusCode.OK, "{}", headers: [("X-Timetable-Times-Revision", new string('B', 43))]);
        }));
        Assert.Equal(ApiFailure.Changed, (await Assert.ThrowsAsync<ApiException>(() => Client(http).DownloadTimesAsync("fake-token", Revision))).Failure);
    }
    [Fact]
    public async Task ValidLinksAreDecodedOnlyAfterHeadersAndContentTypeMatch()
    {
        var payload = new LinksPayload("v2", "sha256-" + new string('a', 64),
            [new("fake-category", "架空カテゴリ", 1, [new("fake-link", "fake-category", "架空リンク", "https://example.invalid/fake", "blue", true, 1, true, 1, ["かくう"], "かくう|fake")])], "public");
        using var http = new HttpClient(new Handler(_ => Response(HttpStatusCode.OK, Encoding.UTF8.GetString(DataCodec.Encode(payload)),
            headers: [("X-Links-Revision", Revision), ("ETag", "\"fake-links\"")])));
        Assert.Equal(ApiFailure.InvalidResponse, (await Assert.ThrowsAsync<ApiException>(() => Client(http).DownloadLinksAsync(DataSet.Campus))).Failure);
        Assert.Equal("fake-link", Assert.Single((await Client(http).DownloadLinksAsync(DataSet.Links)).Payload.Items).Id);
    }
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("架空の説明")]
    public void LinkNotesSurviveSavingWithOrWithoutTheField(string? note)
    {
        var item = new LinkItem("fake", "group", "架空", "https://example.invalid/", "blue", true, 0, false, 0, [], "fake", note);
        var data = new LinksPayload("v2", "sha256-" + new string('a', 64), [new("group", "架空", 0, [item])], "public");
        var json = System.Text.Json.Nodes.JsonNode.Parse(DataCodec.Encode(data))!;
        if (note is null) json["categories"]![0]!["buttons"]![0]!.AsObject().Remove("note");
        var decoded = ApiPayloads.Links(Encoding.UTF8.GetBytes(json.ToJsonString()));
        var saved = DataCodec.Decode<LinksPayload>(DataCodec.Encode(decoded));
        Assert.Equal(note, Assert.Single(saved.Validated().Items).Note);
    }

    [Fact]
    public async Task MatchingWeakEventsEtagReusesSavedPayload()
    {
        var payload = EventsPayload.WithIds(2032, new string('a', 64), "\"fake-source\"", [new("fake-event", "架空行事", "行事", [new("2032-04-05", "2032-04-05")])]);
        var saved = new SavedEvents(DateTimeOffset.UtcNow, payload, "\"fake-events\"");
        using var http = new HttpClient(new Handler(_ => Response(HttpStatusCode.NotModified, headers: [("ETag", "W/\"fake-events\"")])));
        Assert.Same(payload, (await Client(http).DownloadEventsAsync(2032, saved)).Payload);
        await Assert.ThrowsAsync<ApiException>(() => Client(http).DownloadEventsAsync(2032, null));
    }
    private sealed class EventClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task EventChecksPreserveKnownAndUnknownChangeDatesUntilTheVersionChanges()
    {
        var clock = new EventClock();
        var title = "架空行事";
        var unchanged = false;
        using var http = new HttpClient(new Handler(_ =>
        {
            var bytes = DataCodec.Encode(EventsPayload.WithIds(2032, new string('a', 64), null,
                [new("fake-event", title, "行事", [new("2032-04-05", "2032-04-05")])]));
            var tag = "\"" + NotificationDiff.Digest(bytes) + "\"";
            return unchanged ? Response(HttpStatusCode.NotModified, headers: [("ETag", tag)])
                : Response(HttpStatusCode.OK, Encoding.UTF8.GetString(bytes), headers: [("ETag", tag)]);
        }));
        var client = Client(http, clock);
        var first = await client.DownloadEventsAsync(2032, null);
        Assert.Equal(clock.Now, first.UpdatedAt);
        var known = DataCodec.Decode<SavedEvents>(DataCodec.Encode(first));
        var legacy = DataCodec.Decode<SavedEvents>(DataCodec.Encode(new { first.FetchedAt, first.Payload, first.ApiETag }));
        Assert.Null(legacy.UpdatedAt);
        foreach (var use304 in new[] { true, false })
        {
            unchanged = use304;
            clock.Now = clock.Now.AddHours(1);
            known = await client.DownloadEventsAsync(2032, known);
            legacy = await client.DownloadEventsAsync(2032, legacy);
            Assert.Equal(first.UpdatedAt, known.UpdatedAt);
            Assert.Null(legacy.UpdatedAt);
            Assert.Equal(clock.Now, known.FetchedAt);
            Assert.Equal(clock.Now, legacy.FetchedAt);
        }
        var withoutVersion = await client.DownloadEventsAsync(2032, legacy with { ApiETag = null, ResponseDataVersion = null });
        Assert.Null(withoutVersion.UpdatedAt);
        title = "架空行事変更";
        clock.Now = clock.Now.AddHours(1);
        Assert.Equal(clock.Now, (await client.DownloadEventsAsync(2032, legacy)).UpdatedAt);
        Assert.Equal(clock.Now, (await client.DownloadEventsAsync(2032, known)).UpdatedAt);
    }

    [Fact]
    public async Task EventsFirstDownloadThenRepeatedWeakEtagChecksReachTheServer()
    {
        var payload = EventsPayload.WithIds(2032, new string('a', 64), "\"fake-source\"", [new("fake-event", "架空行事", "行事", [new("2032-04-05", "2032-04-05")])]);
        var body = Encoding.UTF8.GetString(DataCodec.Encode(payload)); var etag = "\"" + NotificationDiff.Digest(Encoding.UTF8.GetBytes(body)) + "\"";
        var requests = 0;
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.Null(request.Headers.Authorization); Assert.Equal("?schoolYear=2032&format=v2", request.RequestUri!.Query);
            requests++;
            if (requests == 1)
            {
                Assert.Empty(request.Headers.IfNoneMatch);
                return Response(HttpStatusCode.OK, body, headers: [("ETag", "W/" + etag)]);
            }
            var tag = Assert.Single(request.Headers.IfNoneMatch);
            Assert.True(tag.IsWeak);
            Assert.Equal(etag, tag.Tag);
            var response = Response(HttpStatusCode.NotModified, headers: [("ETag", "W/" + etag)]);
            response.Content.Headers.ContentLength = 1234;
            return response;
        }));
        var client = Client(http);
        var saved = await client.DownloadEventsAsync(2032, null);
        for (var check = 0; check < 2; check++)
        {
            var checkedResult = await client.DownloadEventsAsync(2032, saved);
            Assert.Same(saved.Payload, checkedResult.Payload);
            saved = checkedResult;
        }
        Assert.Equal(3, requests);
    }
    [Fact]
    public async Task SavedEventsWithoutIdsAreReplacedOnlyByACompleteIdentifiedResponse()
    {
        var legacy = new SavedEvents(DateTimeOffset.UtcNow, new("v1", 2032, new string('a', 64), null, [new("2032-04-05", "2032-04-05", "架空行事", "行事")]), "\"fake-events\"");
        var body = Encoding.UTF8.GetString(DataCodec.Encode(EventsPayload.WithIds(2032, new string('a', 64), null,
            [new("fake-event", "架空行事", "行事", [new("2032-04-05", "2032-04-05"), new("2032-04-07", "2032-04-08")])])));
        var etag = "\"" + NotificationDiff.Digest(Encoding.UTF8.GetBytes(body)) + "\"";
        var answer = Response(HttpStatusCode.OK, body, headers: [("ETag", etag)]);
        using var http = new HttpClient(new Handler(request => { Assert.Empty(request.Headers.IfNoneMatch); return answer; }));
        var saved = await Client(http).DownloadEventsAsync(2032, legacy);
        Assert.Equal(2, Assert.Single(saved.Payload.IdentifiedEvents!).Ranges.Count); Assert.Equal(2, saved.Payload.Events.Count);
        Assert.Equal(saved.Payload.Events, DataCodec.Decode<SavedEvents>(DataCodec.Encode(saved)).Payload.Events);
        foreach (var bad in new[] { Response(HttpStatusCode.NotModified, headers: [("ETag", "\"fake-events\"")]), Response(HttpStatusCode.OK, body),
            Response(HttpStatusCode.OK, body, headers: [("ETag", "\"other\"")]),
            Response(HttpStatusCode.OK, Encoding.UTF8.GetString(DataCodec.Encode(legacy.Payload)), headers: [("ETag", etag)]) })
        {
            answer = bad;
            Assert.Equal(ApiFailure.InvalidResponse, (await Assert.ThrowsAsync<ApiException>(() => Client(http).DownloadEventsAsync(2032, legacy))).Failure);
        }
    }
    [Theory]
    [InlineData("W/\"wrong-events\"", "")]
    [InlineData("W/\"fake-events\"", "unexpected body")]
    public async Task WeakEventsChecksRejectMismatchedValidatorsAndNonempty304Bodies(string etag, string body)
    {
        var payload = EventsPayload.WithIds(2032, new string('a', 64), "\"fake-source\"", [new("fake-event", "架空行事", "行事", [new("2032-04-05", "2032-04-05")])]);
        var saved = new SavedEvents(DateTimeOffset.UtcNow, payload, "W/\"fake-events\"");
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.Equal(saved.ApiETag, Assert.Single(request.Headers.IfNoneMatch).ToString());
            return Response(HttpStatusCode.NotModified, body, headers: [("ETag", etag)]);
        }));
        var failure = await Assert.ThrowsAsync<ApiException>(() => Client(http).DownloadEventsAsync(2032, saved));
        Assert.Equal(ApiFailure.InvalidResponse, failure.Failure);
    }
    [Fact]
    public async Task StreamingLimitAppliesWithoutContentLength()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new MemoryStream(new byte[1025])) };
        await Assert.ThrowsAsync<ApiException>(() => ApiClient.ReadBoundedAsync(response, 1024, CancellationToken.None));
    }
    [Theory]
    [InlineData("digest")]
    [InlineData("extraFile")]
    [InlineData("extraProperty")]
    [InlineData("falseInternational")]
    [InlineData("duplicateContext")]
    public void MappingRejectsUnverifiedOrAmbiguousPackages(string mutation)
    {
        Assert.ThrowsAny<Exception>(() => ApiPayloads.Mapping(MappingZip(mutation), "fake-v1", Revision, "\"fake-archive\"", DateTimeOffset.UtcNow));
    }
    [Fact]
    public void MappingAcceptsVerifiedV2ContextWithoutExposingSourceCsv()
    {
        var saved = ApiPayloads.Mapping(MappingZip(), "fake-v1", Revision, "\"fake-archive\"", DateTimeOffset.UtcNow);
        Assert.Equal(2, saved.SchemaVersion);
        Assert.Equal("架空教員A", Assert.Single(saved.Rules.TeacherContexts!).FullName);
    }
    [Fact]
    public void ApiTimesRejectUnknownFieldsRatherThanIgnoringThem()
    {
        Assert.Throws<ApiException>(() => ApiPayloads.Times("{\"schemaVersion\":1,\"days\":[],\"extra\":true}"u8.ToArray()));
        Assert.Empty(ApiPayloads.Times("{\"schemaVersion\":1,\"days\":[]}"u8.ToArray()).Days);
    }
    internal static byte[] MappingZip(string? mutation = null, string? rulesJson = null)
    {
        const string context = "{\"alias\":\"教A\",\"fullName\":\"架空教員A\",\"subject\":\"架空正式科目A\",\"className\":\"1_CN\",\"schoolYear\":2032}";
        var json = "{\"subjects\":[{\"alias\":\"科A\",\"fullName\":\"架空正式科目A\"}],\"teachers\":[],\"rooms\":[],\"teacherContexts\":[" + context + "]}";
        if (mutation == "extraProperty") json = json.Replace("\"alias\":\"科A\"", "\"alias\":\"科A\",\"source\":\"fake\"");
        if (mutation == "falseInternational") json = json.Replace("\"alias\":\"科A\"", "\"alias\":\"科A\",\"internationalStudent\":false");
        if (mutation == "duplicateContext") json = json.Replace(context, context + "," + context);
        var bytes = Encoding.UTF8.GetBytes(rulesJson ?? json);
        var manifest = DataCodec.Encode(new { schemaVersion = 2, version = "fake-v1", publishedAt = "2032-01-02T03:04:05Z", mappings = new { bytes = bytes.Length, sha256 = mutation == "digest" ? new string('0', 64) : NotificationDiff.Digest(bytes) } });
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, true))
        {
            using (var entry = archive.CreateEntry("manifest.json").Open()) entry.Write(manifest);
            using (var entry = archive.CreateEntry("mappings.json").Open()) entry.Write(bytes);
            if (mutation == "extraFile") { using var entry = archive.CreateEntry("fake.csv").Open(); entry.Write("fake"u8); }
        }
        return output.ToArray();
    }

    [Fact]
    public void VerifiedPackagePreservesScopedInternationalRuleBesideGenericAlias()
    {
        const string generic = "{\"alias\":\"架空科目A\",\"fullName\":\"架空正式科目A\"}";
        const string scoped = "{\"alias\":\"留 架空科目A\",\"fullName\":\"架空正式科目A\",\"classes\":[\"1_CN\"],\"internationalStudent\":true}";
        foreach (var subjects in new[] { generic + "," + scoped, scoped + "," + generic })
        {
            var json = "{\"subjects\":[" + subjects + "],\"teachers\":[],\"rooms\":[],\"teacherContexts\":[]}";
            var rules = ApiPayloads.Mapping(MappingZip(rulesJson: json), "fake-v1", Revision, "\"fake-archive\"", DateTimeOffset.UtcNow).Rules;
            Assert.True(rules.IsInternational("架空科目A", "1_CN")); Assert.False(rules.IsInternational("架空科目A", "2_CN"));
            var day = new DateOnly(2032, 4, 5);
            foreach (var cls in new[] { "1_CN", "2_CN" })
            foreach (var kind in new[] { "休講", "補講", "変更" })
            {
                var change = new ScheduleChange(day.Iso(), cls, "1", "", "架空科目A", "", "", "架空備考A", "", "", kind);
                var data = new ScheduleData(new(2032, "前期", [new(cls, 1, 1, new("架空一般科目B"), "", 1)]), [change]);
                var filtered = new TimetableEngine(data, internationalRule: rules.IsInternationalChangeField);
                if (cls == "1_CN") Assert.IsType<NormalContent>(Assert.Single(filtered.Blocks(day, cls)).Content);
                else Assert.IsType<ChangeContent>(Assert.Single(filtered.Blocks(day, cls)).Content);
                Assert.IsType<ChangeContent>(Assert.Single(new TimetableEngine(data, international: true, internationalRule: rules.IsInternationalChangeField).Blocks(day, cls)).Content);
            }
        }
    }

    private sealed class UnmeasuredBody(int length) : MemoryStream(new byte[length])
    {
        public override bool CanSeek => false;
        public int Consumed { get; private set; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = await base.ReadAsync(buffer, cancellationToken);
            Consumed += count;
            return count;
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(17)]
    [InlineData(32768)]
    public async Task UnknownLengthStopsAtTheFirstExcessByte(int limit)
    {
        using var input = new UnmeasuredBody(limit + 8192);
        using var response = new HttpResponseMessage { Content = new StreamContent(input) };
        await Assert.ThrowsAsync<ApiException>(() => ApiClient.ReadBoundedAsync(response, limit, CancellationToken.None));
        Assert.Equal(limit + 1, input.Consumed);
    }
}
