using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Takupoke.Core;
using Xunit;

namespace Takupoke.Core.Tests;

public sealed class IosParityTests
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };
    private static JsonNode Reference => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "ios-parity.json")))!;
    public static IEnumerable<object[]> ScheduleCases() => Reference["schedule"]!.AsArray().Select(row => new object[] { row!["id"]!.GetValue<string>() });

    [Theory]
    [MemberData(nameof(ScheduleCases))]
    public void ScheduleMatchesOriginalSwift(string id)
    {
        var row = Reference["schedule"]!.AsArray().Single(value => value!["id"]!.GetValue<string>() == id)!;
        var data = row["input"]!.Deserialize<ScheduleData>(Options)!;
        Assert.True(SchoolDate.TryParse(row["day"]!.GetValue<string>(), out var day));
        var className = row["className"]!.GetValue<string>();
        var engine = new TimetableEngine(data, row["includesChanges"]!.GetValue<bool>());
        string[] classes = [className];
        var days = engine.DisplayedDays(day.Monday(), classes);
        var bounds = engine.ReachableWeeks(day, classes);
        var actual = JsonSerializer.SerializeToNode(new
        {
            blocks = TimetableEngine.Positioned(engine.Blocks(day, className)).Select(position => new
            {
                start = position.Block.StartPeriod, end = position.Block.EndPeriod, lane = position.Lane,
                kind = position.Block.Content switch { NormalContent => "normal", ChangeContent => "change", SpecialContent special => JsonNamingPolicy.CamelCase.ConvertName(special.Kind.ToString()), _ => throw new InvalidOperationException() },
                subject = position.Block.Content.Names.Subject,
                time = engine.CardTime(day, className, position.Block)?.Display
            }),
            lower = bounds.Lower.Iso(), upper = bounds.Upper.Iso(), days = days.Select(value => value.Iso()),
            missingCount = engine.MissingMessages(day, className).Count,
            commonTimes = Enumerable.Range(1, TimetablePeriods.Limit).Select(period => engine.CommonPeriodTime(period, days, classes)?.Display),
            changeTimes = data.Changes!.Select(change => engine.ChangeTimes(change).Select(time => time?.Display))
        }, Options);
        var expected = row["expected"]!;
        Assert.True(JsonNode.DeepEquals(expected, actual), $"{id}\nExpected: {expected}\nC#: {actual}");
    }

    [Fact]
    public void XlsxNormalizationMatchesOriginalSwift()
    {
        foreach (var item in Reference["changeNormalizer"]!.AsArray())
        {
            var rows = item!["rows"]!.Deserialize<string[][]>(Options)!;
            JsonNode? actual;
            try { actual = JsonSerializer.SerializeToNode(new { records = ChangeNormalizer.Parse(rows, item["defaultYear"]!.GetValue<int>()).Select(c => new { c.ChangeDate, c.ClassName, c.Period, c.BeforeSubject, c.AfterSubject, c.Teacher, c.Room, c.Note, c.RawText, c.CanonicalText }) }, Options); }
            catch (ChangeParseException error) { actual = JsonSerializer.SerializeToNode(new { error = JsonNamingPolicy.CamelCase.ConvertName(error.Code.ToString()), row = error.Row }, Options); }
            Assert.True(JsonNode.DeepEquals(item["expected"], actual), $"{item["id"]}: Swift {item["expected"]}, C# {actual}");
        }
    }

    public static IEnumerable<object[]> ChangeRuleCases() => Reference["changeRules"]!.AsArray().Select(row => new object[] { row!["id"]!.GetValue<string>() });

    [Theory]
    [MemberData(nameof(ChangeRuleCases))]
    public void ChangeRulesAndListRowsMatchOriginalSwift(string id)
    {
        var item = Reference["changeRules"]!.AsArray().Single(value => value!["id"]!.GetValue<string>() == id)!;
        var resolution = ChangeNormalizer.Resolve(item["rows"]!.Deserialize<string[][]>(Options)!, item["defaultYear"]!.GetValue<int>());
        static object? Scope(ChangePendingScope? scope) => scope is null ? null
            : new { scope.SchoolYear, scope.Grades, reason = JsonNamingPolicy.CamelCase.ConvertName(scope.Reason.ToString()), scope.Label };
        var mapping = new MappingRules([], [], []);
        var presentation = new SchedulePresentation(new ScheduleData(item["timetable"]!.Deserialize<TimetableAnalysis>(Options), resolution.Records), mapping);
        var actual = JsonSerializer.SerializeToNode(new
        {
            records = resolution.Records.Select(c =>
            {
                var names = mapping.Present(c);
                // Plain rows carry a row number on iOS only when the workbook table is passed along.
                return new
                {
                    c.ChangeDate, c.ClassName, c.Period, c.BeforeSubject, c.AfterSubject, c.Teacher, c.Room, c.Note, c.RawText, c.CanonicalText,
                    kind = c.KindLabel, c.DisplayPeriod, c.DetailPeriods, notificationPeriod = ScheduleChange.NotificationPeriod(c.Period),
                    c.DisplayedNote, c.Reason, sourceRow = c.HasMultipleTargets ? c.SourceRow : null, c.SourceClasses, c.HasMultipleTargets, pending = Scope(c.AllTargets?.Pending),
                    occurrence = c.NotificationOccurrence, retained = c.RetainedFrom is not null,
                    names = new[] { names.Before.Subject, names.Before.Teacher, names.Before.Room, names.After.Subject, names.After.Teacher, names.After.Room }
                };
            }),
            unresolved = resolution.Unresolved.Select(target => new { target.SourceRow, target.Date, target.Period, target.Summary, target.Confirmed, scope = Scope(target.Scope) }),
            list = presentation.ChangeRows(resolution.Records).Select(row => new
            {
                classes = row.Group.Select(change => change.DisplayClassName), combined = row.Cancelled is not null, row.Notes,
                text = ChangeSummaryPart.Join(row.Parts), emphasized = row.Parts.Where(part => part.Emphasized).Select(part => part.Text)
            })
        }, Options)!;
        foreach (var part in new[] { "unresolved", "list" }) Same(item[part], actual[part], $"{id} {part}");
        var expectedRecords = item["records"]!.AsArray(); var actualRecords = actual["records"]!.AsArray();
        Assert.Equal(expectedRecords.Count, actualRecords.Count);
        for (var index = 0; index < expectedRecords.Count; index++)
            foreach (var (name, expected) in expectedRecords[index]!.AsObject()) Same(expected, actualRecords[index]![name], $"{id} record {index} {name}");
    }
    private static void Same(JsonNode? expected, JsonNode? actual, string place) =>
        Assert.True(JsonNode.DeepEquals(expected, actual), $"{place}\nExpected: {expected?.ToJsonString()}\nC#: {actual?.ToJsonString()}");

    [Fact]
    public void CardsOfFirstYearClassesMatchOriginalSwift()
    {
        var shared = 0; var retained = 0;
        foreach (var (item, index) in Reference["cards"]!.AsArray().Select((item, index) => (item!, index)))
        {
            var year = item["schoolYear"]!.GetValue<int>(); Assert.True(SchoolDate.TryParse(item["day"]!.GetValue<string>(), out var day));
            ChangeResolution Resolve(string name) => ChangeNormalizer.Resolve(item[name]!.Deserialize<string[][]>(Options)!, year);
            var (previous, current) = (Resolve("previousRows"), Resolve("rows"));
            var editions = ChangeRetention.Retain(current, "fictional-current", null, false, new(new("fictional-previous", "fictional-previous.xlsx", 1, year, DateTimeOffset.UnixEpoch, null), previous.Records), null, ChangeWithdrawals.None).Editions;
            var data = new ScheduleData(item["timetable"]!.Deserialize<TimetableAnalysis>(Options), ChangeRetention.ScheduleRecords(current.Records, current.Unresolved, editions),
                item["specials"]!.Deserialize<SpecialAnalysis[]>(Options), PendingChanges: current.Unresolved);
            var engine = new TimetableEngine(data, item["includesChanges"]!.GetValue<bool>(), item["international"]!.GetValue<bool>());
            var classes = item["classes"]!.Deserialize<string[]>()!; var layout = engine.Layout(day, classes);
            var actual = JsonSerializer.SerializeToNode(new
            {
                layout.LaneCount, emptyPeriods = layout.EmptyPeriods(9), examSubjects = engine.ExamSubjects(day, classes),
                commonTimes = Enumerable.Range(1, 9).Select(period => engine.CommonPeriodTime(period, [day], classes)?.Display),
                placements = layout.Placements.Select(place =>
                {
                    var block = place.Card.Block; var change = (block.Content as ChangeContent)?.Change;
                    if (place.Card.Classes.Count > 1) shared++; if (change?.RetainedFrom is not null) retained++;
                    return new
                    {
                        place.Card.Classes, start = block.StartPeriod, end = block.EndPeriod, place.Lane, x = Math.Round(place.Start, 6), width = Math.Round(place.Width, 6),
                        kind = change is not null ? change.RetainedFrom is null ? "change" : "retained" : block.Content is SpecialContent ? "special" : "normal",
                        subject = block.Content.Names.Subject, international = place.Card.IsInternational, time = engine.CardTime(day, place.Card)?.Display,
                        related = change is null ? [] : engine.RelatedChanges(change, classes).Select(other => new[] { other.DisplayClassName, other.AfterSubject, other.Period, other.RetainedFrom is null ? "false" : "true" })
                    };
                })
            }, Options)!;
            foreach (var (name, value) in actual.AsObject())
                Assert.True(JsonNode.DeepEquals(item[name], JsonNode.Parse(value!.ToJsonString())), $"case {index} {name}\nExpected: {item[name]!.ToJsonString()}\nC#: {value.ToJsonString()}");
        }
        Assert.True(shared > 50 && retained > 20, $"{shared} shared, {retained} retained");
    }

    [Fact]
    public void TextSearchClassesAndColorsMatchOriginalSwift()
    {
        var reference = Reference;
        Assert.Equal("77f487aef8f30474dad94bf7833c8022f5177b3f", reference["iosCommit"]!.GetValue<string>());
        foreach (var row in reference["text"]!.AsArray())
        {
            var source = row!["source"]!.GetValue<string>();
            Assert.Equal(row["continuous"]!.GetValue<string>(), DisplayText.Continuous(source));
            Assert.Equal(row["kana"]!.GetValue<string>(), DisplayText.FullWidthKana(source));
            Assert.Equal(row["compact"]!.GetValue<string>(), DisplayText.HalfWidthKana(source));
        }
        foreach (var row in reference["search"]!.AsArray())
        {
            var query = row!["query"]!.GetValue<string>();
            Assert.Equal(row["normalize"]!.GetValue<string>(), LinkSearch.Normalize(query));
            Assert.Equal(row["romaji"]!.GetValue<string>(), LinkSearch.Romaji(query));
            Assert.Equal(row["score"]!.GetValue<int>(), LinkSearch.Score(row["terms"]!.GetValue<string>(), query));
        }
        Assert.Equal(reference["classes"]!.AsArray().Select(row => row!.GetValue<string>()), ClassSelection.Candidates.Order(StringComparer.Ordinal));
        Assert.Equal(reference["colors"]!.AsArray().Select(row => row!["key"]!.GetValue<string>()), UserPreferences.MainColors);
        foreach (var row in reference["colors"]!.AsArray()) Assert.Equal(row!["label"]!.GetValue<string>(), UserPreferences.MainColorLabel(row["key"]!.GetValue<string>()));
    }
}
