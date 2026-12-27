using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Takupoke.Core;

/// <summary>What the user decided for one workbook row. Columns are zero-based.</summary>
public sealed record ChangeRowEdit
{
    public static ChangeRowEdit None { get; } = new();
    public IReadOnlyDictionary<int, string> Values { get; init; } = new Dictionary<int, string>();
    public bool Excluded { get; init; }
    public bool DeriveWeekday { get; init; }
    public bool KeepPrintedWeekday { get; init; }
    [JsonIgnore] public bool IsEmpty => Values.Count == 0 && !Excluded && !DeriveWeekday && !KeepPrintedWeekday;
    [JsonIgnore] public bool IsExclusionOnly => Excluded && Values.Count == 0 && !DeriveWeekday && !KeepPrintedWeekday;

    public ChangeRowEdit WithWeekday(bool derive) => this with { DeriveWeekday = derive, KeepPrintedWeekday = !derive };
    /// <summary>A corrected date also decides the weekday, unless the printed weekday was chosen explicitly.</summary>
    public ChangeRowEdit WithValue(int column, string value, string header)
    {
        var edit = this with { Values = new Dictionary<int, string>(Values) { [column] = value } };
        return ChangeEditTable.IsWeekday(header) ? edit.WithWeekday(false)
            : ChangeNormalizer.Text(header) == "月日" && !edit.KeepPrintedWeekday ? edit with { DeriveWeekday = true } : edit;
    }
    public ChangeRowEdit WithoutValue(int column) => this with { Values = Values.Where(pair => pair.Key != column).ToDictionary() };
    public bool Equals(ChangeRowEdit? other) => other is not null && Excluded == other.Excluded && DeriveWeekday == other.DeriveWeekday
        && KeepPrintedWeekday == other.KeepPrintedWeekday && ChangeEditEquality.Same(Values, other.Values);
    public override int GetHashCode() => HashCode.Combine(Excluded, DeriveWeekday, KeepPrintedWeekday, Values.Count);
}

/// <summary>A source row exactly as written: its cells, their problems and what they were computed from.</summary>
public sealed record ChangeOriginalRow(IReadOnlyList<string> Values, IReadOnlyDictionary<int, ChangeErrorCode> Issues,
    IReadOnlyDictionary<int, string> Sources, bool Date1904 = false)
{
    /// <summary>A copied formula whose origin cannot be found proves nothing about the row.</summary>
    [JsonIgnore] public bool HasUnresolvedFormula => Sources.Values.Any(source => source.StartsWith(ChangeEditTable.UnresolvedFormula, StringComparison.Ordinal));
    public bool Equals(ChangeOriginalRow? other) => other is not null && Date1904 == other.Date1904 && Values.SequenceEqual(other.Values)
        && ChangeEditEquality.Same(Issues, other.Issues) && ChangeEditEquality.Same(Sources, other.Sources);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var value in Values) hash.Add(value, StringComparer.Ordinal);
        hash.Add(Issues.Count); hash.Add(Sources.Count); hash.Add(Date1904);
        return hash.ToHashCode();
    }
}

public sealed record ChangeEditEntry(int Row, ChangeOriginalRow Original, int Occurrences, ChangeRowEdit Edit,
    IReadOnlyDictionary<int, string> ValueLabels, bool? EditedSerialUses1904, int? DateColumn, int DateSchoolYear)
{
    public bool Equals(ChangeEditEntry? other) => other is not null && Row == other.Row && Occurrences == other.Occurrences
        && EditedSerialUses1904 == other.EditedSerialUses1904 && DateColumn == other.DateColumn && DateSchoolYear == other.DateSchoolYear
        && Edit == other.Edit && Original == other.Original && ChangeEditEquality.Same(ValueLabels, other.ValueLabels);
    public override int GetHashCode() => HashCode.Combine(Row, Occurrences, Original);

    public string DisplayValue(int column, bool edited)
    {
        var value = edited ? Edit.Values.GetValueOrDefault(column) ?? "" : column >= 0 && column < Original.Values.Count ? Original.Values[column] : "";
        // Original positions stay with their source row. A corrected field can move when a later workbook adds a column.
        if (edited && ValueLabels.GetValueOrDefault(column) is { } label ? ChangeNormalizer.Text(label) != "月日" : column != DateColumn) return value;
        if (!edited && Original.Issues.ContainsKey(column)) return ChangeNormalizer.UnreadDate;
        var typed = !edited && Original.Sources.GetValueOrDefault(column)?.StartsWith("/type/d/", StringComparison.Ordinal) == true;
        var epoch = edited ? EditedSerialUses1904 ?? Original.Date1904 : Original.Date1904;
        return ChangeNormalizer.ReadableDate(typed && value.Length > 10 ? value[..10] : value, DateSchoolYear, epoch) ?? ChangeNormalizer.UnreadDate;
    }
}

public sealed record ChangeEdits(string SourceIdentity, string Digest, int SchoolYear, string Sheet, IReadOnlyList<string> Headers,
    IReadOnlyList<ChangeEditEntry> Entries, IReadOnlyList<string>? OriginalHeaders, IReadOnlyDictionary<int, string>? HeaderSources,
    int HeaderRow, int? PhysicalWidth)
{
    public bool Equals(ChangeEdits? other) => other is not null && SourceIdentity == other.SourceIdentity && Digest == other.Digest
        && SchoolYear == other.SchoolYear && Sheet == other.Sheet && HeaderRow == other.HeaderRow && PhysicalWidth == other.PhysicalWidth
        && Headers.SequenceEqual(other.Headers) && Entries.SequenceEqual(other.Entries)
        && ChangeEditEquality.Same(OriginalHeaders, other.OriginalHeaders) && ChangeEditEquality.Same(HeaderSources, other.HeaderSources);
    public override int GetHashCode() => HashCode.Combine(SourceIdentity, Digest, SchoolYear, Entries.Count);
}

/// <summary>Which sheet, header row and column names the user confirmed.</summary>
public sealed record ChangeColumnLayout(string Sheet, int HeaderRow, IReadOnlyList<string> Original, IReadOnlyList<string> Headers,
    int? PhysicalWidth = null, IReadOnlyDictionary<int, string>? HeaderSources = null)
{
    public bool SameColumns(ChangeColumnLayout other) => Sheet == other.Sheet && Headers.SequenceEqual(other.Headers)
        && Original.SequenceEqual(other.Original) && ChangeEditEquality.Same(HeaderSources, other.HeaderSources);
    public bool Equals(ChangeColumnLayout? other) => other is not null && HeaderRow == other.HeaderRow && PhysicalWidth == other.PhysicalWidth && SameColumns(other);
    public override int GetHashCode() => HashCode.Combine(Sheet, HeaderRow, PhysicalWidth, Headers.Count);
}

/// <summary>The user's corrections of a selected workbook, for one school year.</summary>
/// <param name="History">Earlier corrections that no longer match a row and are only shown for reference.</param>
/// <param name="AmbiguousRows">Rows of the reviewed file for which an earlier correction must be chosen again.</param>
public sealed record PersonalChangeSettings(int Year, ChangeColumnLayout Layout, ChangeEdits? Rows, IReadOnlyList<ChangeEditEntry> History,
    string? ReviewedDigest = null, IReadOnlyList<int>? AmbiguousRows = null, IReadOnlyList<ChangeOriginalRow>? AmbiguousOriginals = null,
    ChangeColumnLayout? AmbiguousLayout = null, string? ConfirmedLayoutDigest = null, bool NeedsLayoutConfirmation = false)
{
    public bool Equals(PersonalChangeSettings? other) => other is not null && Year == other.Year && Layout == other.Layout && Rows == other.Rows
        && ConfirmedLayoutDigest == other.ConfirmedLayoutDigest && NeedsLayoutConfirmation == other.NeedsLayoutConfirmation
        && ReviewedDigest == other.ReviewedDigest && History.SequenceEqual(other.History) && ChangeEditEquality.Same(AmbiguousRows, other.AmbiguousRows)
        && ChangeEditEquality.Same(AmbiguousOriginals, other.AmbiguousOriginals) && AmbiguousLayout == other.AmbiguousLayout;
    public override int GetHashCode() => HashCode.Combine(Year, ReviewedDigest, History.Count);
}

internal static class ChangeEditEquality
{
    public static bool Same<T>(IReadOnlyDictionary<int, T>? left, IReadOnlyDictionary<int, T>? right) => ReferenceEquals(left, right)
        || (left?.Count ?? 0) == (right?.Count ?? 0) && (left is null || right is null
            || left.All(pair => right.TryGetValue(pair.Key, out var value) && EqualityComparer<T>.Default.Equals(pair.Value, value)));
    public static bool Same<T>(IReadOnlyList<T>? left, IReadOnlyList<T>? right) => ReferenceEquals(left, right)
        || left is not null && right is not null && left.SequenceEqual(right);
}

/// <summary>
/// A sheet as written, with the chosen header row and column names. Row numbers are the workbook's own one-based numbers.
/// Corrections are applied while reading it and never change it.
/// </summary>
public sealed partial record ChangeEditTable(string Sheet, IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string>> Rows, int HeaderRow)
{
    public const string UnresolvedFormula = "unresolved-shared/";
    private static readonly IReadOnlyDictionary<int, ChangeErrorCode> NoIssues = new Dictionary<int, ChangeErrorCode>();
    private static readonly IReadOnlyDictionary<int, string> NoSources = new Dictionary<int, string>();
    public IReadOnlyDictionary<int, IReadOnlyDictionary<int, ChangeErrorCode>> CellIssues { get; init; } = new Dictionary<int, IReadOnlyDictionary<int, ChangeErrorCode>>();
    /// <summary>What a cell's value depends on: a formula that is not run, an Excel error, or the offsets of a merge.</summary>
    public IReadOnlyDictionary<int, IReadOnlyDictionary<int, string>> CellSources { get; init; } = new Dictionary<int, IReadOnlyDictionary<int, string>>();
    public IReadOnlyList<string>? OriginalHeaders { get; init; }
    public IReadOnlyDictionary<int, string>? HeaderSources { get; init; }
    public int? PhysicalWidth { get; init; }
    public bool Uses1904 { get; init; }
    public IReadOnlySet<(int Row, int Column)> NumericCells { get; init; } = new HashSet<(int, int)>();
    public IReadOnlySet<(int Row, int Column)> DateCells { get; init; } = new HashSet<(int, int)>();
    /// <summary>Numeric cells whose format shows a date; true when it also shows a clock.</summary>
    public IReadOnlyDictionary<(int Row, int Column), bool> FormattedDates { get; init; } = new Dictionary<(int, int), bool>();

    public static bool IsWeekday(string header) => ChangeNormalizer.Token(header) is "曜日" or "曜";
    private static bool IsNumber(string value) => Regex.IsMatch(ChangeNormalizer.Text(value), @"^[0-9]+(?:\.[0-9]+)?\z");
    public IReadOnlyDictionary<int, ChangeErrorCode> Issues(int row) => CellIssues.GetValueOrDefault(row) ?? NoIssues;
    private ChangeErrorCode? Issue(int row, int column) => Issues(row).TryGetValue(column, out var code) ? code : null;
    private IReadOnlyDictionary<int, string> Sources(int row) => CellSources.GetValueOrDefault(row) ?? NoSources;
    public int? DateColumn => Column(header => ChangeNormalizer.Text(header) == "月日");
    public int? WeekdayColumn => Column(IsWeekday);
    private int? Column(Func<string, bool> matches)
    {
        for (var column = 0; column < Headers.Count; column++) if (matches(Headers[column])) return column;
        return null;
    }
    public string Written(int row, int column) => Rows[row - 1] is var cells && column >= 0 && column < cells.Count ? cells[column] : "";

    public IReadOnlyList<int> RowIds()
    {
        if (HeaderRow <= 0) return [];
        return Enumerable.Range(HeaderRow + 1, Math.Max(0, Rows.Count - HeaderRow)).Where(row =>
            Rows[row - 1].Any(value => !string.IsNullOrWhiteSpace(value)) || Issues(row).Count > 0 || Sources(row).Count > 0).ToArray();
    }

    public ChangeOriginalRow Original(int row)
    {
        // An omitted trailing cell and an explicit blank are the same input.
        var values = Rows[row - 1].ToList();
        while (values.Count > 0 && values[^1].Length == 0) values.RemoveAt(values.Count - 1);
        return new(values, Issues(row), Sources(row), Uses1904 && DateColumn is { } column && column < values.Count && IsNumber(values[column]));
    }

    /// <summary>Stable across row moves. Never use the printable row as an identifier.</summary>
    internal string? OriginalKey(int row, bool legacy = false)
    {
        var original = Original(row);
        if (original.HasUnresolvedFormula) return null;
        // Appending columns with no cells in this row does not change its identity.
        var width = legacy ? int.MaxValue : Math.Max(original.Values.Count,
            original.Issues.Keys.Concat(original.Sources.Keys).DefaultIfEmpty(-1).Max() + 1);
        return NotificationDiff.Digest(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            Sheet, Headers = (OriginalHeaders ?? Headers).Take(width),
            HeaderSources = (HeaderSources ?? NoSources).Where(pair => pair.Key < width).OrderBy(pair => pair.Key),
            original.Values, original.Date1904, Issues = original.Issues.OrderBy(pair => pair.Key), Sources = original.Sources.OrderBy(pair => pair.Key)
        }));
    }

    /// <summary>The corrections in the form that is stored, tied to the exact rows they were made for.</summary>
    public ChangeEdits? Save(string sourceIdentity, string digest, int schoolYear, IReadOnlyDictionary<int, ChangeRowEdit> edits, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var active = edits.Where(pair => !pair.Value.IsEmpty).OrderBy(pair => pair.Key).ToArray();
        if (active.Length == 0) return null;
        var rows = RowIds(); var known = rows.ToHashSet();
        if (sourceIdentity.Length == 0 || digest.Length == 0 || active.Any(pair => !known.Contains(pair.Key) || !ValidValues(pair.Value)))
            throw new ChangeParseException(ChangeErrorCode.StaleConfirmation);
        var occurrences = new Dictionary<ChangeOriginalRow, int>();
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            var original = Original(row); occurrences[original] = occurrences.GetValueOrDefault(original) + 1;
        }
        var date = DateColumn;
        return new(sourceIdentity, digest, schoolYear, Sheet, Headers, active.Select(pair =>
        {
            var original = Original(pair.Key); var edit = pair.Value;
            return new ChangeEditEntry(pair.Key, original, occurrences[original], edit, edit.Values.Keys.ToDictionary(column => column, column => Headers[column]),
                date is { } column && edit.Values.TryGetValue(column, out var value) && IsNumber(value) ? Uses1904 : null, date, schoolYear);
        }).ToArray(), OriginalHeaders, HeaderSources, HeaderRow, PhysicalWidth);
    }
    private bool ValidValues(ChangeRowEdit edit) => edit.Values.All(pair => pair.Key >= 0 && pair.Key < Headers.Count
        && System.Text.Encoding.UTF8.GetByteCount(pair.Value) <= 4096);

    /// <summary>
    /// Where each saved column is now. The written columns must keep their positions; a column the editor added
    /// follows its own unique name when the school's file gains a column.
    /// </summary>
    internal Dictionary<int, int>? RestoredColumns(ChangeEdits saved)
    {
        var previous = saved.OriginalHeaders ?? saved.Headers; var current = OriginalHeaders ?? Headers;
        var before = saved.HeaderSources ?? NoSources; var after = HeaderSources ?? NoSources;
        if (previous.SequenceEqual(current) && saved.Headers.SequenceEqual(Headers) && ChangeEditEquality.Same(before, after))
            return Enumerable.Range(0, Headers.Count).ToDictionary(column => column);
        if (saved.PhysicalWidth is not { } old || PhysicalWidth is not { } width || old >= width || saved.Headers.Count < old || Headers.Count < width
            || current.Count < previous.Count || !current.Take(previous.Count).SequenceEqual(previous)
            || !ChangeEditEquality.Same(before, after.Where(pair => pair.Key < old).ToDictionary())
            || !saved.Headers.Take(old).SequenceEqual(Headers.Take(old))) return null;
        var mapping = Enumerable.Range(0, old).ToDictionary(column => column);
        for (var column = old; column < saved.Headers.Count; column++)
        {
            var candidates = Enumerable.Range(old, Headers.Count - old).Where(index => Headers[index] == saved.Headers[column]).ToArray();
            if (candidates.Length == 1) mapping[column] = candidates[0];
        }
        return mapping;
    }

    /// <summary>
    /// Finds the rows that saved corrections belong to. Another version of the file only takes over a decision that every
    /// identical row shared; the other rows are listed as conflicts and never guessed.
    /// </summary>
    public ChangeRestoredEdits Restore(ChangeEdits? saved, string sourceIdentity, string digest, int schoolYear)
    {
        if (saved is null) return new(new Dictionary<int, ChangeRowEdit>(), new HashSet<int>(), []);
        var same = saved.Digest == digest;
        if (saved.SourceIdentity != sourceIdentity || saved.SchoolYear != schoolYear || saved.Sheet != Sheet
            || RestoredColumns(saved) is not { } columns || same && saved.HeaderRow != HeaderRow)
            return new(new Dictionary<int, ChangeRowEdit>(), new HashSet<int>(), saved.Entries);
        var groups = RowIds().GroupBy(Original).ToDictionary(group => group.Key, group => group.ToArray());
        var edits = new Dictionary<int, ChangeRowEdit>(); var conflicts = new HashSet<int>(); var unmatched = new List<ChangeEditEntry>();
        var mapped = new List<ChangeEditEntry>();
        foreach (var entry in saved.Entries)
        {
            if (entry.Edit.Values.Keys.Any(column => !columns.ContainsKey(column))) { unmatched.Add(entry); continue; }
            var values = entry.Edit.Values.ToDictionary(pair => columns[pair.Key], pair => pair.Value);
            mapped.Add(entry with { Edit = entry.Edit with { Values = values }, ValueLabels = values.Keys.ToDictionary(column => column, column => Headers[column]) });
        }
        foreach (var group in mapped.GroupBy(entry => entry.Original))
        {
            var previous = group.ToArray(); var first = previous[0];
            if (!groups.TryGetValue(group.Key, out var rows) || previous.Any(entry => entry.EditedSerialUses1904 is { } epoch && epoch != Uses1904))
            { unmatched.AddRange(previous); continue; }
            if (same)
            {
                foreach (var entry in previous) if (rows.Contains(entry.Row)) edits[entry.Row] = entry.Edit;
                continue;
            }
            var count = first.Occurrences;
            var complete = previous.Length == count && previous.Select(entry => entry.Row).Distinct().Count() == count
                && previous.All(entry => entry.Row > saved.HeaderRow && entry.Occurrences == count && entry.Edit == first.Edit);
            // When every copy of a weekday-only row was excluded, fewer copies still get the same decision.
            var fewer = rows.Length < count && first.Edit.IsExclusionOnly && rows.All(row => IsWrittenWeekdayOnly(row, schoolYear));
            if (complete && !group.Key.HasUnresolvedFormula && (rows.Length == count || fewer))
                foreach (var row in rows) edits[row] = first.Edit;
            else { conflicts.UnionWith(rows); unmatched.AddRange(previous); }
        }
        return new(edits, conflicts, unmatched.OrderBy(entry => entry.Row).ToArray());
    }

    /// <summary>An earlier correction applied to an identical row; null when its columns cannot be found again with certainty.</summary>
    public ChangeRowEdit? PriorEdit(ChangeEditEntry entry, int row, int schoolYear)
    {
        if (row <= HeaderRow || row > Rows.Count || Original(row) != entry.Original) return null;
        var labels = Headers.Select(ChangeNormalizer.Text).ToArray(); var tokens = Headers.Select(ChangeNormalizer.Token).ToArray();
        var values = new Dictionary<int, string>();
        foreach (var (old, value) in entry.Edit.Values)
        {
            if (entry.ValueLabels.GetValueOrDefault(old) is not { } saved) return null;
            var label = ChangeNormalizer.Text(saved);
            if (label.Length == 0 || Regex.IsMatch(label, @"^列[0-9]+\z")) return null;
            var matches = Enumerable.Range(0, labels.Length).Where(index => labels[index] == label).ToArray();
            if (matches.Length != 1 || values.ContainsKey(matches[0])) return null;
            var column = matches[0];
            if (ChangeNormalizer.FieldAliases(tokens[column]) is { } aliases && tokens.Count(aliases.Contains) != 1) return null;
            if (IsWeekday(label) && tokens.Count(token => token is "曜日" or "曜") != 1) return null;
            if (label == "月日")
            {
                if (entry.DateColumn != column || entry.DateSchoolYear != schoolYear) return null;
                if (IsNumber(value) && entry.EditedSerialUses1904 != Uses1904) return null;
            }
            values[column] = value;
        }
        return entry.Edit with { Values = values };
    }
}

public sealed record ChangeRestoredEdits(IReadOnlyDictionary<int, ChangeRowEdit> Edits, IReadOnlySet<int> Conflicts, IReadOnlyList<ChangeEditEntry> Unmatched);
