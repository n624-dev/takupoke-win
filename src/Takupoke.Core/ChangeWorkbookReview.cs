namespace Takupoke.Core;

/// <summary>A selected workbook opened for corrections, before anything is saved.</summary>
/// <param name="Previous">Earlier corrections that no longer belong to a row with certainty.</param>
/// <param name="Conflicts">Rows for which one of those earlier corrections, or none, must be chosen.</param>
/// <param name="Baseline">The saved corrections this review started from. Saving over newer ones is refused.</param>
public sealed record ChangeWorkbookReview(IReadOnlyList<string> Sheets, ChangeEditTable Table, ChangeColumnLayout Layout, bool RequiresLayoutConfirmation)
{
    public IReadOnlyDictionary<int, ChangeRowEdit> Edits { get; init; } = new Dictionary<int, ChangeRowEdit>();
    public IReadOnlySet<int> Conflicts { get; init; } = new HashSet<int>();
    public IReadOnlyList<ChangeEditEntry> Previous { get; init; } = [];
    public PersonalChangeSettings? Baseline { get; init; }

    /// <summary>Puts the saved corrections back on the rows of the current file.</summary>
    public ChangeWorkbookReview Restore(PersonalChangeSettings? personal, string sourceIdentity, string digest, int schoolYear)
    {
        var current = personal?.Year == schoolYear ? personal : null;
        var restored = Table.Restore(current?.Rows, sourceIdentity, digest, schoolYear);
        var conflicts = restored.Conflicts.ToHashSet();
        if (current is { AmbiguousRows: { Count: > 0 } ambiguous })
        {
            var scope = current.AmbiguousLayout ?? current.Layout;
            if (scope.SameColumns(Layout))
            {
                if (current.ReviewedDigest == digest && scope.HeaderRow == Layout.HeaderRow) conflicts.UnionWith(ambiguous.Intersect(Table.RowIds()));
                else
                {
                    var unresolved = (current.AmbiguousOriginals ?? current.History.Select(entry => entry.Original)).ToHashSet();
                    conflicts.UnionWith(Table.RowIds().Where(row => unresolved.Contains(Table.Original(row))));
                }
            }
        }
        return this with { Baseline = personal, Edits = restored.Edits, Conflicts = conflicts, Previous = [.. restored.Unmatched, .. current?.History ?? []] };
    }

    /// <summary>
    /// The corrections as they apply to a newly acquired file, saved even while another row is unreadable. An official correction in
    /// between must not bring an old one back when the earlier wording returns.
    /// </summary>
    public PersonalChangeSettings Reconcile(PersonalChangeSettings previous, string sourceIdentity, string digest, int schoolYear)
    {
        // An appended column can require confirmation even though every old
        // column is still identifiable. Re-anchor rows without accepting the proposal.
        if (RequiresLayoutConfirmation && (previous.Rows is not { } saved || saved.Sheet != Table.Sheet
            || saved.HeaderRow != Table.HeaderRow || saved.PhysicalWidth is not { } width || !(Table.PhysicalWidth > width)
            || Table.RestoredColumns(saved) is null)) return previous;
        var conflicts = Conflicts.Order().ToArray();
        return previous with
        {
            Rows = Table.Save(sourceIdentity, digest, schoolYear, Edits), History = Previous, ReviewedDigest = digest, AmbiguousRows = conflicts,
            AmbiguousOriginals = conflicts.Select(Table.Original).ToArray(), AmbiguousLayout = conflicts.Length == 0 ? null : Layout
        };
    }
}

public enum SavedCorrection { Excluded, DerivedWeekday, PrintedWeekday, Value }
public enum ChangeGroupAction { Exclude, DeriveWeekday, Value, Undo }

/// <summary>Rows with the same problem, or the same saved correction, so that they can be settled together.</summary>
public sealed record ChangeIssueGroup(ChangeErrorCode Code, int Column, IReadOnlyList<int> Rows)
{
    public string Printed { get; init; } = "";
    public bool Formula { get; init; }
    public bool BlankField { get; init; }
    /// <summary>A suggestion that does not have to be followed.</summary>
    public bool Optional { get; init; }
    public SavedCorrection? Saved { get; init; }
    public string? SavedValue { get; init; }
    /// <summary>Identical weekday-only rows for which an earlier decision could not be carried over by itself.</summary>
    public ChangeOriginalRow? Carryover { get; init; }
    public bool OffersPriorExclusion { get; init; }
    public string Id => Saved switch
    {
        SavedCorrection.Excluded => "excluded", SavedCorrection.DerivedWeekday => "derived", SavedCorrection.PrintedWeekday => "printed",
        SavedCorrection.Value => $"field-{Column}-{Rows[0]}", _ => $"{Code}-{Column}-{Rows[0]}"
    };

    public static string DescribeRanges(IEnumerable<int> rows)
    {
        var ranges = new List<(int Start, int End)>();
        foreach (var row in rows.Distinct().Order())
            if (ranges.Count > 0 && ranges[^1].End == row - 1) ranges[^1] = (ranges[^1].Start, row); else ranges.Add((row, row));
        return string.Join(Tr("、"), ranges.Select(range => range.Start == range.End ? Trf($"{range.Start}行目") : Trf($"{range.Start}〜{range.End}行目")));
    }

    public static IReadOnlyList<ChangeIssueGroup> SavedGroups(IReadOnlyDictionary<int, ChangeRowEdit> edits) => edits.OrderBy(pair => pair.Key).SelectMany(pair =>
    {
        var (row, edit) = pair; var found = new List<(SavedCorrection Kind, int Column, string? Value, int Row)>();
        if (edit.Excluded) found.Add((SavedCorrection.Excluded, -1, null, row));
        if (edit.DeriveWeekday) found.Add((SavedCorrection.DerivedWeekday, -2, null, row));
        if (edit.KeepPrintedWeekday) found.Add((SavedCorrection.PrintedWeekday, -3, null, row));
        found.AddRange(edit.Values.OrderBy(value => value.Key).Select(value => (SavedCorrection.Value, value.Key, (string?)value.Value, row)));
        return found;
    }).GroupBy(item => (item.Kind, item.Column, item.Value)).Select(group =>
        new ChangeIssueGroup(ChangeErrorCode.StaleConfirmation, group.Key.Column, group.Select(item => item.Row).ToArray()) { Saved = group.Key.Kind, SavedValue = group.Key.Value }).ToArray();

    public static IReadOnlyList<ChangeIssueGroup> Create(IReadOnlyDictionary<int, IReadOnlyList<ChangeIssue>> issues, ChangeEditTable table,
        IReadOnlyDictionary<int, ChangeRowEdit> edits, IReadOnlySet<int> conflicts, IReadOnlyList<ChangeEditEntry> previous)
    {
        var groups = new List<(ChangeIssueGroup Group, List<int> Rows)>();
        var fields = new Dictionary<(ChangeErrorCode, int, bool), int>(); var carryovers = new Dictionary<ChangeOriginalRow, int>();
        var byOriginal = previous.ToLookup(entry => entry.Original);
        void Add(ChangeIssueGroup group, int row) { var rows = new List<int> { row }; groups.Add((group with { Rows = rows }, rows)); }
        foreach (var (row, problems) in issues.OrderBy(pair => pair.Key))
        foreach (var issue in problems)
        {
            if (issue.Column is not { } column) continue;
            var code = issue.Code == ChangeErrorCode.FormulaCache && issue.CalculatedWeekday is not null ? ChangeErrorCode.WeekdayMismatch : issue.Code;
            if (code != ChangeErrorCode.WeekdayOnly)
            {
                if (conflicts.Contains(row)) continue;
                var value = edits.GetValueOrDefault(row)?.Values.GetValueOrDefault(column) ?? table.Written(row, column);
                var blank = code is ChangeErrorCode.Year or ChangeErrorCode.Classes && ChangeNormalizer.Text(value).Length == 0;
                if (fields.TryGetValue((code, column, blank), out var index)) groups[index].Rows.Add(row);
                else { fields[(code, column, blank)] = groups.Count; Add(new(code, column, []) { BlankField = blank }, row); }
                continue;
            }
            var printed = ChangeNormalizer.Text(issue.PrintedWeekday ?? "");
            var formula = table.Issues(row).TryGetValue(column, out var cell) && cell is ChangeErrorCode.Formula or ChangeErrorCode.FormulaCache;
            var group = new ChangeIssueGroup(code, column, []) { Printed = printed, Formula = formula };
            if (conflicts.Contains(row))
            {
                if (edits.GetValueOrDefault(row)?.IsEmpty == false) continue;
                var original = table.Original(row);
                if (byOriginal[original].Any(entry => !entry.Edit.IsExclusionOnly)) continue;
                if (carryovers.TryGetValue(original, out var index)) groups[index].Rows.Add(row);
                else
                {
                    carryovers[original] = groups.Count;
                    Add(group with { Carryover = original, OffersPriorExclusion = byOriginal[original].Any() && !original.HasUnresolvedFormula }, row);
                }
            }
            else if (groups.Count > 0 && groups[^1] is var last && last.Group.Code == code && last.Group.Column == column && last.Group.Carryover is null
                && last.Rows[^1] == row - 1 && last.Group.Printed == printed && last.Group.Formula == formula) last.Rows.Add(row);
            else Add(group, row);
        }
        return groups.Select(item => item.Group).ToArray();
    }

    /// <summary>Applies one decision to the chosen rows of this group.</summary>
    public void Apply(ChangeGroupAction action, IReadOnlySet<int> selected, IReadOnlyList<string> headers, IDictionary<int, ChangeRowEdit> edits, string value = "")
    {
        foreach (var row in Rows.Where(selected.Contains))
        {
            var edit = edits.TryGetValue(row, out var saved) ? saved : ChangeRowEdit.None;
            edits[row] = action switch
            {
                ChangeGroupAction.Exclude => edit with { Excluded = true },
                ChangeGroupAction.DeriveWeekday => edit.WithWeekday(true),
                ChangeGroupAction.Value when Column >= 0 && Column < headers.Count => edit.WithValue(Column, value, headers[Column]),
                ChangeGroupAction.Undo => Saved switch
                {
                    SavedCorrection.Excluded => edit with { Excluded = false }, SavedCorrection.DerivedWeekday => edit with { DeriveWeekday = false },
                    SavedCorrection.PrintedWeekday => edit with { KeepPrintedWeekday = false }, SavedCorrection.Value => edit.WithoutValue(Column), _ => edit
                },
                _ => edit
            };
            if (edits[row].IsEmpty) edits.Remove(row);
        }
    }

    /// <summary>Excludes the chosen rows of a carry-over group, but only while each still is the same weekday-only row.</summary>
    public void ConfirmExclusions(IReadOnlySet<int> selected, ChangeEditTable table, int schoolYear, IDictionary<int, ChangeRowEdit> edits, ISet<int> conflicts)
    {
        foreach (var row in Rows.Where(row => selected.Contains(row) && conflicts.Contains(row)))
        {
            if (Carryover is null || row <= table.HeaderRow || row > table.Rows.Count || edits.TryGetValue(row, out var edit) && !edit.IsEmpty
                || table.Original(row) != Carryover || !table.IsWrittenWeekdayOnly(row, schoolYear)) continue;
            edits[row] = new() { Excluded = true }; conflicts.Remove(row);
        }
    }
}

/// <summary>What is left to settle for the corrections entered so far.</summary>
public sealed record ChangeVerification(IReadOnlyDictionary<int, IReadOnlyList<ChangeIssue>> Issues, IReadOnlyList<ChangeIssueGroup> Groups,
    ChangeIssueGroup? Suggestions, IReadOnlyList<ChangeIssueGroup> SavedGroups, bool Viable, int? RecordCount, int PendingTargetRows, string? Error)
{
    public static ChangeVerification Evaluate(ChangeWorkbookReview view, IReadOnlyDictionary<int, ChangeRowEdit> edits, IReadOnlySet<int> conflicts, int schoolYear, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var table = view.Table; var saved = ChangeIssueGroup.SavedGroups(edits);
        try
        {
            var issues = table.Review(edits, schoolYear, token);
            ChangeIssueGroup? suggestions = null;
            if (table.WeekdayColumn is { } weekday)
            {
                var rows = table.RowIds().Where(row =>
                {
                    token.ThrowIfCancellationRequested();
                    var edit = edits.GetValueOrDefault(row) ?? ChangeRowEdit.None;
                    return !edit.Excluded && !edit.DeriveWeekday && !edit.KeepPrintedWeekday && !table.Issues(row).ContainsKey(weekday) && !conflicts.Contains(row)
                        && ChangeNormalizer.Text(table.Values(row, edit, schoolYear)[weekday]).Length == 0 && table.NormalizedDate(row, edit, schoolYear) is not null;
                }).ToArray();
                if (rows.Length > 0) suggestions = new(ChangeErrorCode.WeekdayMismatch, weekday, rows) { Optional = true };
            }
            var viable = conflicts.Count == 0 && issues.Values.SelectMany(row => row).All(issue => issue.Code == ChangeErrorCode.UnknownAll);
            var resolution = viable && !view.RequiresLayoutConfirmation ? table.ResolveReviewed(edits, schoolYear, token) : null;
            return new(issues, ChangeIssueGroup.Create(issues, table, edits, conflicts, view.Previous), suggestions, saved, viable,
                resolution?.Records.Count, resolution?.Unresolved.Count ?? 0, null);
        }
        catch (ChangeParseException error)
        {
            return new(new Dictionary<int, IReadOnlyList<ChangeIssue>>(), [], null, saved, false, null, 0, error.Message);
        }
    }
}
