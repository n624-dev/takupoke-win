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
