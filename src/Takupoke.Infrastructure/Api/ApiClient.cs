using System.Net;
using System.Net.Http.Headers;
using Takupoke.Core;
using Takupoke.Infrastructure.Storage;

namespace Takupoke.Infrastructure.Api;

public sealed class ApiClient(HttpClient http, Uri? baseUri = null, TimeProvider? timeProvider = null)
{
    private readonly Uri _baseUri = baseUri ?? new("https://takupoke-api.n624.jp/");
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    public static HttpClient CreateHttpClient() => new(new SocketsHttpHandler
    { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(15) })
    { Timeout = TimeSpan.FromSeconds(90) };
    public static string RevisionPath(DataSet kind) => kind switch { DataSet.Links => "v2/links/public/revision", DataSet.Campus => "v2/links/campus/revision",
        DataSet.Syllabus => "v2/syllabus/revision", _ => "timetable-times-revision" };
    private static string Header(HttpResponseMessage response, string name)
    {
        if (!response.Headers.TryGetValues(name, out var values)) throw new ApiException(ApiFailure.InvalidResponse);
        var all = values.ToArray();
        return all.Length == 1 ? all[0] : throw new ApiException(ApiFailure.InvalidResponse);
    }
    public static async Task<byte[]> ReadBoundedAsync(HttpResponseMessage response, int maximum, CancellationToken token)
    {
        // A 304 Content-Length describes the selected representation, not a body.
        // Continue bounding the actual stream, including rejecting a nonempty 304.
        if (response.StatusCode != HttpStatusCode.NotModified && response.Content.Headers.ContentLength is { } length && length > maximum) throw new ApiException(ApiFailure.InvalidResponse);
        await using var input = await response.Content.ReadAsStreamAsync(token);
        using var output = new MemoryStream(); var buffer = new byte[32 * 1024];
        int read;
        while ((read = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, maximum - output.Length + 1)), token)) > 0)
        { if (output.Length + read > maximum) throw new ApiException(ApiFailure.InvalidResponse); await output.WriteAsync(buffer.AsMemory(0, read), token); }
        return output.ToArray();
    }
    private HttpRequestMessage Request(string path, string? accessToken = null, string? accept = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_baseUri, path));
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        if (path.StartsWith("v2/links/", StringComparison.Ordinal))
            request.Headers.Add("X-Takupoke-Link-Capabilities", "local-http-v1");
        if (accessToken is not null)
        {
            if (string.IsNullOrEmpty(accessToken) || accessToken.Any(char.IsControl) || accessToken.Length > 16000) throw new ApiException(ApiFailure.Authentication);
            request.Headers.Authorization = new("Bearer", accessToken);
        }
        if (accept is not null) request.Headers.Accept.Add(new(accept));
        return request;
    }
    private static void Success(HttpResponseMessage response, string contentType)
    {
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) throw new ApiException(ApiFailure.Authentication);
        if (response.StatusCode != HttpStatusCode.OK) throw new ApiException(ApiFailure.Unavailable);
        if (response.Content.Headers.ContentType?.MediaType?.Equals(contentType, StringComparison.OrdinalIgnoreCase) != true) throw new ApiException(ApiFailure.InvalidResponse);
    }
    private async Task<T> Guard<T>(Func<CancellationToken, Task<T>> action, CancellationToken token)
    {
        // ResponseHeadersRead ends HttpClient's own timeout at the headers.
        // This budget also covers the body and validates caller cancellation
        // separately from a communication deadline.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(http.Timeout == Timeout.InfiniteTimeSpan ? TimeSpan.FromSeconds(90) : http.Timeout);
        try
        {
            var result = await action(deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch (ApiException) { throw; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new ApiException(ApiFailure.Unavailable); }
        catch (OperationCanceledException) { throw; }
        catch (HttpRequestException) { throw new ApiException(ApiFailure.Unavailable); }
        catch { throw new ApiException(ApiFailure.InvalidResponse); }
    }
    public Task<RevisionResult> CheckRevisionAsync(DataSet kind, string? installed, CancellationToken token = default) => Guard(async requestToken =>
    {
        if (installed is not null && !ApiPayloads.ValidRevision(installed)) throw new ApiException(ApiFailure.InvalidResponse);
        using var request = Request(RevisionPath(kind));
        if (installed is not null) request.Headers.IfNoneMatch.Add(new('"' + installed + '"'));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestToken);
        CheckAccess(kind, response);
        return await ReadRevisionAsync(response, installed, requestToken);
    }, token);
    private static async Task<RevisionResult> ReadRevisionAsync(HttpResponseMessage response, string? installed, CancellationToken token)
    {
        if ((await ReadBoundedAsync(response, 0, token)).Length != 0) throw new ApiException(ApiFailure.InvalidResponse);
        if (response.StatusCode == HttpStatusCode.NotModified && installed is not null) return new RevisionResult(installed, false);
        if (response.StatusCode != HttpStatusCode.OK) throw new ApiException(ApiFailure.Unavailable);
        var etag = Header(response, "ETag");
        if (etag.Length != 45 || etag[0] != '"' || etag[^1] != '"' || !ApiPayloads.ValidRevision(etag[1..^1])) throw new ApiException(ApiFailure.InvalidResponse);
        return new RevisionResult(etag[1..^1], etag[1..^1] != installed);
    }
    private static void CheckAccess(DataSet kind, HttpResponseMessage response)
    {
        if (kind == DataSet.Campus && response.StatusCode == HttpStatusCode.Forbidden)
            throw new ApiException(ApiFailure.OutsideSchool);
        if ((kind is DataSet.Links or DataSet.Campus or DataSet.Syllabus)
            && response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.NotModified))
            throw new ApiException(ApiFailure.Unavailable);
    }

    public Task<SavedLinks> DownloadLinksAsync(DataSet kind, CancellationToken token = default) => Guard(async requestToken =>
    {
        var access = kind switch { DataSet.Links => "public", DataSet.Campus => "campus", _ => throw new ApiException(ApiFailure.InvalidResponse) };
        using var request = Request("v2/links/" + access, accept: "application/json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestToken);
        CheckAccess(kind, response);
        Success(response, "application/json");
        var revision = Header(response, "X-Links-Revision");
        if (!ApiPayloads.ValidRevision(revision)) throw new ApiException(ApiFailure.InvalidResponse);
        var payload = ApiPayloads.Links(await ReadBoundedAsync(response, 3_000_000, requestToken));
        if (payload.Access != access) throw new ApiException(ApiFailure.InvalidResponse);
        return new SavedLinks(payload, ValidETag(response), _clock.GetUtcNow(), revision);
    }, token);
    public Task<SavedTimes> DownloadTimesAsync(string accessToken, string expectedRevision, CancellationToken token = default) => Guard(async requestToken =>
    {
        if (!ApiPayloads.ValidRevision(expectedRevision)) throw new ApiException(ApiFailure.InvalidResponse);
        using var request = Request("timetable-times", accessToken, "application/json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestToken);
        Success(response, "application/json");
        if (Header(response, "X-Timetable-Times-Revision") != expectedRevision) throw new ApiException(ApiFailure.Changed);
        return new SavedTimes(expectedRevision, _clock.GetUtcNow(), ApiPayloads.Times(await ReadBoundedAsync(response, 128 * 1024, requestToken)));
    }, token);
    public Task<SavedSyllabus> DownloadSyllabusAsync(CancellationToken token = default) => Guard(async requestToken =>
    {
        using var request = Request("v2/syllabus", accept: "application/json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestToken);
        CheckAccess(DataSet.Syllabus, response);
        Success(response, "application/json");
        var revision = Header(response, "X-Syllabus-Revision");
        if (!ApiPayloads.ValidRevision(revision)) throw new ApiException(ApiFailure.InvalidResponse);
        return new SavedSyllabus(revision, _clock.GetUtcNow(), ApiPayloads.Syllabus(await ReadBoundedAsync(response, SyllabusData.MaximumBytes, requestToken)));
    }, token);

    /// <summary>The distributed syllabus of one department. Null when none is distributed, which is not a failure.</summary>
    public Task<DepartmentRevision?> CheckDepartmentSyllabusAsync(string departmentId, string? installed, CancellationToken token = default) => Guard<DepartmentRevision?>(async requestToken =>
    {
        if (installed is not null && !ApiPayloads.ValidRevision(installed)) throw new ApiException(ApiFailure.InvalidResponse);
        using var request = Request($"v3/syllabus/{departmentId}/revision");
        if (installed is not null) request.Headers.IfNoneMatch.Add(new('"' + installed + '"'));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        CheckAccess(DataSet.Syllabus, response);
        return new DepartmentRevision(await ReadRevisionAsync(response, installed, requestToken), OpeningYear(response));
    }, token);
    /// <summary>Null when the answer does not name one school year in the agreed form.</summary>
    private static int? OpeningYear(HttpResponseMessage response) => response.Headers.TryGetValues("X-Syllabus-Year", out var values)
        && values.ToArray() is [{ Length: 4 } text] && text.All(char.IsAsciiDigit) ? int.Parse(text, System.Globalization.CultureInfo.InvariantCulture) : null;
    /// <summary>Null when none is distributed any more. The data must be for the department and school year that were asked for.</summary>
    public Task<SavedDepartmentSyllabus?> DownloadDepartmentSyllabusAsync(string departmentId, int openingYear, CancellationToken token = default) => Guard<SavedDepartmentSyllabus?>(async requestToken =>
    {
        using var request = Request("v3/syllabus/" + departmentId, accept: "application/json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        CheckAccess(DataSet.Syllabus, response);
        Success(response, "application/json");
        var revision = Header(response, "X-Syllabus-Revision");
        if (!ApiPayloads.ValidRevision(revision)) throw new ApiException(ApiFailure.InvalidResponse);
        var bytes = await ReadBoundedAsync(response, DepartmentSyllabus.MaximumBytes, requestToken);
        // About 1 MB of text is not read on the caller's thread.
        var data = await Task.Run(() => DataCodec.Decode<DepartmentSyllabus>(bytes).Validated(), requestToken);
        if (data.DepartmentId != departmentId || data.OpeningYear != openingYear) throw new ApiException(ApiFailure.InvalidResponse);
        return new SavedDepartmentSyllabus(revision, _clock.GetUtcNow(), data);
    }, token);
    private static string ValidETag(HttpResponseMessage response)
    { var tag = Header(response, "ETag"); return ApiPayloads.ValidETag(tag) ? tag : throw new ApiException(ApiFailure.InvalidResponse); }
    public Task<SavedEvents> DownloadEventsAsync(int schoolYear, SavedEvents? saved, CancellationToken token = default) => Guard(async requestToken =>
    {
        if (schoolYear is < 1900 or > 9998) throw new ApiException(ApiFailure.InvalidResponse);
        if (saved is not null) saved.Payload.Validated(schoolYear);
        // Events saved without IDs are kept until a complete v2 response replaces them.
        if (saved?.Payload.IdentifiedEvents is null) saved = null;
        using var request = Request("events?schoolYear=" + schoolYear + "&format=" + EventsPayload.Identified, accept: "application/json");
        if (saved?.ApiETag is { } sent)
        { if (!ApiPayloads.ValidETag(sent)) throw new ApiException(ApiFailure.InvalidResponse); request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Parse(sent)); }
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestToken);
        if (response.StatusCode == HttpStatusCode.NotFound) throw new ApiException(ApiFailure.UnsupportedYear);
        var etag = response.Headers.Contains("ETag") ? ValidETag(response) : null;
        var bytes = await ReadBoundedAsync(response, response.StatusCode == HttpStatusCode.NotModified ? 0 : 1_000_000, requestToken);
        if (response.StatusCode == HttpStatusCode.NotModified)
        {
            if (saved?.ApiETag is not { } old || etag is null || ApiPayloads.OpaqueETag(old) != ApiPayloads.OpaqueETag(etag)) throw new ApiException(ApiFailure.InvalidResponse);
            return saved with { FetchedAt = _clock.GetUtcNow(), ApiETag = etag };
        }
        Success(response, "application/json");
        var payload = ApiPayloads.Events(bytes, schoolYear);
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        if (payload.IdentifiedEvents is null || etag is null || ApiPayloads.OpaqueETag(etag) != '"' + hash + '"') throw new ApiException(ApiFailure.InvalidResponse);
        var version = "sha256-" + hash;
        var now = _clock.GetUtcNow();
        // Older caches can lack a digest. Compare the complete decoded payload, including IDs and ranges.
        var unchanged = saved is not null && (saved.DataVersion is { } previous
            ? previous == version : DataCodec.Encode(saved.Payload).AsSpan().SequenceEqual(DataCodec.Encode(payload)));
        return new SavedEvents(now, payload, etag, version, unchanged ? saved?.UpdatedAt : now);
    }, token);
    public Task<EventSourceStatus> DownloadEventSourceStatusAsync(int schoolYear, bool identified, CancellationToken token = default) => Guard(async requestToken =>
    {
        if (schoolYear is < 1900 or > 9998) throw new ApiException(ApiFailure.InvalidResponse);
        using var request = Request("events/source-status?schoolYear=" + schoolYear + (identified ? "&format=" + EventsPayload.Identified : ""), accept: "application/json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestToken);
        Success(response, "application/json");
        var value = DataCodec.Decode<EventSourceStatus>(await ReadBoundedAsync(response, 16_384, requestToken));
        return value.Validated(schoolYear);
    }, token);

}
