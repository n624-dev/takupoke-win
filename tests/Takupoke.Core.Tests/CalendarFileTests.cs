using System.Globalization;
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
        Assert.Equal(200, new StringInfo(Events(Calendar("DTSTART:20320401T090000\nSUMMARY:" + new string('架', 5000))).Events[0].Title).LengthInTextElements);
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
    [InlineData("RRULE:FREQ=HOURLY")]
    [InlineData("RRULE:FREQ=DAILY;BYHOUR=9,15")]
    [InlineData("RRULE:FREQ=DAILY;COUNT=2;UNTIL=20320501")]
    [InlineData("RRULE:FREQ=WEEKLY;BYDAY=2MO")]
    [InlineData("RRULE:INTERVAL=2")]
    [InlineData("RRULE:FREQ=DAILY;UNTIL=soon")]
    [InlineData("RRULE:FREQ=DAILY\nRRULE:FREQ=WEEKLY")]
    [InlineData("EXRULE:FREQ=DAILY")]
    public void AnUnreadableRepetitionKeepsOnlyTheCertainStart(string line)
    {
        var file = Calendar("UID:a\nDTSTART:20320401T090000\n" + line);
        Assert.Equal(1, file.Unreadable); Assert.Equal("04-01 09:00/04-01 09:00", Text(Assert.Single(Events(file).Events)));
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

    [Fact]
    public void TooManyOrEndlessEventsAreReportedAsIncomplete()
    {
        var many = Calendar([.. Enumerable.Range(0, 40).Select(index => $"UID:{index}\nDTSTART:20320101T090000\nRRULE:FREQ=DAILY")]);
        var found = Events(many); Assert.False(found.Complete); Assert.Equal(CalendarFile.MaximumListed, found.Events.Count);
        var endless = Calendar("UID:a\nDTSTART:00010101T090000\nRRULE:FREQ=DAILY;COUNT=2000000000", "UID:b\nDTSTART:20320401T090000");
        found = Events(endless); Assert.False(found.Complete); Assert.Single(found.Events);
    }
}
