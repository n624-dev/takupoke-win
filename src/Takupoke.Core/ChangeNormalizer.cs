using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Takupoke.Core;

public enum ChangeErrorCode
{
    InvalidArchive, Limit, InvalidXml, MissingSheet, Unsupported, Headers, Date, Year, Classes,
    UnknownAll, Empty, Cancelled, Storage, Formula, FormulaCache, WeekdayMismatch, MergedCells, DateSystem, CellType,
    WeekdayOnly, DefaultYear, ConflictingColumns, StaleConfirmation
}
public sealed class ChangeParseException(ChangeErrorCode code, int? row = null, int? column = null, int? competingColumn = null) : Exception(MessageFor(code, row))
{
    public ChangeErrorCode Code { get; } = code;
    public int? Row { get; } = row;
    /// <summary>The zero-based columns a row problem is about.</summary>
    public int? Column { get; } = column;
    public int? CompetingColumn { get; } = competingColumn;
    /// <summary>Problems that the user can settle row by row. The rest need another file or a fixed one.</summary>
    public static bool IsCorrectable(ChangeErrorCode code) => code is ChangeErrorCode.MissingSheet or ChangeErrorCode.Headers or ChangeErrorCode.Date or ChangeErrorCode.Year
        or ChangeErrorCode.Classes or ChangeErrorCode.UnknownAll or ChangeErrorCode.Empty or ChangeErrorCode.StaleConfirmation or ChangeErrorCode.Formula or ChangeErrorCode.FormulaCache
        or ChangeErrorCode.WeekdayMismatch or ChangeErrorCode.WeekdayOnly or ChangeErrorCode.MergedCells or ChangeErrorCode.CellType or ChangeErrorCode.ConflictingColumns;
    public static string MessageFor(ChangeErrorCode code, int? row = null) => (row is null ? "" : $"{row}行目：") + (code switch
    {
        ChangeErrorCode.MissingSheet => "「時間割変更」シートが見つからないか、重複しています。",
        ChangeErrorCode.Headers => "必要な見出し（学 年・学科・クラス・月日）がないか、見出しが重複しています。",
        ChangeErrorCode.Date => "日付を確定できません。年なし日付の場合は補完する年を指定してください。",
        ChangeErrorCode.DefaultYear => "西暦1900〜9998の学校年度を入力してください。",
        ChangeErrorCode.Year => "学年の指定を読み取れません。",
        ChangeErrorCode.Classes => "クラスの指定を読み取れません。",
        ChangeErrorCode.ConflictingColumns => "同じ項目の列に異なる値があります。元の記載を確認し、使う値を入力してください。",
        ChangeErrorCode.Empty => "時間割変更の行がありません。空の結果では前回の解析結果を置き換えません。",
        ChangeErrorCode.Formula => "見出し、または曜日以外の列に数式があります。この箇所の数式は解析できません。",
        ChangeErrorCode.FormulaCache => "曜日の計算結果が保存されていません。内容を確認して修正できます。",
        ChangeErrorCode.WeekdayMismatch => "曜日と月日が一致しないか、曜日の表記を確認できません。内容を確認して修正できます。",
        ChangeErrorCode.WeekdayOnly => "曜日以外の値がない行があります。内容を確認して、その行を除外できます。",
        ChangeErrorCode.MergedCells => "見出しや表の行に結合セルがあります。結合された値は推測して補えません。",
        ChangeErrorCode.DateSystem => "ブックの日付システムを確認できません。",
        ChangeErrorCode.CellType => "表に未対応のセル形式やExcelのエラー値があります。",
        ChangeErrorCode.Limit => "ファイルが解析可能なサイズ・行数・件数の上限を超えています。",
        ChangeErrorCode.UnknownAll => "「全」の対象クラスを確認し、この行に入力してください。",
        ChangeErrorCode.StaleConfirmation => "資料・補完年度・確認内容が変わりました。現在の資料を解析して、内容を確認し直してください。",
        ChangeErrorCode.Cancelled => "解析を中止しました。",
        ChangeErrorCode.Storage => "解析結果を保存できません。",
        ChangeErrorCode.InvalidArchive => "XLSXの構造を読み取れません。破損・暗号化されたファイルは解析できません。",
        ChangeErrorCode.InvalidXml => "XLSX内の表の構造が不正です。",
        _ => "このXLSXには未対応の構造や外部参照が含まれています。"
    });
}

public static class ChangeNormalizer
{
    public const int MaximumRows = 10_000, MaximumColumns = 128, MaximumRecords = 20_000, MaximumTextBytes = 16 * 1024 * 1024;
    public static string Text(string value) => Regex.Replace(Regex.Replace(value.Normalize(NormalizationForm.FormKC)
        .Replace("\r\n", "\n").Replace('\r', '\n'), "[ \t\f\u000B]+", " "), "\n+", "\n").Trim();
    public static string Token(string value) => Text(value).Replace(" ", "").ToUpperInvariant();
    public static string Number(string value)
    {
        var text = Text(value);
        return Regex.IsMatch(text, @"^-?[0-9]+\.0+$") ? text.Split('.')[0] : text;
    }
    public static int? EffectiveSchoolYear(string? configured, DateOnly today)
    {
        var text = configured?.Trim();
        if (string.IsNullOrEmpty(text)) return today.SchoolYear();
        return text.All(char.IsAsciiDigit) && int.TryParse(text, out var year) && year is >= 1900 and <= 9998 ? year : null;
    }
    public static IReadOnlyList<string> Years(string value)
    {
        var text = Text(value);
        if (Token(text) == "AI") return ["AI"];
        var range = Regex.Match(text, @"^([0-9]+)\s*[～〜~-]\s*([0-9]+)$");
        if (range.Success && int.TryParse(range.Groups[1].Value, out var first) && int.TryParse(range.Groups[2].Value, out var last)
            && first is >= 1 and <= 9 && last is >= 1 and <= 9)
        {
            var result = new List<string>();
            for (var n = first; ; n += first <= last ? 1 : -1)
            {
                result.Add(n.ToString(CultureInfo.InvariantCulture));
                if (n == last) return result;
            }
        }
        if (text.Contains(',') || text.Contains('、'))
        {
            var fields = text.Replace('、', ',').Split(',').Select(Text).ToArray();
            if (fields.Any(field => !Regex.IsMatch(field, "^[1-9]$")) || fields.Distinct().Count() != fields.Length) throw new ChangeParseException(ChangeErrorCode.Year);
            return fields;
        }
        if (Regex.IsMatch(Token(text), "^[0-9]+$") && int.TryParse(Token(text), out var year) && year is >= 1 and <= 9) return [year.ToString(CultureInfo.InvariantCulture)];
        throw new ChangeParseException(ChangeErrorCode.Year);
    }
    /// <summary>The classes written in a cell; null for 「全」, whose targets come from the class catalogue.</summary>
    public static IReadOnlyList<string>? ClassScope(string value)
    {
        if (Token(value) == "全") return null;
        var pieces = Regex.Split(Text(value), "[,，、・･•·]").Select(Token).ToArray();
        if (pieces.Length == 0 || pieces.Any(p => !Regex.IsMatch(p, "^[A-Z0-9]{1,12}$"))) throw new ChangeParseException(ChangeErrorCode.Classes);
        return pieces.Distinct(StringComparer.Ordinal).ToArray();
    }
    public static int HeaderIndex(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        for (var index = 0; index < rows.Count; index++)
            if (RequiredHeaders.All(h => rows[index].Select(Text).Contains(h))) return index;
        throw new ChangeParseException(ChangeErrorCode.Headers);
    }
    public static string SerialDate(string value)
    {
        if (!Regex.IsMatch(value, @"^[0-9]+(\.[0-9]+)?$")) return value;
        if (!double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var days) || days <= 0 || days >= 2_958_466)
            throw new ChangeParseException(ChangeErrorCode.Date);
        // Excel numbers a February 29, 1900 that never existed.
        if ((int)days == 60) throw new ChangeParseException(ChangeErrorCode.Date);
        return new DateTime(1899, 12, 30).AddDays(days < 60 ? days + 1 : days).ToString("yyyy/M/d", CultureInfo.InvariantCulture);
    }
    public static string Date(string value, int? defaultYear)
    {
        var text = SerialDate(Text(value));
        foreach (var separator in new[] { '年', '月', '.', '-' }) text = text.Replace(separator, '/');
        text = Regex.Replace(text.Replace("日", ""), @"\s+", "");
        int year, month, day;
        if (Regex.IsMatch(text, "^[0-9]{4}/[0-9]{1,2}/[0-9]{1,2}$"))
        {
            var parts = text.Split('/').Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
            (year, month, day) = (parts[0], parts[1], parts[2]);
        }
        else if (Regex.IsMatch(text, "^[0-9]{1,2}/[0-9]{1,2}$") && defaultYear is not null)
        {
            var parts = text.Split('/').Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
            (year, month, day) = (defaultYear.Value + (parts[0] <= 3 ? 1 : 0), parts[0], parts[1]);
        }
        else throw new ChangeParseException(ChangeErrorCode.Date);
        if (year is < 1900 or > 9999 || !SchoolDate.TryParse($"{year:D4}-{month:D2}-{day:D2}", out var date)) throw new ChangeParseException(ChangeErrorCode.Date);
        return date.Iso();
    }
    public const string UnreadDate = "月日を確認";
    /// <summary>Days between the two date systems a workbook can use.</summary>
    public const int Offset1904 = 1462;
    public static string? ReadableDate(string value, int? defaultYear, bool uses1904 = false)
    {
        var text = Text(value);
        if (uses1904) text = From1904(text) ?? text;
        try { return SchoolDate.TryParse(Date(text, defaultYear), out var day) ? day.WithoutWeekday() : null; }
        catch (ChangeParseException) { return null; }
    }
    /// <summary>A day number of the 1904 system as a number of the usual one; null for any other text.</summary>
    public static string? From1904(string value) => Regex.IsMatch(Text(value), @"^[0-9]+(?:\.[0-9]+)?\z")
        && double.TryParse(Text(value), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var days)
        ? (days + Offset1904).ToString("0.###############", CultureInfo.InvariantCulture) : null;
    private static string[] WeekdayForms(string day) => [day, day + "曜", day + "曜日", "(" + day + ")"];
    public static string? Weekday(string normalizedDate) => SchoolDate.TryParse(normalizedDate, out var day) ? "日月火水木金土"[(int)day.DayOfWeek].ToString() : null;
    public static bool KnownWeekday(string value) => "日月火水木金土".Any(day => WeekdayForms(day.ToString()).Contains(Text(value)));
    public static bool WeekdayMatches(string value, string normalizedDate) => Weekday(normalizedDate) is { } day && WeekdayForms(day).Contains(Text(value));

    internal enum Field { Period, Kind, Before, After, Teacher, Room, Note, Subject, Reason, Updated }
    /// <summary>The first name of each field is the one the editor adds when a sheet has no such column.</summary>
    internal static IReadOnlyList<(Field Field, string[] Names)> Aliases { get; } =
    [
        (Field.Period, ["時限", "校時", "時間", "限"]),
        (Field.Kind, ["変更種別", "変更内容", "種別"]),
        (Field.Before, ["変更前", "変更前科目", "旧科目", "変更元"]),
        (Field.After, ["変更後", "変更後科目", "新科目", "変更先"]),
        (Field.Teacher, ["教員", "担当", "担当教員", "担任", "教官"]),
        (Field.Room, ["教室", "場所"]),
        (Field.Note, ["備考", "連絡", "メモ", "その他"]),
        (Field.Subject, ["科目", "科目(担当教員)", "科目・担当教員"]),
        (Field.Reason, ["変更理由", "理由"]),
        (Field.Updated, ["更新日時", "最終更新日時"])
    ];
    private static readonly string[] RequiredHeaders = ["学 年", "学科・クラス", "月日"];
    internal static string[]? FieldAliases(string token) => Aliases.FirstOrDefault(field => field.Names.Contains(token)).Names;
    public static bool IsUpdatedHeader(string header) => Aliases[(int)Field.Updated].Names.Contains(Token(header));
    /// <summary>Columns that hold each field, the preferred name first.</summary>
    internal static IReadOnlyDictionary<Field, int[]> Columns(IEnumerable<string> headers)
    {
        var tokens = headers.Select(Token).ToArray();
        return Aliases.ToDictionary(field => field.Field, field => field.Names.SelectMany(name =>
            Enumerable.Range(0, tokens.Length).Where(column => tokens[column] == name)).ToArray());
    }
    /// <summary>The names of the columns a sheet lacks, in the order the editor offers them.</summary>
    public static IReadOnlyList<string> MissingHeaders(IReadOnlyList<string> headers)
    {
        var names = headers.Select(Text).ToHashSet(); var tokens = headers.Select(Token).ToHashSet();
        return RequiredHeaders.Where(name => !names.Contains(name)).Concat(Aliases.Where(field => !field.Names.Any(tokens.Contains)).Select(field => field.Names[0])).ToArray();
    }
    private static string PeriodText(string value) => Number(Regex.Replace(value, "(時限|限目|限)$", ""));

    internal static string OriginalText(IReadOnlyList<string> cells, IReadOnlyList<string> headers, Func<int, string, string>? show = null) =>
        string.Join(" | ", cells.Select((value, column) => (Value: value, Column: column)).Where(cell => cell.Value.Length > 0)
            .Select(cell => (cell.Column < headers.Count && headers[cell.Column].Length > 0 ? headers[cell.Column] : "列" + (cell.Column + 1))
                + ":" + (show is null ? cell.Value : show(cell.Column, cell.Value))));

    /// <summary>The first filled column of a field. Columns that disagree are an error, never a silent choice.</summary>
    internal static int? Resolve(Field field, IReadOnlyList<int> columns, string[] cells, int row, Func<int, ChangeTimestamp?> timestamp)
    {
        var filled = columns.Where(column => Text(cells[column]).Length > 0 && (field != Field.Updated || timestamp(column) is not null)).ToArray();
        if (filled.Length == 0) return null;
        string Comparable(int column)
        {
            var value = Number(cells[column]);
            if (field == Field.Period)
                return ScheduleChange.ParsePeriods(PeriodText(value)) is { } periods ? string.Join(",", periods.Order()) : PeriodText(value);
            return field == Field.Updated && timestamp(column) is { } date ? "date/" + date.Display : value;
        }
        foreach (var column in filled.Skip(1))
            if (Comparable(column) != Comparable(filled[0])) throw new ChangeParseException(ChangeErrorCode.ConflictingColumns, row, filled[0], column);
        return filled[0];
    }

    private const string ReasonPrefix = @"^\s*(変更理由|理由)\s*[:：]\s*(?=\S)";
    private static (string? Reason, string? Remaining) SeparateReason(string dedicated, string note)
    {
        var lines = note.Split('\n');
        string? ReasonOf(string line) => Regex.Match(line, ReasonPrefix) is { Success: true } match ? line[match.Length..] : null;
        if (dedicated.Length > 0)
        {
            // Keep independent notes; suppress only lines repeating the reason verbatim.
            var retained = string.Join("\n", lines.Where(line => ReasonOf(line) != dedicated));
            return (dedicated, retained == note ? null : retained);
        }
        var reasons = lines.Select(ReasonOf).OfType<string>().ToArray();
        return reasons.Length == 0 ? (null, null) : (string.Join("\n", reasons), string.Join("\n", lines.Where(line => ReasonOf(line) is null)).Trim());
    }

    public static IReadOnlyList<ScheduleChange> Parse(IReadOnlyList<IReadOnlyList<string>> rows, int? defaultYear,
        CancellationToken cancellationToken = default, bool allowEmptyPreview = false) =>
        Resolve(rows, defaultYear, cancellationToken, allowEmptyPreview).Records;

    /// <summary>Confirmed rows, plus the 「全」 rows whose school year or grade has no class definition.</summary>
    /// <param name="workbook">The sheet the rows were read from. Its own text is kept as the original record.</param>
    /// <param name="edits">The user's corrections, already applied to <paramref name="rows"/>.</param>
    public static ChangeResolution Resolve(IReadOnlyList<IReadOnlyList<string>> rows, int? defaultYear,
        CancellationToken cancellationToken = default, bool allowEmptyPreview = false,
        ChangeEditTable? workbook = null, IReadOnlyDictionary<int, ChangeRowEdit>? edits = null,
        IReadOnlyDictionary<int, ClassCatalog.Edition>? editions = null)
    {
        if (rows.Count > MaximumRows || rows.Any(r => r.Count > MaximumColumns || r.Any(c => Encoding.UTF8.GetByteCount(c) > 4096))
            || rows.Sum(r => r.Sum(c => (long)Encoding.UTF8.GetByteCount(c))) > MaximumTextBytes) throw new ChangeParseException(ChangeErrorCode.Limit);
        if (defaultYear is < 1900 or > 9998) throw new ChangeParseException(ChangeErrorCode.DefaultYear);
        var index = HeaderIndex(rows);
        var headers = rows[index].Select(h => Text(h) == "時限" ? h : Text(h)).ToArray();
        var nonempty = headers.Where(h => h.Length > 0).ToArray();
        if (nonempty.Distinct().Count() != nonempty.Length) throw new ChangeParseException(ChangeErrorCode.Headers, index + 1);
        var dateIndex = Array.IndexOf(headers, "月日");
        var yearIndex = Array.IndexOf(headers, "学 年");
        var classIndex = Array.IndexOf(headers, "学科・クラス");
        var candidates = Columns(headers);
        var sourceHeaders = workbook is null ? headers : workbook.OriginalHeaders ?? workbook.Headers;
        var table = new List<(int Row, string[] Cells, IReadOnlyList<string> Years, IReadOnlyList<string>? Classes)>();
        for (var i = index + 1; i < rows.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (rows[i].Skip(headers.Length).Any(c => Text(c).Length > 0)) throw new ChangeParseException(ChangeErrorCode.Headers, i + 1);
            var cells = rows[i].Take(headers.Length).Select(Number).Concat(Enumerable.Repeat("", Math.Max(0, headers.Length - rows[i].Count))).ToArray();
            if (cells.All(string.IsNullOrEmpty)) continue;
            try
            {
                cells[dateIndex] = SerialDate(cells[dateIndex]);
                table.Add((i + 1, cells, Years(cells[yearIndex]), ClassScope(cells[classIndex])));
            }
            catch (ChangeParseException error) { throw new ChangeParseException(error.Code, i + 1); }
        }
        var records = new List<ScheduleChange>();
        var unresolved = new List<ChangeUnresolvedTargets>();
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        long textBytes = 0;
        foreach (var row in table)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var edit = edits?.GetValueOrDefault(row.Row) ?? ChangeRowEdit.None;
            ChangeTimestamp? Timestamp(int column) => workbook is null ? ChangeTimestamp.Parse(row.Cells[column]) : workbook.Timestamp(row.Row, column, edit);
            var columns = candidates.ToDictionary(pair => pair.Key, pair => Resolve(pair.Key, pair.Value, row.Cells, row.Row, Timestamp));
            string Value(Field field) => columns[field] is { } column ? row.Cells[column] : "";
            string date;
            try { date = Date(row.Cells[dateIndex], defaultYear); }
            catch (ChangeParseException error) { throw new ChangeParseException(error.Code, row.Row, dateIndex); }
            _ = SchoolDate.TryParse(date, out var day);
            var period = PeriodText(Value(Field.Period));
            var (before, after, teacher, room) = (Value(Field.Before), Value(Field.After), Value(Field.Teacher), Value(Field.Room));
            var (note, content, subject) = (Value(Field.Note), Value(Field.Kind), Value(Field.Subject));
            var dedicated = Value(Field.Reason);
            var (reason, remaining) = SeparateReason(dedicated, note);
            var reasonColumn = dedicated.Length > 0 ? columns[Field.Reason] : columns[Field.Note];
            if (note.Length == 0) note = content;
            if (before.Length == 0 && after.Length == 0 && subject.Length > 0)
            { if (Token(content) == "休講") before = subject; else after = subject; }
            var source = workbook?.Rows[row.Row - 1] ?? row.Cells;
            var raw = OriginalText(source, sourceHeaders);
            var originalKey = workbook?.OriginalKey(row.Row);
            var writtenDate = workbook is null ? day.WithoutWeekday() : workbook.DisplayCell(row.Row, dateIndex, ChangeRowEdit.None, defaultYear);
            var readable = OriginalText(source, sourceHeaders, (column, value) => column == dateIndex ? writtenDate : value);
            var resolved = row.Classes is null ? ClassCatalog.AllTargets(row.Years, day.SchoolYear(), editions ?? ClassCatalog.Editions)
                : new ClassCatalog.Resolution(row.Years.SelectMany(year => row.Classes.Select(name => ClassSelection.Canonical(year + "_" + name))).ToArray());
            var targets = resolved.Confirmed;
            if (resolved.Pending is { } pending)
            {
                textBytes += Encoding.UTF8.GetByteCount(raw) + Encoding.UTF8.GetByteCount(readable);
                if (textBytes > MaximumTextBytes) throw new ChangeParseException(ChangeErrorCode.Limit);
                unresolved.Add(new(row.Row, date, period, pending, targets, resolved.CatalogVersion, raw, readable));
            }
            var all = row.Classes is null && resolved.CatalogVersion is { } version ? new ChangeAllTargets(targets, version, resolved.Pending) : null;
            var signature = string.Join('\u001f', new[] { date, ScheduleChange.NotificationPeriod(period), before, after, teacher, room, note,
                content is "休講" or "補講" ? content : "変更" }.Concat(targets.Order(StringComparer.Ordinal)));
            var occurrence = occurrences[signature] = occurrences.GetValueOrDefault(signature) + 1;
            long targetBytes = targets.Count > 1 ? targets.Sum(target => target.Length) : 0;
            foreach (var name in targets)
            {
                var fields = new[] { date, name, period, before, after, teacher, room, note, raw };
                var canonical = string.Join(" | ", fields.Select(Text).Where(f => f.Length > 0));
                textBytes += fields.Sum(f => (long)Encoding.UTF8.GetByteCount(f)) + Encoding.UTF8.GetByteCount(canonical) + targetBytes;
                if (records.Count >= MaximumRecords || textBytes > MaximumTextBytes) throw new ChangeParseException(ChangeErrorCode.Limit);
                records.Add(new(date, name, period, before, after, teacher, room, note, raw, canonical, content)
                {
                    SourceRow = row.Row, OriginalRowKey = originalKey, AllTargets = all, ExplicitTargets = all is null && targets.Count > 1 ? targets : null,
                    NotificationOccurrence = occurrence > 1 ? occurrence : null,
                    Reason = reason, ReasonSource = reason is not null && reasonColumn is { } from ? headers[from] : null, RemainingNote = remaining,
                    Updated = columns[Field.Updated] is { } updated ? Timestamp(updated) : null,
                    ReadableOriginal = readable == raw ? null : readable, PersonallyEdited = !edit.IsEmpty,
                    PersonalReason = reasonColumn is { } corrected && edit.Values.ContainsKey(corrected),
                    PersonalUpdate = columns[Field.Updated] is { } update && edit.Values.ContainsKey(update)
                });
            }
        }
        if (records.Count == 0 && unresolved.Count == 0 && !allowEmptyPreview) throw new ChangeParseException(ChangeErrorCode.Empty);
        return new(records, unresolved);
    }
}
