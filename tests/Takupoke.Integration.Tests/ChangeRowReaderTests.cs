using System.Xml.Linq;
using Takupoke.Core;
using Takupoke.Infrastructure.Parsing;
using Takupoke.Testing;
using Xunit;

namespace Takupoke.Integration.Tests;

public sealed class ChangeRowReaderTests
{
    private static readonly XNamespace Ns = FictionalChangeWorkbook.Namespace;

    [Theory]
    [InlineData(ChangeGroupAction.Undo)]
    [InlineData(ChangeGroupAction.Value)]
    public void BulkEditWaitsForCurrentCheckAndPreservesNewerCorrections(ChangeGroupAction action)
    {
        var draft = new ChangeEditorDraft(XlsxChangeReader.ReadEditable(FictionalChangeWorkbook.WithWeekdayTail()), 2032);
        foreach (var row in new[] { 2, 3, 5 }) draft.SetValue(row, 0, "2");
        var group = Assert.Single(Verify(draft).SavedGroups, item => item.SavedValue == "2");
        draft.SetValue(3, 0, "3");
        draft.Apply(group, action, group.Rows, "4");
        Assert.Equal("3", draft.FieldText(3, 0)); Assert.Equal("2", draft.FieldText(2, 0));
        Assert.Empty(draft.ActiveRows(group));
        Verify(draft); Assert.True(draft.ActiveRows(group).SetEquals([2, 5]));
        draft.Apply(group, action, group.Rows, "4");
        Assert.Equal("3", draft.FieldText(3, 0));
        Assert.Equal(action == ChangeGroupAction.Undo ? null : "4", draft.Edit(2).Values.GetValueOrDefault(0));
    }

    [Fact]
    public void IdenticalWeekdayTailIsOneGroupAndEveryRowNeedsItsOwnDecision()
    {
        var bytes = FictionalChangeWorkbook.WithWeekdayTail();
        var view = XlsxChangeReader.ReadEditable(bytes); var draft = new ChangeEditorDraft(view, 2032);
        Assert.False(view.RequiresLayoutConfirmation);
        var groups = Verify(draft).Groups;
        Assert.Equal([ChangeErrorCode.WeekdayMismatch, ChangeErrorCode.WeekdayOnly, ChangeErrorCode.WeekdayOnly], groups.Select(group => group.Code));
        Assert.Equal([3], groups[0].Rows); Assert.Equal([4], groups[1].Rows);
        Assert.Equal(Enumerable.Range(200, 101), groups[2].Rows); Assert.Equal("200〜300行目", ChangeIssueGroup.DescribeRanges(groups[2].Rows));
        Assert.Equal(103, draft.PendingRows.Count); Assert.False(draft.CanApply);

        draft.SetExcluded(3, true); Verify(draft); draft.Apply(groups[1], ChangeGroupAction.Exclude, [4]); Verify(draft);
        draft.Apply(groups[2], ChangeGroupAction.Exclude, Enumerable.Range(200, 100));
        Assert.Equal([300], Verify(draft).Groups.Single().Rows); Assert.False(draft.CanApply);
        Assert.Equal(ChangeErrorCode.WeekdayOnly, Assert.Throws<ChangeParseException>(() => view.Table.Resolve(draft.Edits, 2032)).Code);
        // A row that no longer belongs to the group is not changed by it.
        draft.Apply(groups[2], ChangeGroupAction.Exclude, [2, 300]);
        Verify(draft); Assert.True(draft.CanApply); Assert.DoesNotContain(2, draft.EditedRows);
        Assert.Equal("除外する行：3〜4行目、200〜300行目", draft.ConfirmationText());
        var changes = view.Table.Resolve(draft.Edits, 2032).Records;
        Assert.Equal(["架空科目A", "架空科目C"], changes.Select(change => change.AfterSubject));
        Assert.Equal(["2032-07-10", "2032-07-12"], changes.Select(change => change.ChangeDate));
    }

    [Fact]
    public void RowRangesListEachRowOnce()
    {
        Assert.Equal("200〜201行目、203行目、300行目", ChangeIssueGroup.DescribeRanges([300, 200, 201, 203, 203]));
        Assert.Equal("", ChangeIssueGroup.DescribeRanges([]));
    }

    [Fact]
    public void CorrectedValuesReplaceTheWrittenOnesOnlyInTheResult()
    {
        var bytes = FictionalChangeWorkbook.Create(sheet => Cell(sheet, "A3").Element(Ns + "is")!.Element(Ns + "t")!.Value = "架空");
        var draft = new ChangeEditorDraft(XlsxChangeReader.ReadEditable(bytes), 2032);
        Assert.Equal([ChangeErrorCode.Year, ChangeErrorCode.WeekdayMismatch], Verify(draft).Issues[3].Select(issue => issue.Code).Order().ToArray().OrderBy(code => code != ChangeErrorCode.Year));
        draft.SetValue(3, 0, "1"); draft.SetWeekday(3, true); draft.SetExcluded(4, true);
        Verify(draft); Assert.True(draft.CanApply); Assert.Equal([3, 4], draft.EditedRows);
        var change = Assert.Single(draft.Table.Resolve(draft.Edits, 2032).Records, change => change.SourceRow == 3);
        Assert.True(change.PersonallyEdited); Assert.Contains("学 年:架空", change.RawText.Replace("：", ":"));
        Assert.Equal("架空", draft.Table.Written(3, 0));
        draft.Reset(3); draft.SetExcluded(4, false);
        Assert.Empty(draft.EditedRows); Assert.Equal(2, Verify(draft).Issues.Count);
    }

    [Fact]
    public void ThePreviewLeavesOutRowsThatStillHaveAQuestion()
    {
        var draft = new ChangeEditorDraft(XlsxChangeReader.ReadEditable(FictionalChangeWorkbook.WithWeekdayTail()), 2032);
        var (resolution, omitted) = draft.Preview();
        Assert.Equal(103, omitted); Assert.Equal(["架空科目A", "架空科目C"], resolution.Records.Select(change => change.AfterSubject));
        Assert.Empty(draft.Edits); Assert.False(draft.Changed);
    }

    [Fact]
    public async Task AnOlderCheckNeverSettlesNewerInput()
    {
        var draft = new ChangeEditorDraft(XlsxChangeReader.ReadEditable(FictionalChangeWorkbook.WithWeekdayTail()), 2032);
        var first = draft.VerifyAsync(default); draft.SetExcluded(3, true);
        Assert.False(await first); Assert.False(draft.Verified); Assert.Null(draft.Verification);
        Assert.True(await draft.VerifyAsync(default)); Assert.True(draft.Verified);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("火")]
    public void WeekdayOnlyFormulaIsInspectedWithoutEvaluationOrAutomaticSkipping(string? cache)
    {
        var bytes = FictionalChangeWorkbook.Create(sheet =>
        {
            var cell = Cell(sheet, "D4");
            cell.RemoveNodes(); cell.SetAttributeValue("t", "str");
            cell.Add(new XElement(Ns + "f", "TEXT(C4,\"aaa\")"));
            if (cache is not null) cell.Add(new XElement(Ns + "v", cache));
        });
        Assert.Equal(ChangeErrorCode.WeekdayOnly, XlsxChangeReader.ReadTable(bytes, 2032).Warnings[1].Code);
        Reject(ChangeErrorCode.WeekdayMismatch, bytes);
        Assert.Equal(2, Excluding(bytes, 3, 4).Records.Count);
    }

    [Theory]
    [InlineData("C3", "2032/2/30", ChangeErrorCode.Date)]
    [InlineData("A3", "", ChangeErrorCode.Year)]
    [InlineData("B3", "", ChangeErrorCode.Classes)]
    public void AnUnreadableRowIsNamedAndCanBeExcluded(string cell, string value, ChangeErrorCode code)
    {
        var bytes = FictionalChangeWorkbook.Create(sheet => Cell(sheet, cell).Element(Ns + "is")!.Element(Ns + "t")!.Value = value);
        var view = XlsxChangeReader.ReadEditable(bytes);
        Assert.Contains(view.Table.Review(new Dictionary<int, ChangeRowEdit>(), 2032)[3], issue => issue.Code == code);
        Assert.Equal(["架空科目A", "架空科目C"], Excluding(bytes, 3, 4).Records.Select(change => change.AfterSubject));
    }

    [Fact]
    public void ProblemsOfOneCellAreReportedThereInsteadOfRejectingTheFile()
    {
        var merged = FictionalChangeWorkbook.Create(sheet => sheet.Root!.Add(new XElement(Ns + "mergeCells",
            new XElement(Ns + "mergeCell", new XAttribute("ref", "A3:B3")))));
        Check(ChangeErrorCode.MergedCells, merged, 0);
        Check(ChangeErrorCode.Formula, FictionalChangeWorkbook.Create(sheet => Cell(sheet, "E3").AddFirst(new XElement(Ns + "f", "1+1"))), 4);
        var empty = FictionalChangeWorkbook.Create(sheet =>
            sheet.Descendants(Ns + "row").Where(row => (string?)row.Attribute("r") is "2" or "5").ToList().ForEach(row => row.Remove()));
        Assert.Empty(Excluding(empty, 3, 4).Records);
        var nothing = FictionalChangeWorkbook.Create(sheet =>
            sheet.Descendants(Ns + "row").Where(row => (string?)row.Attribute("r") is "2" or "3" or "4" or "5").ToList().ForEach(row => row.Remove()));
        Reject(ChangeErrorCode.Empty, nothing);
        Assert.Equal(ChangeErrorCode.Empty, Assert.Throws<ChangeParseException>(() => Excluding(nothing)).Code);

        static void Check(ChangeErrorCode code, byte[] bytes, int column)
        {
            Reject(code, bytes);
            Assert.Equal(code, XlsxChangeReader.ReadEditable(bytes).Table.Issues(3)[column]);
            Assert.Equal(2, Excluding(bytes, 3, 4).Records.Count);
        }
    }

    [Fact]
    public void AnotherSheetOrHeaderRowIsOnlyUsedAfterConfirmation()
    {
        var bytes = FictionalChangeWorkbook.Valid();
        Assert.False(XlsxChangeReader.ReadEditable(bytes).RequiresLayoutConfirmation);
        var moved = XlsxChangeReader.ReadEditable(bytes, headerRow: 2);
        Assert.True(moved.RequiresLayoutConfirmation); Assert.Equal(2, moved.Table.HeaderRow);
        Assert.Equal(ChangeErrorCode.Headers, Assert.Throws<ChangeParseException>(() => XlsxChangeReader.ReadEditable(bytes, headerRow: 9_999)).Code);
        Assert.Equal(ChangeErrorCode.MissingSheet, Assert.Throws<ChangeParseException>(() => XlsxChangeReader.ReadEditable(bytes, sheet: "架空シート")).Code);
        // A confirmed sheet that disappeared falls back to the usual one, with a new confirmation.
        var layout = XlsxChangeReader.ReadEditable(bytes).Layout;
        Assert.True(XlsxChangeReader.ReadEditable(bytes, layout with { Sheet = "架空シート" }).RequiresLayoutConfirmation);
        Assert.False(XlsxChangeReader.ReadEditable(bytes, layout).RequiresLayoutConfirmation);
        var draft = new ChangeEditorDraft(moved, 2032); Verify(draft); Assert.False(draft.CanApply);
        draft.ConfirmLayout(); Assert.False(draft.RequiresLayoutConfirmation); Assert.True(draft.Changed);
    }

    [Fact]
    public void ConfirmedDuplicateHeadingRestoresTheChosenRowAndItsEditsOnlyForTheSameFile()
    {
        var bytes = FictionalChangeWorkbook.Create(sheet =>
        {
            var copy = new XElement(sheet.Descendants(Ns + "row").First());
            copy.SetAttributeValue("r", 4);
            foreach (var cell in copy.Elements(Ns + "c")) cell.SetAttributeValue("r", ((string)cell.Attribute("r")!)[0] + "4");
            sheet.Descendants(Ns + "row").Single(row => (string?)row.Attribute("r") == "4").ReplaceWith(copy);
        });
        var draft = new ChangeEditorDraft(XlsxChangeReader.ReadEditable(bytes, headerRow: 4), 2032);
        draft.ConfirmLayout(); draft.SetValue(5, 6, "架空科目B"); Verify(draft); Assert.True(draft.CanApply);
        var saved = draft.Table.Save("架空資料", "digest", 2032, draft.Edits);
        var personal = new PersonalChangeSettings(2032, draft.Layout, saved, [], "digest");
        var restored = XlsxChangeReader.ReadEditable(bytes, personal.Layout, confirmedDigest: true).Restore(personal, "架空資料", "digest", 2032);
        Assert.Equal(4, restored.Table.HeaderRow); Assert.False(restored.RequiresLayoutConfirmation);
        Assert.Equal(draft.Edits, restored.Edits); Assert.Empty(restored.Previous);
        var requested = XlsxChangeReader.ReadEditable(bytes, personal.Layout, headerRow: 1, confirmedDigest: true);
        Assert.Equal(1, requested.Table.HeaderRow); Assert.True(requested.RequiresLayoutConfirmation);
        Assert.True(XlsxChangeReader.ReadEditable(bytes, personal.Layout).RequiresLayoutConfirmation);
    }

    [Fact]
    public void AllRowIsNeverFilledFromTheClassesOfOtherRows()
    {
        var bytes = FictionalChangeWorkbook.Create(sheet =>
        {
            Cell(sheet, "B2").Element(Ns + "is")!.Element(Ns + "t")!.Value = "YY";
            Cell(sheet, "B5").Element(Ns + "is")!.Element(Ns + "t")!.Value = "全";
        });
        var result = Excluding(bytes, 3, 4);
        Assert.Equal(["1_YY"], result.Records.Select(change => change.ClassName));
        Assert.Equal(5, Assert.Single(result.Unresolved).SourceRow);
    }

    private static ChangeVerification Verify(ChangeEditorDraft draft)
    { Assert.True(draft.VerifyAsync(default).GetAwaiter().GetResult()); return draft.Verification!; }
    private static ChangeResolution Excluding(byte[] bytes, params int[] rows) =>
        XlsxChangeReader.ReadEditable(bytes).Table.Resolve(rows.ToDictionary(row => row, _ => new ChangeRowEdit { Excluded = true }), 2032);
    private static XElement Cell(XDocument sheet, string reference) => sheet.Descendants(Ns + "c")
        .Single(cell => (string?)cell.Attribute("r") == reference);
    private static void Reject(ChangeErrorCode code, byte[] bytes) =>
        Assert.Equal(code, Assert.Throws<ChangeParseException>(() => XlsxChangeReader.Parse(bytes, 2032)).Code);

    [Theory]
    [InlineData("str", "-")]
    [InlineData("e", "#N/A")]
    [InlineData("n", "48000")]
    [InlineData("formula", "2032/07/10")]
    public void UnreadableUpdateCellsDoNotCompeteOrHideWeekdayOnlyRows(string type, string value)
    {
        byte[] Workbook(bool withWarnings, bool conflict = false) => FictionalChangeWorkbook.Create(sheet =>
        {
            void AddCell(int row, string column, string kind, string text)
            {
                var cell = new XElement(Ns + "c", new XAttribute("r", column + row), new XAttribute("t", kind == "formula" ? "str" : kind),
                    kind == "formula" ? new XElement(Ns + "f", "A1") : null, new XElement(Ns + "v", text));
                sheet.Descendants(Ns + "row").Single(item => (string?)item.Attribute("r") == row.ToString()).Add(cell);
            }
            AddCell(1, "H", "str", "更新日時"); AddCell(1, "I", "str", "最終更新日時");
            if (conflict) AddCell(2, "H", "str", "2032/07/08"); else AddCell(2, "H", type, value);
            AddCell(2, "I", "str", "2032/07/09");
            if (withWarnings) AddCell(4, "H", type, value);
            else sheet.Descendants(Ns + "row").Where(row => (string?)row.Attribute("r") is "3" or "4").Remove();
        });
        Assert.Equal("2032/07/09", XlsxChangeReader.Parse(Workbook(false), 2032)[0].Updated!.Display);
        Reject(ChangeErrorCode.ConflictingColumns, Workbook(false, conflict: true));
        var bytes = Workbook(true);
        var strict = XlsxChangeReader.ReadTable(bytes, 2032);
        Assert.Contains(strict.Warnings, warning => warning.Row == 4 && warning.Code == ChangeErrorCode.WeekdayOnly);
        var editable = XlsxChangeReader.ReadEditable(bytes).Table;
        foreach (var table in new[] { strict.Workbook, editable })
        {
            Assert.True(table.IsWrittenWeekdayOnly(4, 2032));
            var result = table.Resolve(table.LegacyExclusions([3, 4]), 2032);
            Assert.Equal("2032/07/09", result.Records[0].Updated!.Display);
        }
    }

    [Fact]
    public void LateSheetAndHeaderReadsCannotReplaceTypingOrANewerRequest()
    {
        var draft = new ChangeEditorDraft(XlsxChangeReader.ReadEditable(FictionalChangeWorkbook.Valid()), 2032);
        var first = draft.BeginReload(); var second = draft.BeginReload();
        Assert.False(first()); Assert.True(second());
        draft.SetValue(2, 6, "架空の入力"); Assert.False(second());
        var third = draft.BeginReload(); draft.SetHeader(4, "校 時"); Assert.False(third());
    }
}
