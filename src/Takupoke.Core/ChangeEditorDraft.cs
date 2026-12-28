namespace Takupoke.Core;

/// <summary>
/// Corrections while they are being entered. Nothing is saved from here; <see cref="Reviewed"/> and <see cref="Edits"/> are handed
/// over once <see cref="CanApply"/> says that every question of the current input was settled.
/// </summary>
public sealed class ChangeEditorDraft
{
    private readonly Dictionary<int, ChangeRowEdit> _edits;
    private readonly HashSet<int> _conflicts;
    private readonly int _schoolYear;
    private ChangeWorkbookReview _view;
    private int _revision, _verified = -1, _reload;

    public Func<bool> BeginReload()
    {
        var revision = _revision;
        var request = ++_reload;
        return () => request == _reload && revision == _revision;
    }

    public ChangeEditorDraft(ChangeWorkbookReview view, int schoolYear)
    { _view = view; _schoolYear = schoolYear; _edits = view.Edits.ToDictionary(); _conflicts = view.Conflicts.ToHashSet(); }

    public ChangeEditTable Table => _view.Table;
    public ChangeColumnLayout Layout => _view.Layout;
    public IReadOnlyList<string> Sheets => _view.Sheets;
    public bool RequiresLayoutConfirmation => _view.RequiresLayoutConfirmation;
    public IReadOnlyList<ChangeEditEntry> Previous => _view.Previous;
    public IReadOnlyDictionary<int, ChangeRowEdit> Edits => _edits;
    public IReadOnlySet<int> Conflicts => _conflicts;
    /// <summary>The last finished check, which can describe an earlier input.</summary>
    public ChangeVerification? Verification { get; private set; }
    public bool Verified => _verified == _revision;
    public bool CanApply => Verified && Verification is { Viable: true, Error: null } && !RequiresLayoutConfirmation;
    /// <summary>Something was entered that closing would lose.</summary>
    public bool Changed { get; private set; }
    public ChangeWorkbookReview Reviewed => _view with { Layout = Layout with { Headers = Table.Headers }, Conflicts = _conflicts.ToHashSet() };

    /// <summary>Rows that still have a question, including an earlier correction that must be chosen again.</summary>
    public IReadOnlySet<int> PendingRows => (Verification?.Issues.Keys ?? []).Union(_conflicts).ToHashSet();
    public IReadOnlyList<int> EditedRows => _edits.Where(pair => !pair.Value.IsEmpty).Select(pair => pair.Key).Order().ToArray();
    /// <summary>Conflicts that no group lists.</summary>
    public IReadOnlyList<int> SeparateConflicts => _conflicts.Except((Verification?.Groups ?? []).Where(group => group.Carryover is not null).SelectMany(group => group.Rows)).Order().ToArray();
    public ChangeRowEdit Edit(int row) => _edits.GetValueOrDefault(row) ?? ChangeRowEdit.None;
    public IReadOnlyList<ChangeIssue> Issues(int row) => Verification?.Issues.GetValueOrDefault(row) ?? [];

    private void Touch() { _revision++; Changed = true; }
    internal void Set(int row, ChangeRowEdit edit)
    {
        if (edit == Edit(row)) return;
        if (edit.IsEmpty) _edits.Remove(row); else _edits[row] = edit;
        Touch();
    }
    public void SetValue(int row, int column, string value) => Set(row, Edit(row).WithValue(column, value, Table.Headers[column]));
    /// <summary>Takes the written value although the file does not prove it, as for a saved formula result.</summary>
    public void KeepWritten(int row, int column) { var edit = Edit(row); Set(row, edit with { Values = new Dictionary<int, string>(edit.Values) { [column] = Table.Written(row, column) } }); }
    public void SetWeekday(int row, bool derive) => Set(row, Edit(row).WithWeekday(derive));
    public void SetExcluded(int row, bool excluded) => Set(row, Edit(row) with { Excluded = excluded });
    public void Reset(int row) => Set(row, ChangeRowEdit.None);
    /// <summary>What the field of a cell starts with.</summary>
    public string FieldText(int row, int column)
    {
        var edit = Edit(row);
        if (edit.Values.TryGetValue(column, out var entered)) return entered;
        var values = Table.Values(row, edit, _schoolYear);
        if (ChangeNormalizer.Text(Table.Headers[column]) != "月日") return values[column];
        return SchoolDate.TryParse(Table.NormalizedDate(values, row, edit, _schoolYear) ?? "", out var day) ? IsEnglish ? day.Iso() : day.WithoutWeekday() : "";
    }

    public IReadOnlyList<ChangeEditEntry> PriorEntries(int row) => _conflicts.Contains(row) ? Previous.Where(entry => entry.Original == Table.Original(row)).ToArray() : [];
    public ChangeRowEdit? PriorEdit(ChangeEditEntry entry, int row) => Table.PriorEdit(entry, row, _schoolYear);
    public void UsePrior(ChangeEditEntry entry, int row)
    {
        if (!_conflicts.Contains(row) || PriorEdit(entry, row) is not { } edit) return;
        if (edit.IsEmpty) _edits.Remove(row); else _edits[row] = edit;
        _conflicts.Remove(row); Touch();
    }
    /// <summary>Settles a conflict with what is entered for the row now.</summary>
    public void KeepRow(int row) { if (_conflicts.Remove(row)) Touch(); }
    public void RemovePrevious(ChangeEditEntry entry)
    {
        var index = Previous.ToList().FindIndex(item => ReferenceEquals(item, entry));
        if (index < 0) return;
        _view = _view with { Previous = Previous.Where((_, position) => position != index).ToArray() }; Touch();
    }

    public void SetHeader(int column, string name)
    {
        if (Table.Headers[column] == name) return;
        var headers = Table.Headers.ToArray(); headers[column] = name;
        _view = _view with { Table = Table with { Headers = headers } }; Touch();
    }
    public void ConfirmLayout()
    {
        if (!RequiresLayoutConfirmation) return;
        _view = _view with { Layout = Layout with { Headers = Table.Headers }, RequiresLayoutConfirmation = false }; Touch();
    }

    /// <summary>The rows of an opened group that still belong to it.</summary>
    public IReadOnlySet<int> ActiveRows(ChangeIssueGroup group)
    {
        if (!Verified || Verification is not { } verification) return new HashSet<int>();
        if (group.Saved is not null)
            return verification.SavedGroups.Where(live => live.Saved == group.Saved && live.Column == group.Column && live.SavedValue == group.SavedValue)
                .SelectMany(live => live.Rows).Intersect(group.Rows).Except(_conflicts).ToHashSet();
        var candidates = group.Optional ? verification.Suggestions is { } suggestions ? [suggestions] : [] : verification.Groups;
        var rows = candidates.Where(live => live.Code == group.Code && live.Column == group.Column && live.Printed == group.Printed && live.Formula == group.Formula
            && live.BlankField == group.BlankField && live.Carryover == group.Carryover).SelectMany(live => live.Rows).Intersect(group.Rows);
        return (group.Carryover is null ? rows.Except(_conflicts) : rows.Intersect(_conflicts)).ToHashSet();
    }
    public bool CanDeriveWeekday(IEnumerable<int> rows) => rows.All(row => Table.NormalizedDate(row, Edit(row), _schoolYear) is not null);
    public void Apply(ChangeIssueGroup group, ChangeGroupAction action, IEnumerable<int> selected, string value = "")
    {
        var rows = selected.Intersect(ActiveRows(group)).ToHashSet();
        if (rows.Count == 0) return;
        if (group.Carryover is not null) group.ConfirmExclusions(rows, Table, _schoolYear, _edits, _conflicts);
        else group.Apply(action, rows, Table.Headers, _edits, value);
        Touch();
    }

    /// <summary>Checks the current input in the background. False when newer input replaced it meanwhile.</summary>
    public async Task<bool> VerifyAsync(CancellationToken token)
    {
        if (Verified) return true;
        var (revision, view, edits, conflicts) = (_revision, _view, _edits.ToDictionary(), _conflicts.ToHashSet());
        var result = await Task.Run(() => ChangeVerification.Evaluate(view, edits, conflicts, _schoolYear, token), token);
        if (token.IsCancellationRequested || revision != _revision) return false;
        Verification = result; _verified = revision;
        return true;
    }

    /// <summary>What the timetable would show, without the rows that still have a question.</summary>
    /// <returns>The changes and the number of rows left out.</returns>
    public (ChangeResolution Resolution, int Omitted) Preview(CancellationToken token = default)
    {
        var omitted = Table.Review(_edits, _schoolYear, token).Where(pair => pair.Value.Any(issue => issue.Code != ChangeErrorCode.UnknownAll)).Select(pair => pair.Key).Union(_conflicts).ToArray();
        var edits = _edits.ToDictionary();
        foreach (var row in omitted) edits[row] = Edit(row) with { Excluded = true };
        return (Table.Resolve(edits, _schoolYear, token), omitted.Length);
    }

    public string Summary(int row) => Table.Summary(row, Edit(row), _schoolYear);
    public string? WeekdayComparison(int row) => Table.WeekdayComparison(row, Edit(row), _schoolYear);
    public string WrittenText(int row, int column) => Table.Written(row, column).Length == 0 ? Tr("元のファイルは空欄") : Trf($"元のファイル　{Table.DisplayCell(row, column, ChangeRowEdit.None, _schoolYear)}");
    public string ProblemLabel(ChangeIssue issue)
    {
        var headings = string.Join(Tr("・"), new[] { issue.Column, issue.CompetingColumn }.Where(column => column >= 0 && column < Table.Headers.Count).Select(column => Table.Headers[column!.Value]));
        return headings.Length == 0 ? issue.Message : Trf($"{headings}　{issue.Message}");
    }
    public string GroupTitle(ChangeIssueGroup group)
    {
        if (group.Saved is { } saved) return saved switch
        {
            SavedCorrection.Excluded => Tr("除外した行"), SavedCorrection.DerivedWeekday => Tr("曜日を補完した行"), SavedCorrection.PrintedWeekday => Tr("記載の曜日を使う行"),
            _ when group.Column >= Table.Headers.Count => Tr("列"),
            _ => Trf($"{Table.Headers[group.Column]}　{(group.SavedValue is { Length: > 0 } ? Table.DisplayCell(group.Rows[0], group.Column, Edit(group.Rows[0]), _schoolYear) : Tr("空欄"))}")
        };
        return group.Code switch
        {
            ChangeErrorCode.WeekdayOnly => group.Printed.Length == 0 ? Tr("曜日の数式だけの行") : Trf($"「{group.Printed}」だけの行"),
            ChangeErrorCode.WeekdayMismatch => Tr("曜日を日付から補完"), ChangeErrorCode.FormulaCache => Tr("曜日の数式を確認"),
            ChangeErrorCode.Year => group.BlankField ? Tr("学年が空欄の変更") : Tr("学年を確認"), ChangeErrorCode.Date => Tr("月日を確認"),
            ChangeErrorCode.Classes => group.BlankField ? Tr("学科・クラスが空欄の変更") : Tr("学科・クラスを確認"),
            ChangeErrorCode.UnknownAll => Tr("「全」の対象クラスを確認"), _ => ProblemLabel(new(group.Code, group.Rows[0], group.Column))
        };
    }
    /// <summary>What saving will do, for the last question before it.</summary>
    public string ConfirmationText() => Verification is not { } verification ? ""
        : verification.PendingTargetRows > 0 ? Trf($"確認できた範囲を時間割に反映します。{verification.PendingTargetRows}行に対象クラスの確認が残ります。")
        : verification.RecordCount == 0 ? Tr("すべての行を除外し、時間割変更を0件として反映します。")
        : _edits.Where(pair => pair.Value.Excluded).Select(pair => pair.Key).ToArray() is { Length: > 0 } excluded ? Trf($"除外する行：{ChangeIssueGroup.DescribeRanges(excluded)}")
        : Tr("確認した内容で時間割を更新します。");
}
