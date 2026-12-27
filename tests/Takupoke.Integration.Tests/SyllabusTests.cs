using System.Text;
using System.Text.Json.Nodes;
using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Xunit;

namespace Takupoke.Integration.Tests;

/// <summary>Expected values come from the original Swift rules. Every subject and address is fictional.</summary>
public sealed class SyllabusTests
{
    private static readonly JsonNode Reference = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "ios-parity.json")))!["syllabus"]!;
    private static IEnumerable<JsonNode> Rows(string key) { var rows = Reference[key]!.AsArray(); Assert.NotEmpty(rows); return rows.Select(row => row!); }
    private static string Text(JsonNode? node) => node!.GetValue<string>();
    private static int Number(JsonNode? node) => node!.GetValue<int>();
    private static SyllabusData Decode(JsonNode node) => ApiPayloads.Syllabus(Encoding.UTF8.GetBytes(node.ToJsonString()));
    private static void Same(JsonNode expected, SyllabusDestination actual, string context)
    {
        var (kind, urls, names) = actual switch
        {
            SyllabusDestination.Subject value => ("Subject", new[] { value.Url }, null),
            SyllabusDestination.Candidates value => ("Candidates", value.Items.Select(item => item.Url).ToArray(), value.Items.Select(item => item.Name).ToArray()),
            SyllabusDestination.SubjectList value => ("SubjectList", [value.Url], null),
            SyllabusDestination.NeedsData value => ("NeedsData", [value.List], null),
            _ => ("NeedsDepartment", Array.Empty<Uri>(), (string[]?)null)
        };
        Assert.True(kind == Text(expected["kind"]) && urls.Select(url => url.AbsoluteUri).SequenceEqual(expected["urls"]!.AsArray().Select(Text)),
            $"{context}: {expected.ToJsonString()} / {kind} {string.Join(" ", urls.Select(url => url.AbsoluteUri))}");
        if (expected["names"] is { } list) Assert.Equal(list.AsArray().Select(Text), names);
        Assert.All(urls, url => Assert.True(SyllabusLookup.Allowed(url.OriginalString)));
    }

    [Fact]
    public void DuplicateSyllabusChoicesAddOnlyTheNecessaryDistinctions()
    {
        SyllabusSubject Item(string code, int grade, int year) => new(code, "subject_code", "架空科目A", "架空区分", "架空条件", [grade], [], year);
        var data = new SyllabusData(1, 1, [new("49", 2032, [Item("A", 1, 2032), Item("B", 2, 2031), Item("C", 2, 2032), Item("D", 2, 2032)])]);
        var choices = Assert.IsType<SyllabusDestination.Candidates>(SyllabusLookup.Destination("架空科目A", "3_IT", "49", 2032, data));
        Assert.Equal(["架空科目A（1年）", "架空科目A（2年、2031年度）", "架空科目A（2年、2032年度、C）", "架空科目A（2年、2032年度、D）"],
            choices.Items.Select(choice => choice.Label));
    }

    [Fact]
    public void LessonsLeadToTheSamePagesAsSwift()
    {
        var data = Decode(Reference["data"]!);
        foreach (var row in Rows("lookups"))
            Same(row["expected"]!, SyllabusLookup.Destination(Text(row["subject"]), Text(row["class"]), Text(row["department"]), Number(row["year"]), data), row.ToJsonString());
        foreach (var row in Rows("without")) Same(row["expected"]!, SyllabusLookup.Destination("架空科目Ⅰ", "3_IT", Text(row["department"]), 2032, null), row.ToJsonString());
        Assert.Equal(["Candidates", "Subject", "SubjectList"], Rows("lookups").Select(row => Text(row["expected"]!["kind"])).Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void OnlyFilesSwiftAcceptsAreAccepted()
    {
        foreach (var row in Rows("validation"))
        {
            bool valid;
            try { _ = Decode(row["file"]!); valid = true; }
            catch (Exception error) when (error is ApiException or InvalidDataException or System.Text.Json.JsonException) { valid = false; }
            Assert.True(valid == row["valid"]!.GetValue<bool>(), row.ToJsonString());
        }
        // A teacher in the file is not kept.
        var kept = Takupoke.Infrastructure.Storage.DataCodec.Encode(Decode(Rows("validation").ElementAt(1)["file"]!));
        Assert.DoesNotContain("架空教員", System.Text.Json.JsonDocument.Parse(kept).RootElement.ToString()); Assert.DoesNotContain("teacher", Encoding.UTF8.GetString(kept));
    }

    [Fact]
    public void DepartmentsLinksPagesAndGradesMatchSwift()
    {
        Assert.Equal(Rows("departments").Select(row => (Text(row["id"]), Text(row["name"]))), SyllabusLookup.Departments);
        foreach (var row in Rows("grades")) Assert.Equal(row["grade"]?.GetValue<int>(), SyllabusLookup.Grade(Text(row["class"])));
        foreach (var row in Rows("pages")) Assert.True(row["allowed"]!.GetValue<bool>() == SyllabusLookup.Allowed(Text(row["url"])), Text(row["url"]));
        foreach (var row in Rows("links"))
            Assert.Equal(Text(row["expected"]), SyllabusLookup.LinkAddress(new(Text(row["id"]), "fictional", "架空シラバス", Text(row["href"]), "sky", true, 0, false, 0, [], "架空"), Text(row["department"]), Number(row["year"])));
    }

    [Fact]
    public void EqualSubjectCodesUseOrdinalsAndKeepBothDestinations()
    {
        var first = new SyllabusSubject("F1", "subject_code", "架空科目甲", "架空区分", "架空条件", [3], [], 2032);
        var data = new SyllabusData(1, 1, [new("37", 2032, [first, first with { LinkParameter = "subject_id" }, first])]);
        var choices = Assert.IsType<SyllabusDestination.Candidates>(SyllabusLookup.Destination(first.Name, "3_IT", "37", 2032, data.Validated()));
        Assert.Equal(2, choices.Items.Select(choice => choice.Label).Distinct().Count());
        Assert.Equal(["（1）架空科目甲（3年、2032年度、F1）", "（2）架空科目甲（3年、2032年度、F1）"],
            choices.Items.Select(choice => choice.Label));
        Assert.Contains("&subject_code=F1&", choices.Items[0].Url.Query);
        Assert.Contains("&subject_id=F1&", choices.Items[1].Url.Query);
        using (Localization.Use(AppLanguage.English))
        {
            var english = Assert.IsType<SyllabusDestination.Candidates>(SyllabusLookup.Destination(first.Name, "3_IT", "37", 2032, data));
            Assert.StartsWith("(1) ", english.Items[0].Label);
            Assert.StartsWith("(2) ", english.Items[1].Label);
            Assert.All(english.Items, item => Assert.DoesNotContain("subject_", item.Label));
            Assert.Equal(choices.Items.Select(item => item.Url), english.Items.Select(item => item.Url));
        }
    }
}
