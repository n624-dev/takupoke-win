using System.Text.Json;
using Takupoke.Core;
using Xunit;

namespace Takupoke.Core.Tests;

public sealed class ChangeNormalizerTests
{
    public static IEnumerable<object[]> GoldenCases()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "normalization.json")));
        foreach (var item in document.RootElement.GetProperty("cases").EnumerateArray()) yield return [item.GetProperty("id").GetString()!, item.GetRawText()];
    }
    [Theory]
    [MemberData(nameof(GoldenCases))]
    public void MatchesSharedIosAndReferenceFixtures(string id, string input)
    {
        Assert.NotEmpty(id);
        using var document = JsonDocument.Parse(input);
        var fixture = document.RootElement;
        var rows = fixture.GetProperty("sheetRows").EnumerateArray().Select(row => (IReadOnlyList<string>)row.EnumerateArray().Select(cell => cell.GetString()!).ToArray()).ToArray();
        var year = fixture.TryGetProperty("defaultYear", out var value) && value.ValueKind != JsonValueKind.Null ? value.GetInt32() : (int?)null;
        // The reference guessed 「全」 from the other rows. The same reviewed corrections are used by the iOS tests.
        (string Grade, string[] Confirmed)? unconfirmed = id switch
        {
            "all-known-classes-excludes-ai" => ("2", ["2_ZZ", "AI_2", "2_YY", "3_XX"]),
            "all-without-known-classes" => ("4", []),
            "literal-ai-grade" => ("AI", ["AI_3", "AI_2", "2_ZZ"]),
            _ => null
        };
        if (unconfirmed is { } partial)
        {
            var resolution = ChangeNormalizer.Resolve(rows, year);
            var scope = Assert.Single(resolution.Unresolved).Scope;
            Assert.Equal([partial.Grade], scope.Grades);
            Assert.Equal(PendingScopeReason.UndefinedSchoolYear, scope.Reason);
            Assert.Equal(partial.Confirmed, resolution.Records.Select(change => change.ClassName));
            return;
        }
        if (fixture.GetProperty("iosDisposition").GetString() != "compare")
        {
            Assert.Throws<ChangeParseException>(() => ChangeNormalizer.Parse(rows, year));
            return;
        }
        var actual = ChangeNormalizer.Parse(rows, year);
        var expected = fixture.GetProperty("expectedRecords").EnumerateArray().ToArray();
        // One workbook row that names a class twice is one change.
        if (id == "empty-rows-and-duplicates") expected = [expected[0], expected[2]];
        Assert.Equal(expected.Length, actual.Count);
        for (var i = 0; i < actual.Count; i++)
        {
            string Get(string key) => expected[i].GetProperty(key).GetString()!;
            var cls = Get("class_name");
            if (fixture.TryGetProperty("iosClassAliases", out var aliases) && aliases.TryGetProperty(cls, out var alias)) cls = alias.GetString()!;
            var canonical = Get("canonical_text");
            if (cls != Get("class_name")) canonical = canonical.Replace(" | " + Get("class_name") + " | ", " | " + cls + " | ");
            var (period, teacher) = (Get("period"), Get("teacher"));
            // Empty alias columns no longer hide the filled 「時限」 and 「教員」.
            if (id == "alias-header-order")
                (period, teacher, canonical) = ("2", "架空教員A", "2032-07-10 | 1_ZZ | 2 | 架空教員A | 架空教室A | 架空備考A | " + Get("raw_text"));
            var row = actual[i];
            Assert.Equal(new ScheduleChange(Get("change_date"), cls, period, Get("before_subject"), Get("after_subject"), teacher, Get("room"), Get("note"), Get("raw_text"), canonical),
                new ScheduleChange(row.ChangeDate, row.ClassName, row.Period, row.BeforeSubject, row.AfterSubject, row.Teacher, row.Room, row.Note, row.RawText, row.CanonicalText));
        }
    }
    [Theory]
    [InlineData("1/10", 2032, "2033-01-10")]
    [InlineData("3/31", 2032, "2033-03-31")]
    [InlineData("4/1", 2032, "2032-04-01")]
    [InlineData("2032年1月10日", 2032, "2032-01-10")]
    public void MissingYearsUseSchoolYear(string input, int year, string expected) => Assert.Equal(expected, ChangeNormalizer.Date(input, year));
    [Theory]
    [InlineData("2033/2/29")]
    [InlineData("2032/4/31")]
    [InlineData("未定")]
    public void RejectsUnconfirmedDates(string value) => Assert.Throws<ChangeParseException>(() => ChangeNormalizer.Date(value, 2032));
    private static IReadOnlyList<IReadOnlyList<string>> Table(string headers, params string[] rows) =>
        new[] { "学 年|学科・クラス|月日" + (headers.Length == 0 ? "" : "|" + headers) }.Concat(rows).Select(row => (IReadOnlyList<string>)row.Split('|')).ToArray();
    [Fact]
    public void AliasColumnsUseTheFilledColumnAndRejectDisagreement()
    {
        Assert.Equal("架空科目A", Assert.Single(ChangeNormalizer.Parse(Table("旧科目|変更前|変更後", "1|ZZ|4/5||架空科目A|架空科目B"), 2032)).BeforeSubject);
        Assert.Equal("架空科目A", Assert.Single(ChangeNormalizer.Parse(Table("旧科目|変更前", "1|ZZ|4/5|架空科目A|架空科目A"), 2032)).BeforeSubject);
        var error = Assert.Throws<ChangeParseException>(() => ChangeNormalizer.Parse(Table("旧科目|変更前", "1|ZZ|4/5||", "1|ZZ|4/5|架空科目A|架空科目B"), 2032));
        Assert.Equal((ChangeErrorCode.ConflictingColumns, 3), (error.Code, error.Row));
        // The same periods in another notation agree.
        Assert.Equal("5・6", Assert.Single(ChangeNormalizer.Parse(Table("時限|校時", "1|ZZ|4/5|5・6限|6,5"), 2032)).Period);
    }
    public static IEnumerable<object[]> TargetCases() => JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "grade-targets.json")))
        .RootElement.EnumerateArray().Select((item, index) => new object[] { index, item.GetRawText() });
    [Theory]
    [MemberData(nameof(TargetCases))]
    public void AllTargetsMatchTheFixtureSharedWithIos(int index, string input)
    {
        Assert.True(index >= 0);
        var item = JsonDocument.Parse(input).RootElement;
        string Get(string key) => item.GetProperty(key).GetString()!;
        var rows = new IReadOnlyList<string>[] { new[] { "学 年", "学科・クラス", "月日" }, new[] { Get("grade"), Get("scope"), Get("date") } };
        if (item.TryGetProperty("error", out var code))
        {
            Assert.Equal(code.GetString(), JsonNamingPolicy.CamelCase.ConvertName(Assert.Throws<ChangeParseException>(() => ChangeNormalizer.Resolve(rows, null)).Code.ToString()));
            return;
        }
        var result = ChangeNormalizer.Resolve(rows, null);
        Assert.Equal(item.GetProperty("targets").EnumerateArray().Select(value => value.GetString()), result.Records.Select(record => record.ClassName));
        if (!item.TryGetProperty("unresolved", out var expected)) { Assert.Empty(result.Unresolved); return; }
        var pending = Assert.Single(result.Unresolved).Scope;
        Assert.Equal(expected.GetProperty("schoolYear").GetInt32(), pending.SchoolYear);
        Assert.Equal(expected.GetProperty("grades").EnumerateArray().Select(value => value.GetString()), pending.Grades);
        Assert.Equal(expected.GetProperty("reason").GetString(), JsonNamingPolicy.CamelCase.ConvertName(pending.Reason.ToString()));
    }
    [Fact]
    public void AllNeverUsesClassesOfOtherRowsAndKeepsConfirmedRows()
    {
        var result = ChangeNormalizer.Resolve(Table("時限", "1|ZZ|4/5|1", "1|全|4/5|2"), 2032);
        Assert.Equal("1_ZZ", Assert.Single(result.Records).ClassName);
        var pending = Assert.Single(result.Unresolved);
        Assert.Equal((3, "2032-04-05", "2"), (pending.SourceRow, pending.Date, pending.Period));
        Assert.Equal("2032年度の対象定義なし（学 年 1）", pending.Scope.Label);
        Assert.Contains("月日:2032年4月5日 ", pending.ReadableOriginal);
    }
    [Fact]
    public void OneRowForSeveralClassesKeepsItsRowAndTargets()
    {
        var records = ChangeNormalizer.Parse(Table("時限", "1|全|2026/5/1|1", "2|ES・IT|2026/5/1|1", "3|IT|2026/5/1|1", "3|IT|2026/5/1|1"), null);
        Assert.Equal([6, 2, 1, 1], ScheduleChange.SourceRowGroups(records).Select(group => group.Count));
        Assert.Equal(ClassCatalog.Version, records[0].AllTargets!.CatalogVersion);
        Assert.Equal(["2_ES", "2_IT"], records[6].ExplicitTargets!);
        Assert.False(records[8].HasMultipleTargets);
        Assert.Null(records[8].NotificationOccurrence);
        Assert.Equal(2, records[9].NotificationOccurrence);
    }
    [Fact]
    public void ReasonAndUpdateAreSeparatedWithoutLosingTheNote()
    {
        var row = Assert.Single(ChangeNormalizer.Parse(Table("備考|更新日時", "1|ZZ|4/5|理由：架空理由\n架空連絡|2032/4/1 08:05"), 2032));
        Assert.Equal(("架空理由", "備考", "架空連絡"), (row.Reason, row.ReasonSource, row.DisplayedNote));
        Assert.Equal(new("2032/04/01 08:05", true), row.Updated);
        Assert.Equal("2032年4月1日 08:05", ChangeTimestamp.Readable(row.Updated!.Display));
        Assert.Null(Assert.Single(ChangeNormalizer.Parse(Table("更新日時", "1|ZZ|4/5|未定"), 2032)).Updated);
    }
    [Theory]
    [InlineData("2032-04-01T23:30:00Z", "2032/04/02 08:30")]
    [InlineData("2032-04-01T08:30:00.123", "2032/04/01 08:30")]
    [InlineData("2032/4/1", "2032/04/01")]
    [InlineData("2032/4/1 25:00", null)]
    [InlineData("46113", null)]
    public void UpdateTimesUseJapanTime(string value, string? expected) => Assert.Equal(expected, ChangeTimestamp.Parse(value)?.Display);
    [Theory]
    [InlineData("59", "1900-02-28")]
    [InlineData("61", "1900-03-01")]
    public void ExcelSerialsAroundTheNonexistentLeapDay(string value, string expected)
    {
        Assert.Equal(expected, ChangeNormalizer.Date(value, null));
        Assert.Throws<ChangeParseException>(() => ChangeNormalizer.Date("60", null));
    }
}
