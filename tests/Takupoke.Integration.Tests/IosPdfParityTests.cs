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

    /// <summary>Replays the exporter's drawing commands: W writes one glyph per character, L draws one rule.</summary>
    internal static PdfPageLayout Page(JsonNode page)
    {
        static double Number(string text) => double.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        var ordered = page["ordered"]!.GetValue<bool>(); var height = page["glyphHeight"]!.GetValue<double>();
        var glyphs = new List<PdfGlyph>(); var rules = new List<PdfRule>(); int line = 0, order = 0;
        foreach (var fields in page["draw"]!.GetValue<string>().Split('\n').Select(command => command.Split('\t')))
        {
            if (fields[0] == "L") { rules.Add(new(Number(fields[1]), Number(fields[2]), Number(fields[3]), Number(fields[4]))); continue; }
            var step = Number(fields[4]);
            foreach (var (index, letter) in System.Globalization.StringInfo.GetTextElementEnumerator(fields[1]).Letters().Index())
                glyphs.Add(new(letter, Number(fields[2]) + index * step, Number(fields[3]), step, height, ordered ? line : null, ordered ? order++ : null));
            line++;
        }
        return new(page["width"]!.GetValue<double>(), page["height"]!.GetValue<double>(), glyphs, rules);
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
            var parsed = PdfScheduleParser.Special(item["pages"]!.AsArray().Select(page => Page(page!)).ToArray(), kind);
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

internal static class DrawnText
{
    public static IEnumerable<string> Letters(this System.Globalization.TextElementEnumerator text) { while (text.MoveNext()) yield return text.GetTextElement(); }
}
