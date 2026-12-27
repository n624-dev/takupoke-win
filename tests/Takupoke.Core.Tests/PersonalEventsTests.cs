using System.Text.Json;
using System.Text.Json.Nodes;
using Takupoke.Core;
using Xunit;

namespace Takupoke.Core.Tests;

public sealed class PersonalEventsTests
{
    private static readonly JsonNode Reference = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "ios-parity.json")))!["personalEvents"]!;
    private static MinuteRange? Range(JsonNode? node) => node!.AsArray() is { Count: 2 } pair ? new(pair[0]!.GetValue<int>(), pair[1]!.GetValue<int>()) : null;
    private static PersonalEvent Event(string id, string title, PersonalEventSpan span) => new(id, title, "架空カレンダー", null, span);

    [Fact]
    public void ThePartOfADayMatchesOriginalSwift()
    {
        Assert.True(SchoolDate.TryParse(Reference["day"]!.GetValue<string>(), out var day));
        var midnight = day.AtJapanTime();
        var events = Reference["events"]!.AsArray().Select(row => Event(row!["id"]!.GetValue<string>(), row["title"]!.GetValue<string>(),
            row["first"] is { } first ? new PersonalEventSpan.AllDay(day.AddDays(first.GetValue<int>()), day.AddDays(row["last"]!.GetValue<int>()))
                : new PersonalEventSpan.Timed(midnight.AddSeconds(row["start"]!.GetValue<int>()), midnight.AddSeconds(row["end"]!.GetValue<int>())))).ToArray();
        var lesson = Reference["lesson"]!.AsArray().Select(row => Range(row)!.Value).ToArray();
        var actual = PersonalEventDay.Items(events, day).Select(item => (item.Event.Id, item.Minutes?.Start ?? -1, item.Minutes?.End ?? -1, PersonalEventDay.Overlaps(item, lesson)));
        var expected = Reference["items"]!.AsArray().Select(row => (row!["id"]!.GetValue<string>(), row["start"]!.GetValue<int>(), row["end"]!.GetValue<int>(), row["overlaps"]!.GetValue<bool>())).ToArray();
        Assert.True(expected.Length > 40);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void BoxesMatchOriginalSwift()
    {
        var cases = Reference["grids"]!.AsArray(); Assert.True(cases.Count > 150);
        var kinds = new HashSet<string>();
        for (var index = 0; index < cases.Count; index++)
        {
            var row = cases[index]!;
            var heights = row["heights"]!.Deserialize<double[]>()!; var spacing = row["spacing"]!.GetValue<double>(); var scale = row["scale"]!.GetValue<double>();
            var style = row["style"]!.GetValue<string>() == "frame" ? PersonalEventExactStyle.Frame : PersonalEventExactStyle.Filled;
            var days = row["days"]!.AsArray().Select(value => new PersonalEventGridDay(
                value!["items"]!.AsArray().Select((item, number) => new PersonalEventItem(Event("e" + number, "予定", new PersonalEventSpan.AllDay(default, default)), Range(item))).ToArray(),
                value["periods"]!.AsArray().Select(Range).ToArray(),
                value["lessons"]!.Deserialize<int[][]>()!.Select(item => new PersonalEventLesson(item[0], item[1], item.Length == 4 ? new MinuteRange(item[2], item[3]) : null)).ToArray())).ToArray();
            void Same(JsonNode expected, IReadOnlyList<IReadOnlyList<PersonalEventBox>> actual, string context)
            {
                Assert.Equal(expected.AsArray().Count, actual.Count);
                for (var day = 0; day < actual.Count; day++)
                {
                    var boxes = expected[day]!.AsArray(); Assert.True(boxes.Count == actual[day].Count, context);
                    for (var number = 0; number < boxes.Count; number++)
                    {
                        var want = boxes[number]!; var box = actual[day][number];
                        var kind = box.Style switch { PersonalEventBoxStyle.Filled f => ("filled", f.Lane, f.Lanes), PersonalEventBoxStyle.Frame f => ("frame", f.Index, f.Count), PersonalEventBoxStyle.Outline o => ("outline", o.Index, 0), _ => default };
                        kinds.Add(kind.Item1);
                        Assert.True(want[0]!.GetValue<string>() == box.Item.Event.Id && Math.Abs(want[1]!.GetValue<double>() - box.Y) < 1e-5 && Math.Abs(want[2]!.GetValue<double>() - box.Height) < 1e-5
                            && (want[3]!.GetValue<string>(), want[4]!.GetValue<int>(), want[5]!.GetValue<int>()) == kind, $"{context} day {day}: {want.ToJsonString()} / {box}");
                    }
                }
            }
            var grid = new PersonalEventGrid(days, heights, spacing, scale, style);
            var origins = row["origins"]!.Deserialize<double[]>()!; Assert.Equal(origins.Length, grid.RowOrigins.Count);
            for (var number = 0; number < origins.Length; number++) Assert.Equal(origins[number], grid.RowOrigins[number], 5);
            Assert.Equal(row["height"]!.GetValue<double>(), grid.Height, 5);
            Same(row["boxes"]!, grid.Days, "grid " + index);
            Same(row["outlines"]!, PersonalEventGrid.Outlines(days, heights, spacing, scale, style), "outline " + index);
        }
        Assert.Equal(3, kinds.Count);
    }

    [Theory]
    [InlineData(540, 600, "09:00〜10:00")]
    [InlineData(540, 540, "09:00")]
    [InlineData(1380, 1440, "23:00〜24:00")]
    public void TimesUseTheClockOfTheTimetable(int start, int end, string expected)
    {
        var item = new PersonalEventItem(Event("a", "予定", new PersonalEventSpan.AllDay(default, default)), new(start, end));
        Assert.Equal(expected, item.Time);
        using var english = Localization.Use(AppLanguage.English);
        Assert.Equal(expected.Replace("〜", "–"), item.Time);
    }
}
