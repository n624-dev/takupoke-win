using System.Net;
using System.Net.Http.Headers;
using Takupoke.Core;
using Takupoke.Infrastructure.Storage;

namespace Takupoke.Infrastructure.Api;

/// <summary>Why a calendar could not be read. The message never contains its address.</summary>
public sealed class CalendarSourceException(string message) : Exception(message);

/// <summary>Reads calendars that the user registered. Only the address itself is sent.</summary>
public sealed class CalendarFeedClient(HttpClient http, TimeProvider? clock = null)
{
    private const int MaximumRedirects = 5;
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(60);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>The current content, or the saved one with a new date when the server says it is unchanged.</summary>
    public async Task<SavedCalendar> DownloadAsync(Uri address, SavedCalendar? saved, CancellationToken token = default)
    {
        using var deadline = new CancellationTokenSource(Budget, _clock);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
        try
        {
            var target = address;
            for (var redirects = 0; ; redirects++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, target);
                request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
                request.Headers.Accept.ParseAdd("text/calendar, */*;q=0.5");
                if (saved?.ETag is { } tag && EntityTagHeaderValue.TryParse(tag, out var parsed)) request.Headers.IfNoneMatch.Add(parsed);
                else if (saved?.LastModified is { } modified) request.Headers.IfModifiedSince = modified;
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, both.Token);
                if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                {
                    if (redirects >= MaximumRedirects || response.Headers.Location is not { } location
                        || !CalendarAddress.TryRead(new Uri(target, location).AbsoluteUri, out var next, out _)) throw new CalendarSourceException("URLの転送先を開けません。カレンダーのURLを確認してください。");
                    target = next; continue;
                }
                if (response.StatusCode == HttpStatusCode.NotModified && saved is not null) return saved with { FetchedAt = _clock.GetUtcNow() };
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) throw new CalendarSourceException("カレンダーを読む権限がありません。共有の設定とURLを確認してください。");
                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) throw new CalendarSourceException("カレンダーが見つかりません。共有が止められたか、URLが変わった可能性があります。");
                if (response.StatusCode != HttpStatusCode.OK) throw new CalendarSourceException("カレンダーのサービスから取得できませんでした。しばらく待ってから、もう一度お試しください。");
                byte[] content;
                try { content = await ApiClient.ReadBoundedAsync(response, CalendarFile.MaximumBytes, both.Token); }
                catch (ApiException) { throw new CalendarSourceException("カレンダーのサイズが上限（10MB）を超えています。"); }
                return new(_clock.GetUtcNow(), content, response.Headers.ETag?.ToString(), response.Content.Headers.LastModified);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new CalendarSourceException("カレンダーの取得が時間内に終わりませんでした。通信状況を確認してください。"); }
        catch (Exception error) when (error is HttpRequestException or IOException) { token.ThrowIfCancellationRequested(); throw new CalendarSourceException("カレンダーに接続できませんでした。通信状況を確認してください。"); }
    }

    /// <summary>Reads a file on this PC. Opening an online-only file can block, so all of it runs away from the window.</summary>
    public Task<SavedCalendar> ReadFileAsync(string path, CancellationToken token = default) => Task.Run(async () =>
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) throw new CalendarSourceException("カレンダーのファイルが見つかりません。移動や削除をしていないか確認してください。");
            if (file.Length > CalendarFile.MaximumBytes) throw new CalendarSourceException("カレンダーのサイズが上限（10MB）を超えています。");
            await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (input.Length > CalendarFile.MaximumBytes) throw new CalendarSourceException("カレンダーのサイズが上限（10MB）を超えています。");
            var content = new byte[input.Length]; await input.ReadExactlyAsync(content, token);
            return new SavedCalendar(_clock.GetUtcNow(), content, null, new DateTimeOffset(file.LastWriteTimeUtc));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { throw new CalendarSourceException("カレンダーのファイルを読み取れません。使用中でないか、アクセス権と同期の状態を確認してください。"); }
    }, token);
}
