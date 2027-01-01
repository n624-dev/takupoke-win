using Takupoke.Core;
using Takupoke.Infrastructure.Parsing;
using Takupoke.Infrastructure.Storage;
using Xunit;

namespace Takupoke.Integration.Tests;

public sealed class RoomLegendTests
{
    private static PdfPageLayout Page(string text) => new(800, 600,
        text.Select((c, i) => new PdfGlyph(c.ToString(), i * 8, 500, 8, 8, SourceOrder: i)).ToArray(), []);

    [Fact]
    public void ExamLegendRequiresEveryUnmarkedEntryToHaveAnAliasAndBuildingOrFloor()
    {
        var valid = Page("架A：架空室（架空棟）／架B：架空室B（2階）");
        Assert.Null(PdfScheduleParser.ReadLegend([valid]));
        var legend = PdfScheduleParser.ReadLegend([valid, Page("甲:架空室(架空棟)/乙:架空室"), Page("丙:架空室(架空)")], unmarked: true);
        Assert.Equal(["架A", "架B"], legend!.Rooms.Select(room => room.Alias));
    }

    [Fact]
    public void ExamRemarksNeedOneRoomForTheSameDayAndSubjectAndNeverReplaceCellText()
    {
        const string direct = "4月1日(水)の架空演習ITの試験は、1年3組教室で架空学科のみ実施します。";
        const string multiple = "4月2日の架空演習の試験会場は、CNが1年1組、ESが1年2組、ITが1年3組です。";
        var lesson = new SpecialLesson("2026-04-01", "1_IT", 1, 1, 1, null, ["架空演習（IT）"], 1);
        var result = PdfScheduleParser.ApplyExamRooms(Page(direct + multiple), [lesson,
            lesson with { Date = "2026-04-02", Lines = ["架空演習・ES"] }, lesson with { Date = "2026-04-03" },
            lesson with { Lines = ["架空演習IT", "", "架空室"] }]);
        Assert.Equal(["1年3組", "1年2組", "", "架空室"], result.Select(item => item.Names.Room));
        Assert.Equal(lesson.Lines, result[0].Lines);
        Assert.Equal("1年3組", DataCodec.Decode<SpecialLesson>(DataCodec.Encode(result[0])).Names.Room);
        Assert.Null(Assert.Single(PdfScheduleParser.ApplyExamRooms(Page(direct + direct.Replace("3組", "2組")), [lesson])).NoteRoom);
    }

    [Theory]
    [InlineData("")]
    [InlineData(",\"noteRoom\":\"\"")]
    public void OptionalExamRoomRoundTripsWithoutChangingTheLesson(string field)
    {
        var json = """{"date":"2026-04-01","className":"1_IT","period":1,"spanStart":1,"spanEnd":1,"lines":["架空"],"page":1""";
        var lesson = DataCodec.Decode<SpecialLesson>(System.Text.Encoding.UTF8.GetBytes(json + field + "}"));
        var saved = DataCodec.Decode<SpecialLesson>(DataCodec.Encode(lesson));
        Assert.Equal("架空", saved.Names.Subject); Assert.Empty(saved.Names.Room);
    }

    [Fact]
    public void OnlyStarredRowsAreReadAndSavedWithTheirOwnTable()
    {
        var page = Page("＊ 架A：架空室（架空棟）／架空広場（架空棟）/芸術/音楽：架空室B，美術：架空室C");
        var legend = PdfScheduleParser.ReadLegend([page, page, Page("甲 * 架B：架空室D"), Page("* 架空，連絡")]);
        Assert.NotNull(legend);
        Assert.Equal(2, legend.Rooms.Count);
        Assert.Equal("架空室（架空棟）", legend.Rooms[0].FullName);
        Assert.Null(legend.Rooms[1].Alias);
        Assert.Equal(["音楽", "美術"], legend.Electives.Select(e => e.Option));
        var table = new TimetableAnalysis(2026, "前期", []) { Legend = legend };
        var saved = DataCodec.Decode<TimetableAnalysis>(DataCodec.Encode(table));
        Assert.Equal(legend.Rooms, saved.Legend!.Rooms);
        Assert.Equal(legend.Electives, saved.Legend.Electives);
        Assert.Null(PdfScheduleParser.ReadLegend([Page("*架A:" + new string('架', 81))]));
    }

    [Theory]
    [InlineData("")]
    [InlineData(",\"legend\":\"\"")]
    [InlineData(",\"legend\":{\"rooms\":[{}]}")]
    public void AbsentEmptyOrInvalidNotesDoNotLoseLessons(string notes)
    {
        var lesson = new NormalLesson("1_CN", 1, 1, new("架空"), "架空原文", 1);
        var source = System.Text.Json.JsonSerializer.Serialize(new { schoolYear = 2026, lessons = new[] { lesson } }, DataCodec.Options);
        var table = DataCodec.Decode<TimetableAnalysis>(System.Text.Encoding.UTF8.GetBytes(source[..^1] + notes + "}"));
        var saved = DataCodec.Decode<TimetableAnalysis>(DataCodec.Encode(table));
        Assert.Null(saved.Legend);
        Assert.Equal(lesson, Assert.Single(saved.Lessons));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"artElective\":\"\"}")]
    public async Task OlderPreferencesRoundTripBeforeAndAfterChoosingArt(string json)
    {
        var root = Path.Combine(Path.GetTempPath(), "takupoke-art-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "preferences.json"), json);
            var store = new PreferencesStore(root);
            var preferences = await store.LoadAsync();
            Assert.Equal("", preferences.ArtElective);
            await store.SaveAsync(preferences);
            Assert.Equal("", (await store.LoadAsync()).ArtElective);
            await store.SaveAsync(preferences with { ArtElective = "書道", SelectedClasses = ["1_ES"] });
            Assert.Equal("書道", new LessonVisibility(await store.LoadAsync()).Art("1_ES"));
        }
        finally { Directory.Delete(root, true); }
    }
}
