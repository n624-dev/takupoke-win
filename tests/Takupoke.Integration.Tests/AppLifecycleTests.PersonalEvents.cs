using System.Net;
using System.Text;
using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Storage;
using Takupoke.Win.ViewModels;
using Xunit;

namespace Takupoke.Integration.Tests;

public sealed partial class AppLifecycleTests
{
    private const string FictionalFeed = "https://calendar.example.invalid/private-fictional-token/basic.ics";
    private static string Feed(string title = "架空の面談", string start = "20320406T090000", string more = "") =>
        $"BEGIN:VCALENDAR\r\nVERSION:2.0\r\nX-WR-CALNAME:架空の予定表\r\nBEGIN:VEVENT\r\nUID:a\r\nSUMMARY:{title}\r\nDTSTART;TZID=Asia/Tokyo:{start}\r\nDURATION:PT1H\r\nRRULE:FREQ=WEEKLY\r\nEND:VEVENT\r\n{more}END:VCALENDAR\r\n";

    /// <summary>A fictional calendar service that remembers what it was asked.</summary>
    private sealed class FeedServer : HttpMessageHandler
    {
        public readonly List<(string Address, string Tag)> Requests = [];
        public Dictionary<string, Func<HttpResponseMessage>> Pages { get; } = [];
        public string Body = Feed(); public string? Tag = "\"fictional-1\""; public HttpStatusCode Status = HttpStatusCode.OK; public bool Offline;
        public TaskCompletionSource? Started, Release;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            lock (Requests) Requests.Add((request.RequestUri!.AbsoluteUri, request.Headers.IfNoneMatch.ToString()));
            Assert.Equal(HttpMethod.Get, request.Method); Assert.Null(request.Headers.Authorization); Assert.Null(request.Content);
            Started?.TrySetResult(); if (Release is { } release) await release.Task.WaitAsync(token);
            if (Offline) throw new HttpRequestException("Fictional network failure for " + request.RequestUri);
            if (Pages.TryGetValue(request.RequestUri!.AbsoluteUri, out var page)) return page();
            Assert.EndsWith(".example.invalid", request.RequestUri.Host);
            if (Tag is not null && request.Headers.IfNoneMatch.ToString() == Tag) return new(HttpStatusCode.NotModified);
            var response = new HttpResponseMessage(Status) { Content = new StringContent(Body, Encoding.UTF8, "text/calendar") };
            if (Tag is not null) response.Headers.ETag = new(Tag);
            return response;
        }
    }
    private sealed class PersonalFixture : IAsyncDisposable
    {
        public readonly Fixture App = new(); public readonly HomeClockProvider Clock = new(); public readonly FeedServer Server = new(); public AppViewModel Model = null!;
        public string Folder => Path.Combine(App.Root, "personal-calendars");
        public async Task Start(bool enable = false)
        {
            if (Model is not null) await App.Close(Model);
            Model = App.Create(network: new(Server, disposeHandler: false), apiBaseUri: new("https://example.invalid/"), clock: Clock);
            await Model.InitializeLocalAsync();
            if (enable) Assert.True(await Model.SavePersonalCalendarsAsync(settings => settings with { Enabled = true }));
        }
        public async Task<PersonalCalendar> Add(string address = FictionalFeed, string name = "")
        { Assert.Null(await Model.AddPersonalAddressAsync(address, name)); return Model.PersonalCalendars.Calendars[^1]; }
        public async Task Refresh(bool force = true) { Model.RefreshPersonalEvents(force); await Model.PersonalSettled; }
        public string[] Titles(string day = "2032-04-06") => Model.PersonalItems(DateOnly.Parse(day)).Select(item => item.Event.Title + " " + item.Time).ToArray();
        public async ValueTask DisposeAsync() { await App.DisposeAsync(); Server.Dispose(); }
    }

    [Fact]
    public async Task DisablingCalendarsPublishesEmptyWeekBeforeDeletingFiles()
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true); await f.Add(); Assert.Single(f.Titles());
        bool? fileStillPresent = null;
        f.Model.SnapshotChanged += () =>
        {
            if (!f.Model.PersonalCalendars.Enabled && f.Titles().Length == 0)
                fileStillPresent ??= Directory.EnumerateFiles(f.Folder, "*.calendar").Any();
        };
        Assert.True(await f.Model.SavePersonalCalendarsAsync(s => s with { Enabled = false }));
        Assert.True(fileStillPresent); Assert.Empty(Directory.EnumerateFiles(f.Folder, "*.calendar"));
    }

    [Fact]
    public async Task PersonalEventsStartOffAndAreStoredEncryptedAcrossRestarts()
    {
        await using var f = new PersonalFixture(); await f.Start();
        Assert.False(f.Model.PersonalCalendars.Enabled); Assert.Equal(PersonalCalendarStorage.Ready, f.Model.PersonalStorage);
        Assert.NotNull(await f.Model.AddPersonalAddressAsync(FictionalFeed, "")); Assert.Empty(f.Server.Requests); Assert.False(Directory.Exists(f.Folder));

        await f.Model.SavePersonalCalendarsAsync(settings => settings with { Enabled = true });
        var calendar = await f.Add("webcal" + FictionalFeed[5..] + "#top");
        Assert.Equal(("架空の予定表", FictionalFeed, "calendar.example.invalid"), (calendar.Name, calendar.Address, calendar.Source));
        Assert.Equal(["架空の面談 09:00〜10:00"], f.Titles()); Assert.Equal(["架空の面談 09:00〜10:00"], f.Titles("2032-04-13")); Assert.Empty(f.Titles("2032-04-07"));
        Assert.True(f.Model.PersonalCalendars.ShowsInTimetable); Assert.False(f.Model.PersonalCalendars.ShowsOnHome);
        foreach (var file in Directory.EnumerateFiles(f.App.Root, "*", SearchOption.AllDirectories))
        {
            var text = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(file));
            foreach (var secret in new[] { "fictional-token", "calendar.example", Encoding.Latin1.GetString("架空の"u8.ToArray()), Convert.ToBase64String("BEGIN:VCALENDAR\r"u8.ToArray()) }) Assert.DoesNotContain(secret, text);
        }
        // Without a connection the last content is still there.
        f.Server.Offline = true; await f.Start();
        Assert.Equal(["架空の面談 09:00〜10:00"], f.Titles()); await f.Refresh();
        var status = f.Model.PersonalStatus(calendar.Id);
        Assert.Contains("接続できません", status.Failure); Assert.DoesNotContain("invalid", status.Failure); Assert.Equal(f.Clock.Now, status.UpdatedAt); Assert.Single(f.Model.PersonalFailures);
        Assert.Equal(["架空の面談 09:00〜10:00"], f.Titles());
        f.Server.Offline = false; await f.Refresh(); Assert.Empty(f.Model.PersonalFailures);
    }

    [Fact]
    public async Task EncodedNamesAreFilteredBeforeValidationSaveAndOfflineReload()
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true);
        var encoded = FictionalFeed;
        for (var i = 0; i < 8; i++) encoded = Uri.EscapeDataString(encoded);
        var calendar = await f.Add(name: encoded);
        var store = new PersonalCalendarStore(f.App.Root, f.App.Protector);
        Assert.Equal("calendar.example.invalid", calendar.Name);
        Assert.Equal(calendar.Name, Assert.Single((await store.LoadAsync()).Calendars).Name);
        Assert.True(await f.Model.EditPersonalCalendarAsync(calendar.Id, item => item with { Name = "確認 " + encoded }));
        Assert.Equal("確認 calendar.example.invalid", Assert.Single((await store.LoadAsync()).Calendars).Name);
        f.App.Protector.BeforeUnprotect = () => throw new IOException("Fictional write failure");
        try { Assert.False(await f.Model.EditPersonalCalendarAsync(calendar.Id, item => item with { Name = "変更 " + encoded })); }
        finally { f.App.Protector.BeforeUnprotect = null; }
        Assert.Equal("確認 calendar.example.invalid", Assert.Single(f.Model.PersonalCalendars.Calendars).Name);
        f.Server.Offline = true; f.Clock.Now = DateTimeOffset.Parse("2032-10-02T08:00:00+09:00");
        await f.Start();
        Assert.Equal("確認 calendar.example.invalid", Assert.Single(f.Model.PersonalCalendars.Calendars).Name);
        var old = Uri.EscapeDataString("https://calendar.example.invalid/架");
        await store.SaveAsync(f.Model.PersonalCalendars with { Calendars = [calendar with { Name = old }] });
        await f.Start();
        Assert.Equal("calendar.example.invalid", Assert.Single(f.Model.PersonalItems(new(2032, 4, 6))).Event.CalendarTitle);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void OptionalCalendarSourcesSurviveSavingAndLoading(string? empty)
    {
        const string prefix = "https://feed.example.invalid/";
        var address = prefix + new string('予', 1000) + new string('a', CalendarAddress.MaximumLength - prefix.Length - 3000);
        Assert.True(CalendarAddress.TryRead(address, out var uri, out _));
        Assert.False(CalendarAddress.TryRead(address + "a", out _, out _));
        var settings = new PersonalCalendarSettings { Enabled = true, Calendars = [
            new(Guid.NewGuid(), "架空の予定表") { Address = uri.AbsoluteUri },
            new(Guid.NewGuid(), "架空のファイル") { File = "fictional.ics", Shown = false }
        ] };
        var json = System.Text.Json.Nodes.JsonNode.Parse(DataCodec.Encode(settings))!;
        var rows = json["calendars"]!.AsArray();
        void Optional(int index, string key)
        {
            if (empty is null) rows[index]!.AsObject().Remove(key);
            else rows[index]![key] = empty;
        }
        Optional(0, "file");
        Optional(1, "address");
        var old = DataCodec.Decode<PersonalCalendarSettings>(Encoding.UTF8.GetBytes(json.ToJsonString()));
        Assert.True(old.Valid);
        var saved = DataCodec.Decode<PersonalCalendarSettings>(DataCodec.Encode(old));
        Assert.True(saved.Valid);
        Assert.Equal(settings.Calendars.ToArray(), saved.Calendars.ToArray());
    }

    [Fact]
    public async Task OfflineCalendarKeepsOnlyUsedFieldsAndDistinctRecurringIds()
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true);
        var first = FictionalFeed + "/one";
        var second = FictionalFeed + "/two";
        f.Server.Body = Feed("予定 " + FictionalFeed, more:
            $"BEGIN:VEVENT\r\nUID:{second}\r\nDTSTART:20320406\r\nSUMMARY:別の予定\r\nEND:VEVENT\r\n" +
            $"BEGIN:VEVENT\r\nUID:{first}\r\nRECURRENCE-ID:20320413T090000\r\nSTATUS:CANCELLED\r\nEND:VEVENT\r\n")
            .Replace("UID:a\r\n", $"UID:{first}\r\n")
            .Replace("SUMMARY:予定", $"DESCRIPTION:架空の説明\r\nSUMMARY;ALTREP=\"{FictionalFeed}\":予定");
        var calendar = await f.Add();
        var store = new PersonalCalendarStore(f.App.Root, f.App.Protector);
        var bytes = (await store.LoadContentAsync(calendar.Id))!.Content;
        var text = Encoding.UTF8.GetString(bytes);
        Assert.DoesNotContain("架空の説明", text);
        Assert.DoesNotContain(FictionalFeed, text);
        Assert.DoesNotContain("ALTREP", text);
        var before = f.Titles();
        Assert.Equal(2, before.Length);
        Assert.All(f.Model.PersonalItems(new(2032, 4, 6)), item => Assert.DoesNotContain(FictionalFeed, item.Event.Id));
        Assert.Empty(f.Titles("2032-04-13"));
        f.Server.Offline = true;
        await f.Start();
        Assert.Equal(before, f.Titles());
        Assert.Empty(f.Titles("2032-04-13"));
    }

    [Fact]
    public async Task ForwardedSubscriptionStaysHiddenAfterOfflineRestart()
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true);
        const string prefix = "https://f.invalid/?u=";
        var link = prefix + Uri.EscapeDataString(FictionalFeed);
        f.Server.Body = Feed($"予定 ({link})").Replace("架空の予定表", link);
        var calendar = await f.Add();
        Assert.Equal("f.invalid", calendar.Name);
        var store = new PersonalCalendarStore(f.App.Root, f.App.Protector);
        var shortened = (prefix + FictionalFeed)[..(PersonalCalendar.MaximumName - 1)] + "…";
        await store.SaveAsync(f.Model.PersonalCalendars with { Calendars = [calendar with { Name = shortened }] });
        f.Server.Offline = true;
        await f.Start();
        var item = Assert.Single(f.Model.PersonalItems(new(2032, 4, 6))).Event;
        Assert.Equal("予定 (f.invalid)", item.Title);
        Assert.Equal("f.invalid", item.CalendarTitle);
    }

    [Fact]
    public async Task MixedJapaneseSubscriptionStaysHiddenAfterOfflineRestart()
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true);
        const string address = "https://calendar.example.invalid/%E9%83%A8%E6%B4%BB/calendar";
        const string echo = "https://calendar.example.invalid/%E9%83%A8活/calendar";
        f.Server.Body = Feed($"予定 {echo}と{address}は4/1まで").Replace("架空の予定表", echo + "は4/1まで");
        var calendar = await f.Add(address);
        Assert.Equal("calendar.example.invalid", calendar.Name);
        var store = new PersonalCalendarStore(f.App.Root, f.App.Protector);
        await store.SaveAsync(f.Model.PersonalCalendars with { Calendars = [calendar with { Name = echo + "は4/1まで" }] });
        f.Server.Offline = true;
        await f.Start();
        var item = Assert.Single(f.Model.PersonalItems(new(2032, 4, 6))).Event;
        Assert.Equal("予定 calendar.example.invalid", item.Title);
        Assert.Equal("calendar.example.invalid", item.CalendarTitle);
    }

    [Fact]
    public async Task SharedAddressIsHiddenBeforeShorteningAndOnLegacyReload()
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true);
        const string address = "https://c.example.invalid/a@b?key=fictional";
        const string echo = "WEBCAL://C.example.invalid:443/a%40b?key=fiction%61l";
        const string other = "https://c.example.invalid/a@b?key=fictional-more";
        f.Server.Body = Feed($"会議（{echo}） {other}").Replace("架空の予定表", "架空の予定表の名前 " + echo)
            .Replace("DURATION:", $"LOCATION:架空室 {address}。\r\nDURATION:");
        var calendar = await f.Add(address);
        Assert.Equal("架空の予定表の名前 c.example.invalid", calendar.Name);
        Assert.Equal("このカレンダーは登録済みです。", await f.Model.AddPersonalAddressAsync(echo, ""));
        Assert.Single(f.Server.Requests);
        void Check()
        {
            var item = Assert.Single(f.Model.PersonalItems(new(2032, 4, 6))).Event;
            Assert.Equal("会議（c.example.invalid） c.example.invalid", item.Title); Assert.Equal("架空室 c.example.invalid。", item.Location);
            Assert.DoesNotContain("fiction", item.CalendarTitle);
        }
        Check();
        var store = new PersonalCalendarStore(f.App.Root, f.App.Protector);
        await store.SaveAsync(f.Model.PersonalCalendars with { Calendars = [calendar with { Name = echo }] });
        f.Server.Offline = true; await f.Start(); Check(); await f.Refresh();
        Assert.Equal("c.example.invalid", Assert.Single(f.Model.PersonalFailures).Name);
        var error = f.Model.PersonalStatus(calendar.Id).Failure;
        Assert.Contains("接続できません", error); Assert.DoesNotContain("fiction", error);
        Assert.True(await f.Model.EditPersonalCalendarAsync(calendar.Id, item => item with { Name = "確認 " + address }));
        Assert.Equal("確認 c.example.invalid", Assert.Single((await store.LoadAsync()).Calendars).Name);
    }

    [Theory]
    [InlineData("SUMMARY:開始なし")]
    [InlineData("DTSTART:20320406T090000\nRRULE:FREQ=broken\nRDATE:20320407T090000")]
    public async Task UnreadableUpdatesKeepTheSavedEventsAndValidators(string lines)
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true);
        var calendar = await f.Add(); var previous = f.Model.PersonalStatus(calendar.Id);
        var file = Assert.Single(Directory.GetFiles(f.Folder, "*.calendar")); var bytes = await File.ReadAllBytesAsync(file);
        f.Clock.Now += TimeSpan.FromMinutes(20);
        f.Server.Tag = "\"fictional-2\""; f.Server.Body = $"BEGIN:VCALENDAR\nBEGIN:VEVENT\nUID:a\n{lines}\nEND:VEVENT\nEND:VCALENDAR";
        await f.Refresh();
        Assert.Equal(calendar.Id, Assert.Single(f.Model.PersonalFailures).Id);
        Assert.Contains("1件も", f.Model.PersonalStatus(calendar.Id).Failure);
        Assert.Equal(previous.UpdatedAt, f.Model.PersonalStatus(calendar.Id).UpdatedAt);
        Assert.Equal(["架空の面談 09:00〜10:00"], f.Titles()); Assert.Equal(bytes, await File.ReadAllBytesAsync(file));
        Assert.NotNull(await f.Model.AddPersonalAddressAsync("https://b.example.invalid/no.ics", ""));
        Assert.Single(f.Model.PersonalCalendars.Calendars);
        await f.Start(); Assert.Equal(["架空の面談 09:00〜10:00"], f.Titles());
        f.Server.Tag = "\"fictional-1\""; await f.Refresh();
        Assert.Equal(f.Server.Tag, f.Server.Requests[^1].Tag); Assert.Empty(f.Model.PersonalFailures);
    }

    [Theory]
    [InlineData("")]
    [InlineData("BEGIN:VEVENT\nUID:a\nSTATUS:CANCELLED\nEND:VEVENT\n")]
    [InlineData("METHOD:CANCEL\nBEGIN:VEVENT\nUID:a\nDTSTART:20320406\nEND:VEVENT\n")]
    public async Task EmptyAndCancelledCalendarsReplaceTheSavedEvents(string body)
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true); var calendar = await f.Add();
        Assert.Single(f.Titles()); f.Server.Tag = null;
        f.Server.Body = $"BEGIN:VCALENDAR\nVERSION:2.0\n{body}END:VCALENDAR"; await f.Refresh();
        Assert.Empty(f.Model.PersonalFailures); Assert.Empty(f.Titles());
        var status = f.Model.PersonalStatus(calendar.Id);
        Assert.Equal((0, 0), (status.Events, status.Unreadable)); Assert.NotNull(status.UpdatedAt);
        await f.Start(); Assert.Empty(f.Titles()); Assert.NotNull(f.Model.PersonalStatus(calendar.Id).UpdatedAt);
    }

    [Fact]
    public async Task AValidLocalEventSurvivesUnsupportedRepetitionAndFutureCancellation()
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true);
        var path = Path.Combine(f.App.Root, "架空の予定.ics");
        await File.WriteAllTextAsync(path, Feed(more: "BEGIN:VEVENT\r\nUID:b\r\nDTSTART:20320406T110000\r\nRRULE:FREQ=DAILY\r\nEXRULE:FREQ=WEEKLY\r\nEND:VEVENT\r\n"
            + "BEGIN:VEVENT\r\nUID:a\r\nRECURRENCE-ID;RANGE=THISANDFUTURE:20320413T000000Z\r\nSTATUS:CANCELLED\r\nEND:VEVENT\r\n"));
        Assert.Null(await f.Model.AddPersonalFileAsync(path)); var calendar = Assert.Single(f.Model.PersonalCalendars.Calendars);
        var status = f.Model.PersonalStatus(calendar.Id);
        Assert.Equal((1, 1), (status.Events, status.Unreadable)); Assert.Equal(["架空の面談 09:00〜10:00"], f.Titles());
        Assert.Empty(f.Titles("2032-04-20"));
        await File.WriteAllTextAsync(path, "BEGIN:VCALENDAR\nBEGIN:VEVENT\nUID:a\nEND:VEVENT\nEND:VCALENDAR");
        await f.Refresh(); Assert.Single(f.Model.PersonalFailures); await f.Start(); Assert.Single(f.Titles());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptedSecondWriteDoesNotRegisterOrLeaveContent(bool cancel)
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true);
        var path = Path.Combine(f.Folder, "settings.bin"); var before = await File.ReadAllBytesAsync(path);
        using var stop = new CancellationTokenSource(); var calls = 0;
        f.App.Protector.BeforeUnprotect = () =>
        {
            if (++calls != 2) return;
            if (cancel) stop.Cancel(); else throw new IOException("Fictional write failure");
        };
        try
        {
            var reason = await f.Model.AddPersonalAddressAsync(FictionalFeed, Uri.EscapeDataString(FictionalFeed), stop.Token);
            Assert.Contains(cancel ? "中止" : "保存できません", reason);
        }
        finally { f.App.Protector.BeforeUnprotect = null; }
        Assert.Equal(2, calls); Assert.Equal(before, await File.ReadAllBytesAsync(path));
        Assert.Empty(Directory.GetFiles(f.Folder, "*.calendar*")); Assert.Empty(f.Model.PersonalCalendars.Calendars);
        f.Clock.Now = DateTimeOffset.Parse("2033-04-02T08:00:00+09:00"); await f.Start();
        Assert.Empty(f.Model.PersonalCalendars.Calendars); Assert.Empty(f.Titles()); await f.Add();
    }

    [Fact]
    public async Task LockedContentIsRetriedAfterRemovalAndPeriodChange()
    {
        if (!OperatingSystem.IsWindows()) return; // Windows enforces FileShare.Delete on removal.
        await using var f = new PersonalFixture(); await f.Start(enable: true); var calendar = await f.Add();
        var content = Assert.Single(Directory.GetFiles(f.Folder, "*.calendar"));
        using (File.Open(content, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.True(await f.Model.RemovePersonalCalendarAsync(calendar.Id));
            Assert.True(File.Exists(content)); Assert.Empty(f.Titles());
            Assert.Empty(f.Model.PersonalCalendars.Calendars); Assert.Contains("削除できません", f.Model.PersonalMessage);
        }
        f.Clock.Now = DateTimeOffset.Parse("2032-10-02T08:00:00+09:00"); await f.Start();
        Assert.Empty(f.Model.PersonalCalendars.Calendars); Assert.False(File.Exists(content));
    }

    [Fact]
    public async Task RestartRetriesDeletionOnlyAfterSettingsAreReadable()
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true);
        var first = await f.Add(); var second = await f.Add("https://b.example.invalid/other.ics");
        var firstPath = Path.Combine(f.Folder, first.Id.ToString("N") + ".calendar");
        var secondPath = Path.Combine(f.Folder, second.Id.ToString("N") + ".calendar");
        Assert.True(File.Exists(firstPath)); Assert.True(File.Exists(secondPath));
        // Stop after the registration was removed, before deleting its content.
        var store = new PersonalCalendarStore(f.App.Root, f.App.Protector);
        await store.SaveAsync(f.Model.PersonalCalendars with { Calendars = [second] });
        var settings = Path.Combine(f.Folder, "settings.bin"); var saved = await File.ReadAllBytesAsync(settings);
        await File.WriteAllBytesAsync(settings, new byte[40]); await f.Start();
        Assert.Equal(PersonalCalendarStorage.Unavailable, f.Model.PersonalStorage); Assert.True(File.Exists(firstPath)); Assert.True(File.Exists(secondPath));
        await File.WriteAllBytesAsync(settings, saved); await f.Start();
        Assert.False(File.Exists(firstPath)); Assert.True(File.Exists(secondPath));
        Assert.Equal(second.Id, Assert.Single(f.Model.PersonalCalendars.Calendars).Id); Assert.Single(f.Titles());
    }

    [Fact]
    public async Task FailedResetStillDeletesContentAndRetriesSettingsOnStartup()
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true); await f.Add();
        var settings = Path.Combine(f.Folder, "settings.bin"); var key = Path.Combine(f.Folder, "key.bin");
        var saved = await File.ReadAllBytesAsync(settings); File.Delete(settings); Directory.CreateDirectory(settings);
        await f.Start(); Assert.Equal(PersonalCalendarStorage.Unavailable, f.Model.PersonalStorage);
        Assert.Single(Directory.GetFiles(f.Folder, "*.calendar")); Assert.True(File.Exists(key));
        await f.Model.ResetPersonalEventsAsync();
        Assert.Equal(PersonalCalendarStorage.Unavailable, f.Model.PersonalStorage);
        Assert.Empty(Directory.GetFiles(f.Folder, "*.calendar")); Assert.False(File.Exists(key));
        Directory.Delete(settings); await File.WriteAllBytesAsync(settings, saved); await f.Start();
        Assert.Equal(PersonalCalendarStorage.Ready, f.Model.PersonalStorage); Assert.Empty(f.Model.PersonalCalendars.Calendars);
        Assert.Empty(Directory.GetFiles(f.Folder));
    }

    [Fact]
    public async Task UpdatesAreConditionalAndNotRepeatedTooSoon()
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true); var calendar = await f.Add();
        await f.Refresh(force: false); Assert.Single(f.Server.Requests);
        f.Clock.Now += TimeSpan.FromMinutes(16); await f.Refresh(force: false);
        Assert.Equal("\"fictional-1\"", f.Server.Requests[1].Tag); Assert.Equal(f.Clock.Now, f.Model.PersonalStatus(calendar.Id).UpdatedAt); Assert.Single(f.Titles());
        f.Server.Body = Feed("変更後"); f.Server.Tag = "\"fictional-2\"";
        await f.Refresh(); Assert.Equal(["変更後 09:00〜10:00"], f.Titles()); Assert.Equal(3, f.Server.Requests.Count);
        // A page that is not a calendar never replaces the events.
        f.Server.Tag = null; f.Server.Body = "<html>架空のサインイン</html>"; await f.Refresh();
        Assert.Contains(".ics", f.Model.PersonalStatus(calendar.Id).Failure); Assert.Equal(["変更後 09:00〜10:00"], f.Titles());
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "権限")]
    [InlineData(HttpStatusCode.NotFound, "見つかりません")]
    [InlineData(HttpStatusCode.InternalServerError, "取得できません")]
    public async Task ACalendarThatCannotBeReadIsNotRegistered(HttpStatusCode code, string message)
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true); f.Server.Status = code;
        Assert.Contains(message, await f.Model.AddPersonalAddressAsync(FictionalFeed, "")); Assert.Empty(f.Model.PersonalCalendars.Calendars);
    }

    [Fact]
    public async Task RedirectsStayOnHttpsAndEnd()
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true);
        static HttpResponseMessage To(string target) { var response = new HttpResponseMessage(HttpStatusCode.Found); response.Headers.Location = new(target, UriKind.RelativeOrAbsolute); return response; }
        f.Server.Pages["https://a.example.invalid/one"] = () => To("/two"); f.Server.Pages["https://a.example.invalid/two"] = () => To(FictionalFeed);
        f.Server.Pages["https://a.example.invalid/plain"] = () => To("http://a.example.invalid/calendar.ics"); f.Server.Pages["https://a.example.invalid/loop"] = () => To("/loop");
        await f.Add("https://a.example.invalid/one"); Assert.Equal(3, f.Server.Requests.Count);
        Assert.Contains("転送先", await f.Model.AddPersonalAddressAsync("https://a.example.invalid/plain", ""));
        Assert.Contains("転送先", await f.Model.AddPersonalAddressAsync("https://a.example.invalid/loop", "")); Assert.Equal(10, f.Server.Requests.Count);
        foreach (var refused in new[] { "", "http://a.example.invalid/x.ics", "file:///c:/x.ics", "calendar", "https://user:secret@a.example.invalid/x.ics", "https://a.example.invalid/" + new string('x', 5000) })
            Assert.NotNull(await f.Model.AddPersonalAddressAsync(refused, ""));
        Assert.Equal(10, f.Server.Requests.Count); Assert.Equal("このカレンダーは登録済みです。", await f.Model.AddPersonalAddressAsync("https://a.example.invalid/one", ""));
    }

    [Fact]
    public async Task ALocalFileIsReadAgainAndKeepsTheLastContentWhenItIsGone()
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true);
        var path = Path.Combine(f.App.Root, "架空の書き出し.ics"); await File.WriteAllTextAsync(path, Feed().Replace("X-WR-CALNAME:架空の予定表\r\n", ""));
        Assert.Null(await f.Model.AddPersonalFileAsync(path)); var calendar = f.Model.PersonalCalendars.Calendars[0];
        Assert.Equal(("架空の書き出し", "架空の書き出し.ics"), (calendar.Name, calendar.Source)); Assert.Empty(f.Server.Requests);
        await File.WriteAllTextAsync(path, Feed("書き直し")); await f.Refresh(); Assert.Equal(["書き直し 09:00〜10:00"], f.Titles());
        File.Delete(path); await f.Refresh(); Assert.Contains("見つかりません", f.Model.PersonalStatus(calendar.Id).Failure); Assert.Equal(["書き直し 09:00〜10:00"], f.Titles());
        Assert.NotNull(await f.Model.AddPersonalFileAsync(path));
    }

    [Fact]
    public async Task HidingRemovingAndTurningOffTakeTheEventsAway()
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true);
        var first = await f.Add(name: "学校外"); f.Server.Body = Feed("二つ目", "20320406T090000"); f.Server.Tag = null; var second = await f.Add("https://b.example.invalid/x.ics");
        Assert.Equal("学校外", first.Name); Assert.NotEqual(first.Color, second.Color); Assert.Equal(2, f.Titles().Length); Assert.Equal(2, Directory.GetFiles(f.Folder, "*.calendar").Length);
        await f.Model.EditPersonalCalendarAsync(first.Id, calendar => calendar with { Shown = false, Name = "隠した" });
        Assert.Equal(["二つ目 09:00〜10:00"], f.Titles()); var requests = f.Server.Requests.Count; await f.Refresh(); Assert.Equal(requests + 1, f.Server.Requests.Count);
        await f.Model.EditPersonalCalendarAsync(first.Id, calendar => calendar with { Shown = true }); Assert.Equal(2, f.Titles().Length);
        Assert.False(await f.Model.EditPersonalCalendarAsync(first.Id, calendar => calendar with { Name = " " })); Assert.Equal(2, f.Titles().Length);

        Assert.Equal("隠した", f.Model.PersonalCalendars.Calendars.Single(calendar => calendar.Id == first.Id).Name);
        var saved = await new PersonalCalendarStore(f.App.Root, f.App.Protector).LoadAsync();
        Assert.Equal("隠した", saved.Calendars.Single(calendar => calendar.Id == first.Id).Name);
        await f.Model.RemovePersonalCalendarAsync(first.Id); Assert.Equal(["二つ目 09:00〜10:00"], f.Titles()); Assert.Single(Directory.GetFiles(f.Folder, "*.calendar"));
        await f.Model.SavePersonalCalendarsAsync(settings => settings with { Enabled = false });
        Assert.Empty(f.Titles()); Assert.Empty(Directory.GetFiles(f.Folder, "*.calendar")); Assert.Single(f.Model.PersonalCalendars.Calendars);
        requests = f.Server.Requests.Count; await f.Refresh(); Assert.Equal(requests, f.Server.Requests.Count);
        await f.Model.SavePersonalCalendarsAsync(settings => settings with { Enabled = true }); await f.Model.PersonalSettled; Assert.Equal(["二つ目 09:00〜10:00"], f.Titles());
    }

    [Fact]
    public async Task ARemovedCalendarDoesNotReturnWhenItsUpdateEnds()
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true); var calendar = await f.Add();
        f.Server.Started = new(); f.Server.Release = new(); f.Server.Body = Feed("遅い結果"); f.Server.Tag = null;
        f.Model.RefreshPersonalEvents(force: true); await f.Server.Started.Task; Assert.True(f.Model.PersonalStatus(calendar.Id).Updating);
        await f.Model.RemovePersonalCalendarAsync(calendar.Id); f.Server.Release.SetResult(); await f.Model.PersonalSettled;
        Assert.Empty(f.Titles()); Assert.Empty(Directory.GetFiles(f.Folder, "*.calendar"));
    }

    [Fact]
    public async Task LockingWindowsTakesEverythingOutOfMemoryUntilItIsUnlocked()
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true); await f.Add(); Assert.Single(f.Titles());
        await f.Model.SetLockedAsync(true);
        Assert.Empty(f.Titles()); Assert.Empty(f.Model.PersonalCalendars.Calendars); Assert.NotNull(await f.Model.AddPersonalAddressAsync("https://b.example.invalid/x.ics", ""));
        Assert.False(await f.Model.SavePersonalCalendarsAsync(settings => settings with { Enabled = false }));
        await f.Model.SetLockedAsync(false); await f.Model.PersonalSettled; Assert.Single(f.Titles()); Assert.True(f.Model.PersonalCalendars.Enabled);
    }

    [Fact]
    public async Task PersonalEventsOutliveTheSchoolData()
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true); await f.Add();
        f.Clock.Now = DateTimeOffset.Parse("2032-10-02T08:00:00+09:00"); await f.Start();
        Assert.Equal(["架空の面談 09:00〜10:00"], f.Titles("2032-10-05"));
    }

    [Fact]
    public async Task SettingsThatCannotBeReadAreKeptUntilTheUserResetsThem()
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true); await f.Add();
        var file = Path.Combine(f.Folder, "settings.bin"); var original = await File.ReadAllBytesAsync(file); await File.WriteAllBytesAsync(file, new byte[40]);
        await f.Start(); Assert.Equal(PersonalCalendarStorage.Unavailable, f.Model.PersonalStorage); Assert.NotNull(f.Model.PersonalMessage);
        Assert.False(await f.Model.SavePersonalCalendarsAsync(settings => settings with { Enabled = true })); Assert.Equal(new byte[40], await File.ReadAllBytesAsync(file));
        await File.WriteAllBytesAsync(file, original); await f.Model.RetryPersonalEventsAsync(); await f.Model.PersonalSettled; Assert.Single(f.Titles());
        // A lost key can only be solved by starting again.
        File.Delete(Path.Combine(f.Folder, "key.bin")); await f.Start(); Assert.Equal(PersonalCalendarStorage.Unavailable, f.Model.PersonalStorage);
        await f.Model.ResetPersonalEventsAsync(); Assert.Equal(PersonalCalendarStorage.Ready, f.Model.PersonalStorage); Assert.Empty(f.Model.PersonalCalendars.Calendars); Assert.Empty(Directory.GetFiles(f.Folder));
        await f.Model.SavePersonalCalendarsAsync(settings => settings with { Enabled = true }); await f.Add(); await f.Start(); Assert.Single(f.Titles());
    }

    [Fact]
    public async Task RegistrationIsLimitedAndColorsFollowTheCalendar()
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true); f.Server.Tag = null;
        f.Server.Body = Feed().Replace("X-WR-CALNAME", "X-APPLE-CALENDAR-COLOR:#102030\r\nX-WR-CALNAME");
        var own = await f.Add(); Assert.Equal(PersonalCalendar.OwnColor, own.Color); Assert.Equal(new PersonalEventColor(16 / 255.0, 32 / 255.0, 48 / 255.0), f.Model.PersonalItems(new(2032, 4, 6))[0].Event.Color);
        await f.Model.EditPersonalCalendarAsync(own.Id, calendar => calendar with { Color = "red" }); Assert.Equal(PersonalCalendar.Rgb("red"), f.Model.PersonalItems(new(2032, 4, 6))[0].Event.Color);
        for (var index = 1; index < PersonalCalendarSettings.MaximumCalendars; index++) await f.Add($"https://b.example.invalid/{index}.ics");
        Assert.Contains("10件", await f.Model.AddPersonalAddressAsync("https://b.example.invalid/more.ics", ""));
    }

    [Fact]
    public async Task HidingACalendarWhileReadingDiscardsThatRequestEvenAfterShowingItAgain()
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true); var calendar = await f.Add();
        var path = Assert.Single(Directory.GetFiles(f.Folder, "*.calendar")); var original = await File.ReadAllBytesAsync(path);
        f.Server.Started = new(); f.Server.Release = new(); f.Server.Body = Feed("遅い結果"); f.Server.Tag = null;
        f.Model.RefreshPersonalEvents(force: true); await f.Server.Started.Task.WaitAsync(Soon);
        try
        {
            await f.Model.EditPersonalCalendarAsync(calendar.Id, item => item with { Shown = false });
            await f.Model.EditPersonalCalendarAsync(calendar.Id, item => item with { Shown = true });
        }
        finally { f.Server.Release.TrySetResult(); }
        await f.Model.PersonalSettled;
        Assert.Equal(original, await File.ReadAllBytesAsync(path)); Assert.False(f.Model.PersonalStatus(calendar.Id).Updating);
        await f.Start(); Assert.Equal(["架空の面談 09:00〜10:00"], f.Titles());
    }

    [Fact]
    public async Task CalendarCleanupLeavesUnrelatedNamesAndBackupsAlone()
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true); var saved = await f.Add();
        var names = new[] { "notes.calendar", "settings.bin.notes.tmp", saved.Id.ToString("N") + ".calendar.backup" };
        foreach (var name in names) await File.WriteAllTextAsync(Path.Combine(f.Folder, name), "架空メモ");
        var orphan = Path.Combine(f.Folder, Guid.NewGuid().ToString("N") + ".calendar." + Guid.NewGuid().ToString("N") + ".tmp");
        await File.WriteAllTextAsync(orphan, "架空の一時データ");
        await f.Model.RemovePersonalCalendarAsync(saved.Id);
        Assert.False(File.Exists(orphan));
        foreach (var name in names) Assert.Equal("架空メモ", await File.ReadAllTextAsync(Path.Combine(f.Folder, name)));
    }

    [Theory]
    [InlineData("enabled")]
    [InlineData("calendars")]
    public async Task IncompleteCalendarSettingsDoNotAuthorizeDeletingTheSavedFeed(string field)
    {
        await using var f = new PersonalFixture(); await f.Start(enable: true); await f.Add();
        var path = Assert.Single(Directory.GetFiles(f.Folder, "*.calendar"));
        var original = await File.ReadAllBytesAsync(path);
        var settings = System.Text.Json.Nodes.JsonNode.Parse(DataCodec.Encode(f.Model.PersonalCalendars))!.AsObject();
        Assert.True(settings.Remove(field));
        using var cipher = new EnvelopeCipher(f.App.Protector.Unprotect(await File.ReadAllBytesAsync(Path.Combine(f.Folder, "key.bin"))));
        await File.WriteAllBytesAsync(Path.Combine(f.Folder, "settings.bin"), cipher.Encrypt(DataCodec.Encode(settings), "personal-calendar-settings"));
        await f.Start();
        Assert.Equal(original, await File.ReadAllBytesAsync(path));
    }
}
