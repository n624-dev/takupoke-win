using System.Globalization;
using System.Text.RegularExpressions;

namespace Takupoke.Core;

/// <summary>One thing the user has to settle in a row.</summary>
public sealed record ChangeIssue(ChangeErrorCode Code, int Row, int? Column = null, string? PrintedWeekday = null, string? CalculatedWeekday = null,
    int? CompetingColumn = null, ChangePendingScope? Scope = null)
{
    public string Message => Code == ChangeErrorCode.UnknownAll && Scope is not null ? Trf($"「全」の一部または全部を確認してください。{Scope.Label}。") : Tr(ChangeParseException.MessageFor(Code));
    internal ChangeParseException Failure() => new(Code, Row, Column, CompetingColumn);
}

public sealed partial record ChangeEditTable
{
    private static string? Attempt(Func<string> read) { try { return read(); } catch (ChangeParseException) { return null; } }
    private static bool Reads(Action read) { try { read(); return true; } catch (ChangeParseException) { return false; } }

    /// <summary>A row with its corrections, padded to the width of the header.</summary>
    public IReadOnlyList<string> Values(int row, ChangeRowEdit edit, int schoolYear)
    {
        if (row <= 0 || row > Rows.Count) return [];
        var values = Rows[row - 1].ToList();
        while (values.Count < Headers.Count) values.Add("");
        foreach (var (column, value) in edit.Values) if (column >= 0 && column < Headers.Count) values[column] = value;
        if (edit.DeriveWeekday && WeekdayColumn is { } weekday && NormalizedDate(values, row, edit, schoolYear) is { } date) values[weekday] = ChangeNormalizer.Weekday(date)!;
        return values;
    }

    /// <summary>A date in the usual date system. The written text, including day numbers and clocks, stays in the table.</summary>
    private string DateValue(string value, int row, int column, ChangeRowEdit edit)
    {
        if (DateCells.Contains((row, column)) && (!edit.Values.TryGetValue(column, out var corrected) || corrected == Written(row, column)))
            return value.Length > 10 ? value[..10] : value;
        return Uses1904 ? ChangeNormalizer.From1904(value) ?? value : value;
    }

    public string? NormalizedDate(IReadOnlyList<string> values, int row, ChangeRowEdit edit, int schoolYear) =>
        DateColumn is { } column && column < values.Count && (Issue(row, column) is null || edit.Values.ContainsKey(column))
            ? Attempt(() => ChangeNormalizer.Date(DateValue(values[column], row, column, edit), schoolYear)) : null;
    public string? NormalizedDate(int row, ChangeRowEdit edit, int schoolYear) => NormalizedDate(Values(row, edit, schoolYear), row, edit, schoolYear);

    private bool CanDeriveWeekday(int row, int column) =>
        Issue(row, column) is null or ChangeErrorCode.Formula or ChangeErrorCode.FormulaCache or ChangeErrorCode.WeekdayMismatch;

    private bool IsWeekdayOnly(IReadOnlyList<string> values, int row, int column, ChangeRowEdit edit)
    {
        var issue = Issue(row, column);
        bool Ignored(int index) => index == column || index < Headers.Count && ChangeNormalizer.IsUpdatedHeader(Headers[index])
            && Issue(row, index) != ChangeErrorCode.MergedCells && Timestamp(row, index, ChangeRowEdit.None) is null && Timestamp(row, index, edit) is null;
        bool OthersEmpty(IReadOnlyList<string> cells) => !cells.Where((value, index) => ChangeNormalizer.Text(value).Length > 0 && !Ignored(index)).Any();
        return issue is null or ChangeErrorCode.Formula or ChangeErrorCode.FormulaCache or ChangeErrorCode.WeekdayOnly
            && (ChangeNormalizer.Text(values[column]).Length > 0 || issue is not null) && OthersEmpty(Rows[row - 1]) && OthersEmpty(values)
            && Issues(row).Keys.All(Ignored) && Sources(row).Keys.All(Ignored);
    }
    public bool IsWrittenWeekdayOnly(int row, int schoolYear) => WeekdayColumn is { } column
        && Values(row, ChangeRowEdit.None, schoolYear) is { } values && column < values.Count && IsWeekdayOnly(values, row, column, ChangeRowEdit.None);

    /// <summary>Exclusions that an earlier version of the app stored by row number, for the same file.</summary>
    public IReadOnlyDictionary<int, ChangeRowEdit> LegacyExclusions(IEnumerable<int> excluded)
    {
        var rows = RowIds().ToHashSet();
        return excluded.Where(rows.Contains).Distinct().ToDictionary(row => row, _ => new ChangeRowEdit { Excluded = true });
    }

    /// <summary>
    /// Every problem that can be corrected, several per row where needed. A header or size problem leaves no row readable and is thrown.
    /// </summary>
    public IReadOnlyDictionary<int, IReadOnlyList<ChangeIssue>> Review(IReadOnlyDictionary<int, ChangeRowEdit> edits, int schoolYear,
        CancellationToken token = default, IReadOnlyDictionary<int, ClassCatalog.Edition>? editions = null)
    {
        if (schoolYear is < 1900 or > 9998) throw new ChangeParseException(ChangeErrorCode.DefaultYear);
        if (Rows.Count > ChangeNormalizer.MaximumRows || Headers.Count > ChangeNormalizer.MaximumColumns || Rows.Any(row => row.Count > ChangeNormalizer.MaximumColumns))
            throw new ChangeParseException(ChangeErrorCode.Limit);
        var names = Headers.Select(ChangeNormalizer.Text).ToArray(); var named = names.Where(name => name.Length > 0).ToArray();
        var (date, grade, classroom) = (Array.IndexOf(names, "月日"), Array.IndexOf(names, "学 年"), Array.IndexOf(names, "学科・クラス"));
        if (HeaderRow <= 0 || HeaderRow > Rows.Count || named.Distinct().Count() != named.Length || named.Count(IsWeekday) > 1 || date < 0 || grade < 0 || classroom < 0)
            throw new ChangeParseException(ChangeErrorCode.Headers);
        var rows = RowIds();
        if (!edits.Keys.All(rows.ToHashSet().Contains)) throw new ChangeParseException(ChangeErrorCode.StaleConfirmation);
        var weekday = WeekdayColumn; var aliases = ChangeNormalizer.Columns(names);
        var result = new SortedDictionary<int, IReadOnlyList<ChangeIssue>>();
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            var edit = edits.GetValueOrDefault(row) ?? ChangeRowEdit.None;
            if (edit.Values.Keys.Any(column => column < 0 || column >= Headers.Count)) throw new ChangeParseException(ChangeErrorCode.StaleConfirmation);
            if (!ValidValues(edit)) throw new ChangeParseException(ChangeErrorCode.Limit);
            if (edit.Excluded) continue;
            var issues = ReviewRow(row, edit, Values(row, edit, schoolYear), (date, grade, classroom, weekday), aliases, schoolYear, editions ?? ClassCatalog.Editions);
            if (issues.Count > 0) result[row] = issues;
        }
        return result;
    }

    private List<ChangeIssue> ReviewRow(int row, ChangeRowEdit edit, IReadOnlyList<string> values, (int Date, int Grade, int Class, int? Weekday) at,
        IReadOnlyDictionary<ChangeNormalizer.Field, int[]> aliases, int schoolYear, IReadOnlyDictionary<int, ClassCatalog.Edition> editions)
    {
        var issues = new List<ChangeIssue>();
        bool Reported(int column) => issues.Any(issue => issue.Column == column);
        void Report(ChangeErrorCode code, int column, string? printed = null, string? calculated = null, ChangePendingScope? scope = null)
        { if (!Reported(column)) issues.Add(new(code, row, column, printed, calculated, Scope: scope)); }
        if (at.Weekday is { } only && IsWeekdayOnly(values, row, only, edit)) return [new(ChangeErrorCode.WeekdayOnly, row, only, values[only])];
        var normalized = NormalizedDate(values, row, edit, schoolYear);
        var day = normalized is null ? null : ChangeNormalizer.Weekday(normalized);
        foreach (var (column, code) in Issues(row).OrderBy(pair => pair.Key))
        {
            // The weekday is compared again below, after any correction of the date.
            if (code is ChangeErrorCode.WeekdayMismatch or ChangeErrorCode.WeekdayOnly) continue;
            // An unreadable update time is shown as unread and never rejects the row.
            if (column < Headers.Count && ChangeNormalizer.IsUpdatedHeader(Headers[column])
                && code is ChangeErrorCode.Date or ChangeErrorCode.CellType or ChangeErrorCode.Formula or ChangeErrorCode.FormulaCache) continue;
            var cached = code == ChangeErrorCode.Formula && normalized is not null && column < values.Count && ChangeNormalizer.WeekdayMatches(values[column], normalized);
            var settled = column == at.Weekday && (cached || edit.DeriveWeekday && normalized is not null && CanDeriveWeekday(row, column));
            if (edit.Values.ContainsKey(column) || settled) continue;
            if (column == at.Weekday && code is ChangeErrorCode.Formula or ChangeErrorCode.FormulaCache)
            {
                if (ChangeNormalizer.Text(values[column]).Length == 0) Report(ChangeErrorCode.FormulaCache, column, calculated: day);
                else if (normalized is not null) Report(ChangeErrorCode.WeekdayMismatch, column, values[column], day);
            }
            else Report(code, column);
        }
        if (normalized is null) Report(ChangeErrorCode.Date, at.Date);
        else if (at.Weekday is { } weekday && ChangeNormalizer.Text(values[weekday]).Length > 0 && !ChangeNormalizer.WeekdayMatches(values[weekday], normalized))
            Report(ChangeErrorCode.WeekdayMismatch, weekday, values[weekday], day);
        IReadOnlyList<string>? grades = null; IReadOnlyList<string>? classes = null;
        if (!Reads(() => grades = ChangeNormalizer.Years(ChangeNormalizer.Number(values[at.Grade])))) Report(ChangeErrorCode.Year, at.Grade);
        var readable = Reads(() => classes = ChangeNormalizer.ClassScope(ChangeNormalizer.Number(values[at.Class])));
        if (!readable) Report(ChangeErrorCode.Classes, at.Class);
        else if (classes is null && grades is not null && SchoolDate.TryParse(normalized, out var date)
            && ClassCatalog.AllTargets(grades, date.SchoolYear(), editions).Pending is { } pending) Report(ChangeErrorCode.UnknownAll, at.Class, scope: pending);
        foreach (var (field, _) in ChangeNormalizer.Aliases)
        {
            if (aliases[field].Length < 2) continue;
            try { ChangeNormalizer.Resolve(field, aliases[field], values.ToArray(), row, column => Timestamp(row, column, edit)); }
            catch (ChangeParseException conflict) { issues.Add(new(conflict.Code, row, conflict.Column, CompetingColumn: conflict.CompetingColumn)); }
        }
        for (var column = Headers.Count; column < values.Count; column++)
            if (ChangeNormalizer.Text(values[column]).Length > 0) { Report(ChangeErrorCode.Headers, column); break; }
        return issues;
    }

    /// <summary>The changes the corrected sheet describes. 「全」 without a class definition stays pending; anything else unsettled is thrown.</summary>
    public ChangeResolution Resolve(IReadOnlyDictionary<int, ChangeRowEdit> edits, int schoolYear, CancellationToken token = default,
        IReadOnlyDictionary<int, ClassCatalog.Edition>? editions = null)
    {
        foreach (var issue in Review(edits, schoolYear, token, editions).Values.SelectMany(issues => issues))
            if (issue.Code != ChangeErrorCode.UnknownAll) throw issue.Failure();
        return ResolveReviewed(edits, schoolYear, token, editions);
    }

    internal ChangeResolution ResolveReviewed(IReadOnlyDictionary<int, ChangeRowEdit> edits, int schoolYear, CancellationToken token,
        IReadOnlyDictionary<int, ClassCatalog.Edition>? editions = null)
    {
        if (DateColumn is not { } date) throw new ChangeParseException(ChangeErrorCode.Headers);
        var table = Enumerable.Repeat<IReadOnlyList<string>>([], Rows.Count).ToArray();
        table[HeaderRow - 1] = Headers;
        var rows = RowIds();
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            var edit = edits.GetValueOrDefault(row) ?? ChangeRowEdit.None;
            if (edit.Excluded) continue;
            var values = Values(row, edit, schoolYear).ToArray();
            values[date] = DateValue(values[date], row, date, edit);
            table[row - 1] = values;
        }
        // Only a table whose every row the user excluded may be empty.
        return ChangeNormalizer.Resolve(table, schoolYear, token, rows.Count > 0 && rows.All(row => edits.GetValueOrDefault(row)?.Excluded == true), this, edits, editions);
    }

    /// <summary>
    /// The changes the unedited file states, for telling the school's changes from the user's own. Rows that cannot be read are left out.
    /// Null when the columns themselves were chosen by the user.
    /// </summary>
    internal IReadOnlyList<ScheduleChange>? WrittenChanges(int schoolYear, CancellationToken token = default)
    {
        if (Sheet != "時間割変更" || OriginalHeaders is not { } original || original.Count > Headers.Count || HeaderSources is { Count: > 0 } || Issues(HeaderRow).Count > 0) return null;
        try { if (ChangeNormalizer.HeaderIndex(Rows) != HeaderRow - 1) return null; } catch (ChangeParseException) { return null; }
        var names = original.Select(ChangeNormalizer.Text).Where(name => name.Length > 0).ToArray();
        if (names.Distinct().Count() != names.Length || names.Count(IsWeekday) > 1 || original.Where((name, column) => name.Length == 0
            ? Headers[column] != "列" + (column + 1) : ChangeNormalizer.Text(Headers[column]) != ChangeNormalizer.Text(name)).Any()) return null;
        var excluded = Review(new Dictionary<int, ChangeRowEdit>(), schoolYear, token).Where(pair => pair.Value.Any(issue => issue.Code != ChangeErrorCode.UnknownAll))
            .Select(pair => pair.Key).ToHashSet();
        excluded.UnionWith(RowIds().Where(row => Rows[row - 1].Skip(original.Count).Any(value => ChangeNormalizer.Text(value).Length > 0)));
        try { return ResolveReviewed(excluded.ToDictionary(row => row, _ => new ChangeRowEdit { Excluded = true }), schoolYear, token).Records; }
        catch (ChangeParseException error) when (error.Code == ChangeErrorCode.Limit) { return null; }
    }

    public string DisplayCell(int row, int column, ChangeRowEdit edit, int? schoolYear)
    {
        // Without a school year only complete dates can be read.
        var values = Values(row, edit, schoolYear ?? 0);
        if (column >= values.Count) return "";
        if (ChangeNormalizer.Text(Headers[column]) != "月日") return values[column];
        return NormalizedDate(values, row, edit, schoolYear ?? 0) is { } date ? ChangeNormalizer.ReadableDate(date, null) ?? ChangeNormalizer.UnreadDate : ChangeNormalizer.UnreadDate;
    }

    /// <summary>A number is an update time only when its cell format shows a date; other numbers stay unread.</summary>
    internal ChangeTimestamp? Timestamp(int row, int column, ChangeRowEdit edit)
    {
        if (edit.Values.TryGetValue(column, out var corrected)) return ChangeTimestamp.Parse(corrected);
        if (Issue(row, column) is not null || column >= Rows[row - 1].Count) return null;
        return NumericCells.Contains((row, column))
            ? FormattedDates.TryGetValue((row, column), out var clock) ? ChangeTimestamp.Serial(Written(row, column), clock, Uses1904) : null
            : ChangeTimestamp.Parse(Written(row, column));
    }

    public string? WeekdayComparison(int row, ChangeRowEdit edit, int schoolYear)
    {
        if (WeekdayColumn is not { } column || NormalizedDate(row, edit, schoolYear) is not { } date) return null;
        var printed = Written(row, column);
        return Trf($"元のファイルの曜日 {(printed.Length == 0 ? Tr("空欄") : printed)} → 補完後 {ChangeNormalizer.Weekday(date)}");
    }

    public string Summary(int row, ChangeRowEdit edit, int schoolYear)
    {
        var values = Values(row, edit, schoolYear);
        return string.Join(Tr("　"), Headers.Select((header, column) =>
        {
            var label = ChangeNormalizer.Token(header) == "学年" ? "学年" : header;
            if (ChangeNormalizer.Text(label) == "月日") return label + " " + DisplayCell(row, column, edit, schoolYear);
            return values[column].Length > 0 ? label + " " + values[column] : label is "学年" or "学科・クラス" ? Trf($"{label} 空欄") : null;
        }).OfType<string>());
    }
}
