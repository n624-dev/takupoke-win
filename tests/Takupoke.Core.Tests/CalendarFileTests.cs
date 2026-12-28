using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Takupoke.Core;
using Xunit;

namespace Takupoke.Core.Tests;

public sealed class CalendarFileTests
{
    private static readonly JsonNode Reference = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "calendar-recurrence.json")))!;
    private static CalendarFile Parse(string text) => CalendarFile.Parse(Encoding.UTF8.GetBytes(text));
    private static CalendarFile Calendar(params string[] events) => Parse("BEGIN:VCALENDAR\r\nVERSION:2.0\r\n" + string.Join("\r\n", events.Select(value => "BEGIN:VEVENT\r\n" + value.Replace("\n", "\r\n") + "\r\nEND:VEVENT")) + "\r\nEND:VCALENDAR\r\n");
    private static DateOnly Day(string value) => DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static CalendarFileEvents Events(CalendarFile file, string from = "2032-01-01", string to = "2033-01-01") => file.Events("fictional", "架空カレンダー", null, Day(from), Day(to));
    private static string Text(PersonalEvent value) => value.Span switch
    {
        PersonalEventSpan.Timed timed => FormattableString.Invariant($"{timed.Start.ToOffset(TimeSpan.FromHours(9)):MM-dd HH:mm}/{timed.End.ToOffset(TimeSpan.FromHours(9)):MM-dd HH:mm}"),
        PersonalEventSpan.AllDay days => days.First.Iso()[5..] + "/" + days.Last.Iso()[5..], _ => ""
    };

    [Fact]
    public void RepetitionsMatchAnIndependentLibrary()
    {
        var rules = Reference["rules"]!.AsArray(); Assert.True(rules.Count > 400);
        var failures = new List<string>(); var filled = 0;
        foreach (var row in rules)
        {
            string Value(string key) => row![key]!.GetValue<string>();
            var file = Calendar($"UID:a\nDTSTART:{Value("start")}\nRRULE:{Value("rule")}"); Assert.Equal(0, file.Unreadable);
            var found = Events(file, Value("from"), Value("to")); Assert.True(found.Complete);
            var actual = found.Events.Select(item => ((PersonalEventSpan.Timed)item.Span).Start.ToOffset(TimeSpan.FromHours(9)).ToString("yyyyMMdd'T'HHmm", CultureInfo.InvariantCulture)).ToArray();
            var expected = row!["starts"]!.AsArray().Select(item => item!.GetValue<string>()).ToArray();
            if (expected.Length > 0) filled++;
            if (!expected.SequenceEqual(actual)) failures.Add($"{row.ToJsonString()} => {string.Join(",", actual)}");
        }
        Assert.True(filled > 200); Assert.True(failures.Count == 0, failures.Count + "\n" + string.Join("\n", failures.Take(5)));
    }

    [Fact]
    public void ZonesExceptionsAndMovedEventsMatchAnIndependentLibrary()
    {
        var file = Parse(Reference["calendar"]!.GetValue<string>()); Assert.Equal(0, file.Unreadable);
        var actual = Events(file).Events.Select(item => (item.Title, item.Span switch
        {
            PersonalEventSpan.Timed timed => FormattableString.Invariant($"{timed.Start.UtcDateTime:yyyy-MM-ddTHH:mm}Z/{timed.End.UtcDateTime:yyyy-MM-ddTHH:mm}Z"),
            PersonalEventSpan.AllDay days => days.First.Iso() + "/" + days.Last.Iso(), _ => ""
        })).Order().ToArray();
        var expected = Reference["events"]!.AsArray().Select(row => (row![0]!.GetValue<string>(), row[1]!.GetValue<string>() + "/" + row[2]!.GetValue<string>())).Order().ToArray();
        Assert.True(expected.Length > 50); Assert.Equal(expected, actual);
    }

    [Fact]
    public void TextIsUnfoldedUnescapedAndCleaned()
    {
        var folded = Encoding.UTF8.GetBytes("BEGIN:VCALENDAR\r\nX-WR-CALNAME:架空の\\,予定表\r\nX-APPLE-CALENDAR-COLOR:#336699FF\r\nBEGIN:VEVENT\r\nUID:a\r\nDTSTART:20320401T090000\r\nSUMMARY;X-NOTE=\"a:b;c\":面");
        // The folded line cuts one character in the middle.
        var tail = Encoding.UTF8.GetBytes("談\r\nLOCATION:架空室\\n２階\\; 奥\\\\ \u202E\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n");
        byte[] bytes = [0xEF, 0xBB, 0xBF, .. folded, tail[0], (byte)'\r', (byte)'\n', (byte)' ', .. tail[1..]];
        var file = CalendarFile.Parse(bytes);
        Assert.Equal("架空の,予定表", file.Name); Assert.Equal(new PersonalEventColor(0x33 / 255.0, 0x66 / 255.0, 0x99 / 255.0), file.Color);
        var value = Assert.Single(Events(file).Events);
        Assert.Equal(("面談", "架空室 ２階; 奥\\", "架空カレンダー"), (value.Title, value.Location, value.CalendarTitle));
        Assert.Equal("04-01 09:00/04-01 09:00", Text(value));
        var untitled = Events(Calendar("DTSTART;VALUE=DATE:20320401\nSUMMARY:  \nLOCATION:")).Events[0];
        Assert.Equal(("（タイトルなし）", null), (untitled.Title, untitled.Location));
        Assert.Equal(4000, new StringInfo(Events(Calendar("DTSTART:20320401T090000\nSUMMARY:" + new string('架', 5000))).Events[0].Title).LengthInTextElements);
    }

    [Theory]
    [InlineData("DTSTART;VALUE=DATE:20320401\nDTEND;VALUE=DATE:20320401", "04-01/04-01")]
    [InlineData("DTSTART;VALUE=DATE:20320401\nDURATION:P2D", "04-01/04-02")]
    [InlineData("DTSTART;TZID=Tokyo Standard Time:20320401T000000\nDTEND;TZID=Tokyo Standard Time:20320403T000000\nX-MICROSOFT-CDO-ALLDAYEVENT:TRUE", "04-01/04-02")]
    [InlineData("DTSTART:20320401T000000Z\nDURATION:P1DT1H", "04-01 09:00/04-02 10:00")]
    [InlineData("DTSTART;TZID=America/New_York:20320314T023000\nDURATION:PT1H", "03-14 16:30/03-14 17:30")]
    [InlineData("DTSTART;TZID=America/New_York:20321107T013000\nDURATION:PT1H", "11-07 14:30/11-07 15:30")]
    [InlineData("DTSTART;TZID=America/New_York:20320313T120000\nDURATION:P1D", "03-14 02:00/03-15 01:00")]
    public void DatesAndLengths(string lines, string expected)
    {
        var file = Calendar("UID:a\n" + lines); Assert.Equal(0, file.Unreadable);
        Assert.Equal(expected, Text(Assert.Single(Events(file).Events)));
    }

    [Theory]
    [InlineData("SUMMARY:開始なし")]
    [InlineData("DTSTART:20321301T000000")]
    [InlineData("DTSTART;TZID=Fictional/Nowhere:20320401T090000")]
    [InlineData("DTSTART:20320401T090000\nDTEND:20320401T080000")]
    [InlineData("DTSTART:20320401T090000\nDTEND;VALUE=DATE:20320402")]
    [InlineData("DTSTART:20320401T090000\nDURATION:1H")]
    [InlineData("DTSTART:20320401T090000\nEXDATE:broken")]
    public void AnUnreadableEventIsCountedAndTheOthersStay(string lines)
    {
        var file = Calendar("UID:broken\n" + lines, "UID:b\nSUMMARY:残る予定\nDTSTART:20320401T100000");
        Assert.Equal(1, file.Unreadable); Assert.Equal("残る予定", Assert.Single(Events(file).Events).Title);
    }

    [Theory]
    [InlineData("RRULE")]
    [InlineData("RRULE:FREQ=DAILY;;COUNT=2")]
    [InlineData("RRULE:FREQ=HOURLY")]
    [InlineData("RRULE:FREQ=DAILY;BYHOUR=9,15")]
    [InlineData("RRULE:FREQ=DAILY;COUNT=2;UNTIL=20320501")]
    [InlineData("RRULE:FREQ=WEEKLY;BYDAY=2MO")]
    [InlineData("RRULE:INTERVAL=2")]
    [InlineData("RRULE:FREQ=DAILY;UNTIL=soon")]
    [InlineData("RRULE:FREQ=DAILY\nRRULE:FREQ=WEEKLY")]
    [InlineData("EXRULE:FREQ=DAILY")]
    [InlineData("RRULE:FREQ=DAILY\nEXRULE:FREQ=WEEKLY")]
    [InlineData("RRULE:FREQ=broken\nRDATE:20320403T090000")]
    [InlineData("RRULE:FREQ=DAILY;COUNT=2\nRDATE;VALUE=PERIOD:20320403T090000/20320403T080000")]
    public void AnUnreadableRepetitionOmitsTheStartAndExtraDates(string line)
    {
        var file = Calendar("UID:a\nDTSTART:20320401T090000\n" + line);
        Assert.Equal(1, file.Unreadable); Assert.Equal(0, file.Count); Assert.Empty(Events(file).Events);
    }

    [Fact]
    public void TheStartBelongsToTheEventAndDaysCanNameAnExceptionOfATimedEvent()
    {
        var file = Calendar("UID:a\nDTSTART:20320401T090000\nRRULE:FREQ=WEEKLY;BYDAY=MO;UNTIL=20320419\nEXDATE;VALUE=DATE:20320412", "UID:b\nDTSTART:20320401T100000\nRDATE:20320401T100000,20320403T100000");
        Assert.Equal(["04-01 09:00/04-01 09:00", "04-05 09:00/04-05 09:00", "04-19 09:00/04-19 09:00", "04-01 10:00/04-01 10:00", "04-03 10:00/04-03 10:00"], Events(file).Events.Select(Text));
    }

    [Fact]
    public void TheNewestVersionAndMovedEventsReplaceOlderOnes()
    {
        var file = Calendar("UID:a\nSEQUENCE:2\nSUMMARY:新しい\nDTSTART:20320401T090000\nRRULE:FREQ=DAILY;COUNT=3", "UID:a\nSEQUENCE:1\nSUMMARY:古い\nDTSTART:20320401T080000",
            // Moved into the shown days from outside of them, and the other way.
            "UID:a\nRECURRENCE-ID:20320402T090000\nSUMMARY:移動\nDTSTART:20320601T090000", "UID:gone\nSTATUS:CANCELLED\nDTSTART:20320401T090000\nRRULE:FREQ=DAILY",
            "UID:alone\nRECURRENCE-ID:20320401T090000\nSUMMARY:単独\nDTSTART:20320401T110000");
        Assert.Equal(["新しい 04-01 09:00/04-01 09:00", "新しい 04-03 09:00/04-03 09:00", "単独 04-01 11:00/04-01 11:00"], Events(file, "2032-04-01", "2032-05-01").Events.Select(item => item.Title + " " + Text(item)));
        Assert.Equal(["移動"], Events(file, "2032-06-01", "2032-06-02").Events.Select(item => item.Title));
        Assert.Equal(4, Events(file).Events.Select(item => item.Id).Distinct().Count());
    }

    [Theory]
    [InlineData("https://c.example.invalid?key=a@b", "https://C.example.invalid:443/?key=a%40b#part")]
    [InlineData("https://c.example.invalid/a%40b", "webcals://C.example.invalid/%61@b")]
    [InlineData("https://c.example.invalid/Tokyo", "https://c.example.invalid/Tokyo")]
    public void AllLinksOnTheRegisteredHostShowOnlyItsName(string address, string equivalent)
    {
        const string keep = "Tokyo Asia/Tokyo https://d.example.invalid/Tokyo https://c.example.invalid/Tokyo/next";
        var text = $"BEGIN:VCALENDAR\nNAME:架空「{equivalent}」\nBEGIN:VEVENT\nUID:a\nDTSTART;TZID=Asia/Tokyo:20320401T090000\n"
            + $"SUMMARY:{keep} ({equivalent}), {address}\nLOCATION:前 {equivalent} 後\nEND:VEVENT\nEND:VCALENDAR";
        var file = CalendarFile.Parse(Encoding.UTF8.GetBytes(text), address: address);
        Assert.Equal("架空「c.example.invalid」", file.Name);
        var item = Assert.Single(Events(file).Events);
        Assert.Equal("Tokyo Asia/Tokyo https://d.example.invalid/Tokyo c.example.invalid (c.example.invalid), c.example.invalid", item.Title); Assert.Equal("前 c.example.invalid 後", item.Location);
        Assert.Equal("04-01 09:00/04-01 09:00", Text(item));
        var distinct = "https://c.example.invalid/a/b?x=1&y=2";
        Assert.Equal("c.example.invalid", CalendarAddress.Hide(distinct, "https://c.example.invalid/a%2Fb?x=1%26y=2"));
    }

    [Fact]
    public void AllDayExceptionsAndUntilUseTheParentZone()
    {
        var file = Calendar("UID:a\nDTSTART;TZID=Tokyo Standard Time:20320401T000000\nDTEND;TZID=Tokyo Standard Time:20320402T000000\nX-MICROSOFT-CDO-ALLDAYEVENT:TRUE\nRRULE:FREQ=DAILY;UNTIL=20320403T150000Z\nEXDATE:20320401T150000Z\nRDATE:20320404T150000Z",
            "UID:a\nRECURRENCE-ID;VALUE=DATE:20320403\nSEQUENCE:1\nDTSTART:20320406",
            "UID:a\nRECURRENCE-ID:20320402T150000Z\nSEQUENCE:2\nDTSTART:20320407");
        Assert.Equal(0, file.Unreadable); Assert.Equal(2, file.Count);
        Assert.Equal(["04-01/04-01", "04-04/04-04", "04-05/04-05", "04-07/04-07"], Events(file).Events.Select(Text));
        var west = Parse("BEGIN:VCALENDAR\nX-WR-TIMEZONE:America/New_York\nBEGIN:VEVENT\nUID:b\nDTSTART:20320401\nRRULE:FREQ=DAILY;COUNT=2\nEXDATE:20320402T020000Z\nEND:VEVENT\nEND:VCALENDAR");
        Assert.Equal("04-02/04-02", Text(Assert.Single(Events(west).Events)));
    }

    [Fact]
    public void CancellationsNeedOnlyTheUidAndOccurrence()
    {
        var file = Calendar("UID:a\nRECURRENCE-ID:20320402T000000Z\nSTATUS:CANCELLED",
            "UID:a\nDTSTART:20320401T090000\nRRULE:FREQ=DAILY;COUNT=2",
            "UID:b\nDTSTART:20320403\nSEQUENCE:1", "UID:b\nSEQUENCE:2\nSTATUS:CANCELLED");
        Assert.Equal(0, file.Unreadable); Assert.Equal(1, file.Count);
        Assert.Equal("04-01 09:00/04-01 09:00", Text(Assert.Single(Events(file).Events)));
    }

    [Fact]
    public void CancellingASeriesSuppressesOnlyOlderOrEqualMoves()
    {
        var file = Calendar("UID:a\nDTSTART:20320401\nRRULE:FREQ=DAILY;COUNT=3",
            "UID:a\nRECURRENCE-ID:20320401\nDTSTART:20320405\nSEQUENCE:1",
            "UID:a\nSTATUS:CANCELLED\nDTSTART:20320401\nSEQUENCE:2",
            "UID:a\nRECURRENCE-ID:20320402\nDTSTART:20320406\nSEQUENCE:2",
            "UID:a\nRECURRENCE-ID:20320403\nDTSTART:20320407\nSEQUENCE:3");
        Assert.Equal(0, file.Unreadable); Assert.Equal(1, file.Count);
        Assert.Equal("04-07/04-07", Text(Assert.Single(Events(file).Events)));
    }

    [Fact]
    public void CancelMethodIsScopedToItsCalendarAndMatchesAcrossCalendars()
    {
        const string publish = "BEGIN:VCALENDAR\nBEGIN:VEVENT\nUID:a\nDTSTART:20320401\nEND:VEVENT\nBEGIN:VEVENT\nUID:b\nDTSTART:20320402\nEND:VEVENT\nEND:VCALENDAR\n";
        const string cancel = "BEGIN:VCALENDAR\nMETHOD:CANCEL\nBEGIN:VEVENT\nUID:a\nDTSTART:20320401\nEND:VEVENT\nEND:VCALENDAR\n";
        foreach (var file in new[] { Parse(publish + cancel), Parse(cancel + publish) })
        {
            Assert.Equal(0, file.Unreadable); Assert.Equal(1, file.Count);
            Assert.Equal("04-02/04-02", Text(Assert.Single(Events(file).Events)));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("\nDTSTART:20320403T090000")]
    public void FutureCancellationCoversRulesExtrasAndMovedOccurrences(string start)
    {
        var file = Calendar("UID:a\nDTSTART:20320401T090000\nRRULE:FREQ=DAILY;COUNT=5\nRDATE:20320408T090000",
            "UID:a\nRECURRENCE-ID;RANGE=THISANDFUTURE:20320403T000000Z\nSEQUENCE:3\nSTATUS:CANCELLED" + start,
            "UID:a\nRECURRENCE-ID:20320404T090000\nSEQUENCE:2\nDTSTART:20320401T120000",
            "UID:a\nRECURRENCE-ID:20320402T090000\nDTSTART:20320409T090000");
        Assert.Equal(0, file.Unreadable); Assert.Equal(2, file.Count);
        Assert.Equal(["04-01 09:00/04-01 09:00", "04-09 09:00/04-09 09:00"], Events(file).Events.Select(Text));
    }

    [Fact]
    public void AnUnsupportedRangeEditDoesNotRecreateTheOriginalDates()
    {
        var file = Calendar("UID:a\nDTSTART:20320401\nRRULE:FREQ=DAILY;COUNT=4",
            "UID:a\nRECURRENCE-ID;RANGE=THISANDFUTURE:20320402\nDTSTART:20320405");
        Assert.Equal(1, file.Unreadable);
        Assert.Equal("04-01/04-01", Text(Assert.Single(Events(file).Events)));
    }

    [Fact]
    public void RestoringTheFirstCancelledOccurrenceDoesNotRestoreTheSeries()
    {
        var file = Calendar("UID:a\nDTSTART:20320401\nRRULE:FREQ=DAILY;COUNT=4",
            "UID:a\nRECURRENCE-ID:20320401\nDTSTART:20320409\nSEQUENCE:4",
            "UID:a\nRECURRENCE-ID;RANGE=THISANDFUTURE:20320331T150000Z\nSTATUS:CANCELLED\nSEQUENCE:3");
        Assert.Equal(0, file.Unreadable); Assert.Equal(1, file.Count);
        Assert.Equal("04-09/04-09", Text(Assert.Single(Events(file).Events)));
    }

    [Theory]
    [InlineData("P10D")]
    [InlineData("20320412T090000")]
    public void ExtraPeriodUsesItsOwnEndWhenItOverlapsALaterWeek(string end)
    {
        var file = Calendar("UID:a\nDTSTART:20320401T090000\nDURATION:PT1H\nRDATE;VALUE=PERIOD:20320402T090000/" + end);
        Assert.Equal("04-02 09:00/04-12 09:00", Text(Assert.Single(Events(file, "2032-04-08", "2032-04-15").Events)));
        Assert.Empty(Events(file, "2032-04-13", "2032-04-20").Events);
        var repeated = Calendar("UID:a\nDTSTART:20320401T090000\nDURATION:PT1H\nRRULE:FREQ=DAILY;COUNT=2\nRDATE;VALUE=PERIOD:20320402T090000/" + end);
        Assert.Equal("04-02 09:00/04-12 09:00", Text(Assert.Single(Events(repeated, "2032-04-03", "2032-04-04").Events)));
    }

    [Fact]
    public void AnEventThatStartedBeforeTheShownDaysStays()
    {
        var file = Calendar("UID:a\nDTSTART;VALUE=DATE:20200101\nDTEND;VALUE=DATE:20200111\nRRULE:FREQ=YEARLY", "UID:b\nDTSTART:20320104T230000\nDTEND:20320105T010000");
        Assert.Equal(["01-01/01-10", "01-04 23:00/01-05 01:00"], Events(file, "2032-01-05", "2032-01-06").Events.Select(Text));
        Assert.Empty(Events(file, "2032-01-11", "2032-01-12").Events);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>サインイン</html>")]
    [InlineData("BEGIN:VCALENDAR\ninvalid\nEND:VCALENDAR")]
    [InlineData("BEGIN:VCALENDAR\nBEGIN:VCALENDAR\nEND:VCALENDAR\nEND:VCALENDAR")]
    [InlineData("BEGIN:VCARD\r\nEND:VCARD\r\n")]
    [InlineData("BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nDTSTART:20320401T090000\r\n")]
    [InlineData("BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nEND:VCALENDAR\r\n")]
    public void OtherOrCutOffContentIsRejected(string text) => Assert.Throws<CalendarFileException>(() => Parse(text));

    [Fact]
    public void OtherEncodingsAndLargeFilesAreRejected()
    {
        Assert.Throws<CalendarFileException>(() => CalendarFile.Parse([.. "BEGIN:VCALENDAR\nSUMMARY:"u8, 0x97, 0x5C, 0x92, 0xE8, .. "\nEND:VCALENDAR\n"u8]));
        Assert.Throws<CalendarFileException>(() => CalendarFile.Parse(new byte[CalendarFile.MaximumBytes + 1]));
        Assert.Throws<CalendarFileException>(() => Calendar([.. Enumerable.Range(0, CalendarFile.MaximumEvents + 1).Select(index => $"UID:{index}\nDTSTART:20320401T090000")]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LiveLimitAndListedSubsetIgnoreOrderAndCalendarBoundaries(bool split)
    {
        const string first = "BEGIN:VCALENDAR\n", last = "END:VCALENDAR\n";
        var boundary = split ? last + first : "";
        var full = string.Concat(Enumerable.Range(0, CalendarFile.MaximumEvents)
            .Select(i => $"BEGIN:VEVENT\nUID:{i:D5}\nSUMMARY:{i:D5}\nDTSTART:20320401\nEND:VEVENT\n"));
        const string changes = "BEGIN:VEVENT\nUID:00000\nSEQUENCE:2\nSUMMARY:更新\nDTSTART:20320401\nEND:VEVENT\n"
            + "BEGIN:VEVENT\nUID:00001\nSEQUENCE:1\nSTATUS:CANCELLED\nEND:VEVENT\n"
            + "BEGIN:VEVENT\nUID:extra\nDTSTART:20320401\nEND:VEVENT\n";
        foreach (var body in new[] { full + boundary + changes, changes + boundary + full })
        {
            var file = Parse(first + body + last);
            Assert.Equal(CalendarFile.MaximumEvents, file.Count); Assert.Equal(0, file.Unreadable);
            var listed = Events(file); Assert.False(listed.Complete); Assert.Equal(CalendarFile.MaximumListed, listed.Events.Count);
            Assert.Equal("更新", listed.Events[0].Title); Assert.Equal("00002", listed.Events[1].Title);
            Assert.Equal("03000", listed.Events[^1].Title);
        }
    }

    [Fact]
    public void ListingLimitIsStableForReversedEvents()
    {
        var items = Enumerable.Range(0, CalendarFile.MaximumListed + 2).Select(i => $"UID:{i:D5}\nDTSTART:20320401").ToArray();
        var forward = Events(Calendar(items)); var backward = Events(Calendar([.. items.Reverse()]));
        Assert.False(forward.Complete); Assert.False(backward.Complete);
        Assert.Equal(CalendarFile.MaximumListed, forward.Events.Count); Assert.Equal(forward.Events, backward.Events);
    }

    [Fact]
    public void TooManyOrEndlessEventsAreReportedAsIncomplete()
    {
        var many = Calendar([.. Enumerable.Range(0, 40).Select(index => $"UID:{index}\nDTSTART:20320101T090000\nRRULE:FREQ=DAILY")]);
        var found = Events(many); Assert.False(found.Complete); Assert.Equal(CalendarFile.MaximumListed, found.Events.Count);
        var endless = Calendar("UID:a\nDTSTART:00010101T090000\nRRULE:FREQ=DAILY;COUNT=2000000000", "UID:b\nDTSTART:20320401T090000");
        found = Events(endless); Assert.False(found.Complete); Assert.Single(found.Events);
    }

    [Theory]
    [InlineData("https://feed.example.invalid/key-a/?one=key-b&two=key-c")]
    [InlineData("https://feed.example.invalid/key-a/")]
    public void SubscriptionIsHiddenBeforeTruncationAndParameterizedUidHashSurvivesReload(string address)
    {
        var text = $"BEGIN:VCALENDAR\nNAME:({address})\nBEGIN:VEVENT\nUID;VALUE=TEXT:{address}\nDTSTART:20320401T090000\n"
            + $"SUMMARY:前 ({address}) 後\nLOCATION:{address}\nEND:VEVENT\nEND:VCALENDAR";
        byte[] saved = [];
        var file = CalendarFile.Parse(Encoding.UTF8.GetBytes(text), address: address, keep: bytes => saved = bytes);
        Assert.Equal("(feed.example.invalid)", file.Name);
        var item = Assert.Single(Events(file).Events);
        Assert.Equal("前 (feed.example.invalid) 後", item.Title);
        Assert.Equal("feed.example.invalid", item.Location);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address)));
        Assert.Contains("|sha256:" + hash + "|", item.Id);
        Assert.DoesNotContain(address, item.Id);
        Assert.DoesNotContain(address, Encoding.UTF8.GetString(saved));
        var reloaded = CalendarFile.Parse(saved, address: address);
        Assert.Equal(item.Id, Assert.Single(Events(reloaded).Events).Id);
    }

    [Theory]
    [InlineData("部活", "")]
    [InlineData("部%E6%B4%BB", "")]
    [InlineData("%E9%83%A8活", "")]
    [InlineData("部活", "は4/1まで")]
    [InlineData("部活", "とhttps://feed.example.invalid/部活/calendarも確認")]
    public void JapaneseSubscriptionSpellingsAreHiddenThroughoutTheCalendar(string folder, string suffix)
    {
        const string address = "https://feed.example.invalid/%E9%83%A8%E6%B4%BB/calendar";
        var link = $"https://feed.example.invalid/{folder}/calendar{suffix}";
        var source = $"BEGIN:VCALENDAR\nNAME:{link}\nBEGIN:VEVENT\nUID:a\nDTSTART:20320401T090000\n"
            + $"SUMMARY:前 {link} 後\nLOCATION:{link}\nEND:VEVENT\nEND:VCALENDAR";
        var file = CalendarFile.Parse(Encoding.UTF8.GetBytes(source), address: address);
        Assert.Equal("feed.example.invalid", file.Name);
        var item = Assert.Single(Events(file).Events);
        Assert.Equal("前 feed.example.invalid 後", item.Title);
        Assert.Equal("feed.example.invalid", item.Location);
    }

    [Theory]
    [InlineData("%5B2032%5Drooms.pdf")]
    [InlineData("架空資料.pdf")]
    [InlineData("【2032】架空資料.pdf")]
    public void ChildDocumentsShowOnlyTheRegisteredHost(string file)
    {
        const string address = "https://feed.example.invalid/calendar";
        var link = address + "/" + file;
        Assert.Equal("feed.example.invalid", CalendarAddress.Hide(link, address));
    }

    [Fact]
    public void ForwardingLinksShowTheirHostForAnyNestedRegisteredPath()
    {
        const string address = "https://feed.example.invalid/key-a/?one=key-b&two=key-c";
        const string keep = "key-a https://other.example.invalid/key-a/?one=key-b&two=key-c";
        const string prefix = "https://forward.example.invalid/go?next=";
        var value = "webcal://FEED.example.invalid:443/key-a/?one=key-b&two=key-c";
        for (var level = 0; level <= 8; level++)
        {
            var link = prefix + value + "&lang=ja";
            var text = $"BEGIN:VCALENDAR\nNAME:{link}\nBEGIN:VEVENT\nUID;a=b:entry\nDTSTART:20320401T090000\n"
                + $"SUMMARY:{keep} ({link})\nLOCATION:{link}\nEND:VEVENT\nEND:VCALENDAR";
            var file = CalendarFile.Parse(Encoding.UTF8.GetBytes(text), address: address);
            Assert.Equal("forward.example.invalid", file.Name);
            var item = Assert.Single(Events(file).Events);
            Assert.Equal(keep + " (forward.example.invalid)", item.Title);
            Assert.Equal("forward.example.invalid", item.Location);
            value = Uri.EscapeDataString(value);
        }
        var distinct = prefix + Uri.EscapeDataString(address + "x");
        Assert.Equal("forward.example.invalid", CalendarAddress.Hide(distinct, address));
        var differentPath = prefix + "https://feed.example.invalid/a%2Fb";
        Assert.Equal("forward.example.invalid", CalendarAddress.Hide(differentPath, "https://feed.example.invalid/a/b"));
    }

    [Theory]
    [InlineData("、")]
    [InlineData(",")]
    [InlineData("。")]
    public void AdjacentMeetingLinksKeepTheirEmailAndJapanesePath(string separator)
    {
        const string address = "https://feed.example.invalid/a%40b.invalid/calendar";
        const string meeting = "https://meet.example.invalid/架空会議?authuser=a@b.invalid";
        const string other = "https://feed.example.invalid.other.invalid/会議?authuser=a%40b.invalid";
        var value = "Zoom:" + meeting + separator + "http://FEED.example.invalid:8080/架空の鍵を確認" + separator + other;
        Assert.Equal("Zoom:" + meeting + separator + "feed.example.invalid" + separator + other, CalendarAddress.Hide(value, address));
        Assert.Equal("Zoom:feed.example.invalid", CalendarAddress.Hide("Zoom:" + address, address));
        Assert.Equal("feed.example.invalid" + separator + "Zoom:" + meeting,
            CalendarAddress.Hide(address + separator + "Zoom:" + meeting, address));
    }

    [Fact]
    public void CalendarAddressesEndAtPunctuationUnlessItBelongsToTheRegistration()
    {
        const string address = "https://feed.example.invalid/calendar";
        Assert.Equal("予定はfeed.example.invalid,明日", CalendarAddress.Hide("予定はfeed.example.invalid/calendar,明日", address));
        Assert.Equal("feed.example.invalid,会議", CalendarAddress.Hide(address + ",会議", address));
        Assert.Equal("other.feed.example.invalid/calendar", CalendarAddress.Hide("other.feed.example.invalid/calendar", address));
        foreach (var mark in new[] { ",", "、", "。" })
            Assert.Equal("feed.example.invalid", CalendarAddress.Hide(address + mark + "後半", address + Uri.EscapeDataString(mark) + "後半"));
    }

    [Fact]
    public void CalendarIdentifiersAreHiddenEvenWhenShownOutsideALink()
    {
        const string id = "fictional-calendar-2032";
        const string account = "fictional@example.invalid";
        const string address = "https://feed.example.invalid/" + account + "/" + id;
        const string meeting = "https://meeting.example.invalid/?user=fictional%40example.invalid";
        Assert.Equal("予定の確認", CalendarAddress.Hide("予定のfictional%2Dcalendar-2032確認", address));
        Assert.Equal(meeting, CalendarAddress.Hide(meeting, address));
        var text = $"BEGIN:VCALENDAR\nNAME:{id}\nBEGIN:VEVENT\nUID:a\nDTSTART:20320401\nSUMMARY:{id}\nLOCATION:{account}\nEND:VEVENT\nEND:VCALENDAR";
        var file = CalendarFile.Parse(Encoding.UTF8.GetBytes(text), address: address);
        Assert.Null(file.Name);
        var item = Assert.Single(Events(file).Events);
        Assert.Equal("（タイトルなし）", item.Title);
        Assert.Null(item.Location);
    }

    [Fact]
    public void LongMeetingLinksSurviveInBothFieldsToFourThousandCharacters()
    {
        const string prefix = "https://meeting.example.invalid/";
        var link = prefix + new string('a', 3999 - prefix.Length) + "会";
        var file = Calendar($"DTSTART:20320401\nSUMMARY:{link}\nLOCATION:{link}");
        var item = Assert.Single(Events(file).Events);
        Assert.Equal(link, item.Title); Assert.Equal(link, item.Location);
        var longer = Assert.Single(Events(Calendar($"DTSTART:20320401\nSUMMARY:{link}追加\nLOCATION:{link}追加")).Events);
        Assert.Equal(link[..3999] + "…", longer.Title); Assert.Equal(longer.Title, longer.Location);
        var combined = link[..3999] + "カ\u3099";
        Assert.Equal(combined, Assert.Single(Events(Calendar($"DTSTART:20320401\nSUMMARY:{combined}")).Events).Title);
    }

    [Fact]
    public void OriginalTitlesAndLocationsOrderEventsBeforeDisplayLimits()
    {
        const string address = "https://feed.example.invalid/calendar";
        static string Row(string uid, string title, string room) =>
            $"BEGIN:VEVENT\n{uid}DTSTART:20320401\nSUMMARY:{title}\nLOCATION:{room}\nEND:VEVENT\n";
        var longTitle = new string('a', 4000);
        var source = "BEGIN:VCALENDAR\n" + Row("UID:a\n", address + "/z", "甲") + Row("UID:z\n", address + "/a", "乙")
            + Row("UID:b\n", longTitle + "z", "丙") + Row("UID:y\n", longTitle + "a", "丁")
            + Row("", "カ\u3099", address + "/z") + Row("", "ガ", address + "/a") + "END:VCALENDAR";
        var events = Events(CalendarFile.Parse(Encoding.UTF8.GetBytes(source), address: address)).Events;
        Assert.Equal(6, events.Count);
        Assert.Equal("ガ", events[4].Title);
        var day = PersonalEventDay.Items(events, Day("2032-04-01"));
        Assert.Equal(new[] { "丁", "丙", "乙", "甲" }, day.Take(4).Select(item => item.Event.Location));
        Assert.All(day.Skip(2).Take(2), item =>
        {
            Assert.Equal("feed.example.invalid", item.Event.Title);
            Assert.DoesNotContain(address, item.Event.ToString());
        });
    }
}
