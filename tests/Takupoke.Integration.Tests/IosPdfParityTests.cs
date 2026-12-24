using System.Text.Json;
using System.Text.Json.Nodes;
using Takupoke.Core;
using Takupoke.Infrastructure.Parsing;
using Xunit;

namespace Takupoke.Integration.Tests;

public sealed class IosPdfParityTests
{
    [Fact]
    public void IdenticalDrawingGeometryMatchesTheOriginalSwiftParser()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
        var reference = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "ios-parity.json")))!;
        foreach (var item in reference["pdf"]!.AsArray())
        {
            var pages = item!["pages"]!.Deserialize<PdfPageLayout[]>(options)!;
            JsonNode? actual;
            try
            {
                var analysis = PdfScheduleParser.Timetable(pages);
                actual = JsonSerializer.SerializeToNode(new { schoolYear = analysis.SchoolYear, term = analysis.Term, lessons = analysis.Lessons.Select(l => new { l.ClassName, l.Weekday, l.Period, names = new { l.Names.Subject, l.Names.Teacher, l.Names.Room }, l.SourceText, l.Page, l.SourceClassName }) }, options);
            }
            catch (PdfParseException error) { actual = JsonSerializer.SerializeToNode(new { error = error.Stage }, options); }
            Assert.True(JsonNode.DeepEquals(item["expected"], actual), $"{item["id"]}: Swift {item["expected"]}, C# {actual}");
        }
    }

    public static TheoryData<string> SpecialCases()
    {
        var data = new TheoryData<string>();
        foreach (var item in Special()) data.Add(item!["id"]!.GetValue<string>());
        return data;
    }
    private static JsonArray Special() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "ios-parity.json")))!["specialPdf"]!.AsArray();

    [Theory]
    [MemberData(nameof(SpecialCases))]
    public void ExamAndReturnPagesMatchTheOriginalSwiftParserAndClocks(string id)
    {
        static string? Clock(TimeRange? time) => time is null ? null : time.Start + "～" + time.End;
        var item = Special().Single(node => node!["id"]!.GetValue<string>() == id)!;
        var kind = item["kind"]!.GetValue<string>() == "exam" ? MaterialKind.Exam : MaterialKind.ExamReturn;
        object actual;
        try
        {
            var parsed = PdfScheduleParser.Special(item["pages"]!.AsArray().Select(page => FictionalPdfPages.Page(page!)).ToArray(), kind);
            // Clocks must still be there after the encrypted store's encoding.
            var result = Takupoke.Infrastructure.Storage.DataCodec.Decode<SpecialAnalysis>(Takupoke.Infrastructure.Storage.DataCodec.Encode(parsed));
            var engine = new TimetableEngine(new(Specials: [result]), international: true);
            actual = new
            {
                dates = result.CoveredDates, classes = result.CoveredClasses, dedicated = result.DedicatedTimeDate,
                times = result.PeriodTimes.ToDictionary(pair => pair.Key.ToString(), pair => Clock(pair.Value)),
                consecutive = result.ConsecutiveTimes!.ToDictionary(pair => pair.Key, pair => Clock(pair.Value)),
                cards = result.CoveredDates.SelectMany(date => result.Lessons.Select(l => l.ClassName).Distinct().Order(StringComparer.Ordinal)
                    .SelectMany(name => engine.Blocks(DateOnly.Parse(date), name).Select(block => new
                    {
                        date, className = name, start = block.StartPeriod, end = block.EndPeriod, time = Clock(engine.CardTime(DateOnly.Parse(date), name, block)),
                        active = engine.ActivityMinuteRanges(DateOnly.Parse(date), name, block).Order().Select(range => new[] { range.Start, range.End })
                    }))),
                lessons = result.Lessons.Select(l => new { date = l.Date, className = l.ClassName, period = l.Period, spanStart = l.SpanStart, spanEnd = l.SpanEnd,
                    time = Clock(l.RecordedTime), lines = l.Lines, page = l.Page, source = l.SourceClassName })
            };
        }
        catch (PdfParseException error) { actual = new { error = error.Stage }; }
        var node = JsonSerializer.SerializeToNode(actual);
        Assert.True(JsonNode.DeepEquals(item["expected"], node), $"{id}: Swift {item["expected"]!.ToJsonString()}, C# {node!.ToJsonString()}");
    }
}
