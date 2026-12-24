using System.Text.RegularExpressions;
using System.Xml.Linq;
using Takupoke.Core;

namespace Takupoke.Infrastructure.Parsing;

/// <summary>A workbook that can be used as it is, or the weekday problems that stop it.</summary>
public sealed record ChangeTable(IReadOnlyList<IReadOnlyList<string>> Rows, IReadOnlyList<ChangeParseException> Warnings, ChangeEditTable Workbook);

/// <summary>Reads only bounded XML parts in memory. Formulas are never run and links are never followed.</summary>
public static partial class XlsxChangeReader
{
    public const int Version = ClassCatalog.Version;
    public const string SheetName = "時間割変更";
    private const string SpreadsheetNamespace = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string RelationshipNamespace = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string DocumentRelationshipNamespace = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Main = SpreadsheetNamespace;

    public static IReadOnlyList<ScheduleChange> Parse(byte[] data, int schoolYear, CancellationToken cancellationToken = default) =>
        Resolve(data, schoolYear, cancellationToken).Records;
    public static ChangeResolution Resolve(byte[] data, int schoolYear, CancellationToken cancellationToken = default)
    {
        var table = ReadTable(data, schoolYear, cancellationToken);
        return table.Warnings.Count > 0 ? throw table.Warnings[0] : ChangeNormalizer.Resolve(table.Rows, schoolYear, cancellationToken, workbook: table.Workbook);
    }
    public static ChangeTable ReadTable(byte[] data, int schoolYear, CancellationToken cancellationToken = default) => Guard(() =>
    {
        var sheet = Open(data, SheetName, cancellationToken);
        return StrictTable(sheet, ReadCells(sheet, editing: false, cancellationToken), schoolYear, cancellationToken);
    });
    private static T Guard<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception error) when (error is not (ChangeParseException or OperationCanceledException or OutOfMemoryException))
        { throw new ChangeParseException(ChangeErrorCode.InvalidArchive); }
    }

    /// <param name="Formats">Cell styles that show a date; true when the format also shows a clock.</param>
    private sealed record OpenedSheet(XElement Sheet, IReadOnlyList<string> Strings, IReadOnlyList<string> Names, string Name, bool Uses1904, IReadOnlyDictionary<int, bool> Formats);

    /// <param name="requested">Null takes the usual sheet, or the first one of a workbook without it.</param>
    private static OpenedSheet Open(byte[] bytes, string? requested, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var zip = new BoundedZip(bytes);
        if (zip.Contains("xl/vbaProject.bin")) throw new ChangeParseException(ChangeErrorCode.Unsupported);
        XElement Xml(string name, string root, string ns) => BoundedXml.Read(zip.Read(name, BoundedXml.MaximumBytes, token), root, ns, token);
        var workbook = Xml("xl/workbook.xml", "workbook", SpreadsheetNamespace);
        var epoch = (string?)workbook.Element(Main + "workbookPr")?.Attribute("date1904") ?? "0";
        if (epoch is not ("0" or "false" or "1" or "true")) throw new ChangeParseException(ChangeErrorCode.DateSystem);
        if (workbook.Element(Main + "externalReferences") is not null) throw new ChangeParseException(ChangeErrorCode.Unsupported);
        var sheets = workbook.Element(Main + "sheets")?.Elements(Main + "sheet").ToArray() ?? [];
        var names = sheets.Select(sheet => (string?)sheet.Attribute("name")).OfType<string>().ToArray();
        var name = requested ?? (names.Contains(SheetName) ? SheetName : names.FirstOrDefault());
        var chosen = sheets.Where(sheet => (string?)sheet.Attribute("name") == name).ToArray();
        if (name is null || chosen.Length != 1 || (string?)chosen[0].Attribute(XName.Get("id", DocumentRelationshipNamespace)) is not { } id)
            throw new ChangeParseException(ChangeErrorCode.MissingSheet);
        var relationships = Xml("xl/_rels/workbook.xml.rels", "Relationships", RelationshipNamespace)
            .Elements(XName.Get("Relationship", RelationshipNamespace)).Where(r => (string?)r.Attribute("Id") == id).ToArray();
        if (relationships.Length != 1) throw new ChangeParseException(ChangeErrorCode.Unsupported);
        var target = (string?)relationships[0].Attribute("Target");
        if ((string?)relationships[0].Attribute("Type") != DocumentRelationshipNamespace + "/worksheet"
            || ((string?)relationships[0].Attribute("TargetMode") ?? "Internal") != "Internal" || target is null
            || target.IndexOfAny([':', '%', '\\', '?', '#']) >= 0) throw new ChangeParseException(ChangeErrorCode.Unsupported);
        var path = target.StartsWith('/') ? target[1..] : "xl/" + target;
        if (path.Split('/').Any(p => p is "." or "..")) throw new ChangeParseException(ChangeErrorCode.InvalidArchive);
        var strings = zip.Contains("xl/sharedStrings.xml") ? Xml("xl/sharedStrings.xml", "sst", SpreadsheetNamespace).Elements(Main + "si").ToArray() : [];
        if (strings.Length > 50_000) throw new ChangeParseException(ChangeErrorCode.Limit);
        var sheet = Xml(path, "worksheet", SpreadsheetNamespace);
        IReadOnlyDictionary<int, bool> formats = new Dictionary<int, bool>();
        // Formats only tell an update time from a plain number. An unreadable style sheet leaves that time unread.
        if (zip.Contains("xl/styles.xml"))
            try { formats = DateFormats(Xml("xl/styles.xml", "styleSheet", SpreadsheetNamespace)); }
            catch (Exception error) when (error is ChangeParseException or InvalidDataException) { }
        return new(sheet, strings.Select(RichText).ToArray(), names, name, epoch is "1" or "true", formats);
    }
    private static Dictionary<int, bool> DateFormats(XElement styles)
    {
        var result = new Dictionary<int, bool>(); var custom = new Dictionary<int, string>();
        foreach (var format in styles.Element(Main + "numFmts")?.Elements() ?? [])
            if (int.TryParse((string?)format.Attribute("numFmtId"), out var id) && (string?)format.Attribute("formatCode") is { } code) custom[id] = code;
        var style = -1;
        foreach (var format in styles.Element(Main + "cellXfs")?.Elements() ?? [])
        {
            style++;
            if (!int.TryParse((string?)format.Attribute("numFmtId"), out var id)) continue;
            if (id is >= 14 and <= 17 or >= 27 and <= 31 or >= 34 and <= 36 or >= 50 and <= 54 or 57 or 58) result[style] = false;
            else if (id == 22) result[style] = true;
            else if (custom.TryGetValue(id, out var code))
            {
                code = Regex.Replace(code.ToLowerInvariant(), @"""[^""]*""|\\.|\[[^\]]*\]", "");
                if (code.Contains('y') && (code.Contains('d') || code.Contains('m')) || code.Contains('d') && code.Contains('m'))
                    result[style] = code.Contains('h') || code.Contains('s');
            }
        }
        return result;
    }

    /// <summary>The usual layout. Only weekday problems are reported; anything else unexpected rejects the workbook.</summary>
    private static ChangeTable StrictTable(OpenedSheet opened, WorksheetCells content, int schoolYear, CancellationToken token)
    {
        var rows = content.Rows.Select(row => row.ToList()).ToList();
        // The header must be written text, not the saved result of a formula.
        var written = rows.Select(row => (IReadOnlyList<string>)row.ToArray()).ToArray();
        foreach (var formula in content.Formulas) ((string[])written[formula.Row - 1])[formula.Column] = "";
        foreach (var (row, issues) in content.Issues)
            foreach (var (column, issue) in issues) if (issue == ChangeErrorCode.Formula && column < written[row - 1].Count) ((string[])written[row - 1])[column] = "";
        var header = ChangeNormalizer.HeaderIndex(written) + 1;
        var headers = rows[header - 1].Select(ChangeNormalizer.Token).ToArray();
        var date = Array.IndexOf(headers, "月日"); var updated = Array.FindIndex(headers, ChangeNormalizer.IsUpdatedHeader);
        var cellIssues = content.Issues.ToDictionary(pair => pair.Key, pair => (IReadOnlyDictionary<int, ChangeErrorCode>)pair.Value);
        foreach (var (row, issues) in content.Issues.OrderBy(pair => pair.Key))
            foreach (var (column, issue) in issues.OrderBy(pair => pair.Key))
                // A formula above the header matters only where its results reach the table. The update time is only shown, so an unreadable one is left unread.
                if (row <= header || column >= headers.Length || !ChangeNormalizer.IsUpdatedHeader(headers[column]))
                    if (row >= header || issue != ChangeErrorCode.Formula) throw new ChangeParseException(issue, row, column);
        for (var row = header + 1; row <= rows.Count; row++)
        {
            if (date >= rows[row - 1].Count) continue;
            var value = rows[row - 1][date];
            if (content.DateCells.Contains((row, date))) rows[row - 1][date] = value[..10];
            else if (opened.Uses1904) rows[row - 1][date] = ChangeNormalizer.From1904(value) ?? value;
        }
        foreach (var formula in content.Formulas)
        {
            token.ThrowIfCancellationRequested();
            if (formula.Row < header) { rows[formula.Row - 1][formula.Column] = ""; continue; }
            if (formula.Row > header && formula.Column < headers.Length && ChangeNormalizer.IsUpdatedHeader(headers[formula.Column]))
            {
                cellIssues[formula.Row] = new Dictionary<int, ChangeErrorCode>(cellIssues.GetValueOrDefault(formula.Row) ?? new Dictionary<int, ChangeErrorCode>()) { [formula.Column] = ChangeErrorCode.Formula };
                continue;
            }
            if (formula.Row == header || formula.Column >= headers.Length || !ChangeEditTable.IsWeekday(headers[formula.Column])) throw new ChangeParseException(ChangeErrorCode.Formula, formula.Row);
        }
        var warnings = WeekdayWarnings(rows, content.Formulas, header, headers, date, schoolYear, token);
        foreach (var merge in Merges(opened.Sheet)) if (merge.End.Row >= header) throw new ChangeParseException(ChangeErrorCode.MergedCells, merge.End.Row);
        return new(rows, warnings, new(opened.Name, content.Rows[header - 1], content.Rows, header)
        {
            CellIssues = cellIssues, Uses1904 = opened.Uses1904, NumericCells = content.NumericCells, DateCells = content.DateCells, FormattedDates = content.FormattedDates
        });
    }

    private static List<ChangeParseException> WeekdayWarnings(IReadOnlyList<IReadOnlyList<string>> rows, IReadOnlyList<(int Row, int Column, bool HasCache)> formulas,
        int header, string[] headers, int date, int year, CancellationToken token)
    {
        var warnings = new List<ChangeParseException>();
        var columns = Enumerable.Range(0, headers.Length).Where(column => ChangeEditTable.IsWeekday(headers[column])).ToArray();
        if (columns.Length > 1) throw new ChangeParseException(ChangeErrorCode.Headers, header);
        if (columns.Length == 0) return warnings;
        var weekday = columns[0];
        var caches = formulas.Where(formula => formula.Row > header && formula.Column == weekday).ToDictionary(formula => formula.Row, formula => formula.HasCache);
        for (var number = header + 1; number <= rows.Count; number++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows[number - 1];
            if (row.Skip(headers.Length).Any(value => ChangeNormalizer.Text(value).Length > 0)) throw new ChangeParseException(ChangeErrorCode.Headers, number);
            var printed = weekday < row.Count ? row[weekday] : "";
            if (!caches.ContainsKey(number) && string.IsNullOrWhiteSpace(printed)) continue;
            if (!row.Where((value, index) => index != weekday && ChangeNormalizer.Text(value).Length > 0).Any()) { warnings.Add(new(ChangeErrorCode.WeekdayOnly, number, weekday)); continue; }
            if (date >= row.Count) throw new ChangeParseException(ChangeErrorCode.Date, number, date);
            string day;
            try { day = ChangeNormalizer.Date(row[date], year); }
            catch (ChangeParseException) { throw new ChangeParseException(ChangeErrorCode.Date, number, date); }
            if (caches.TryGetValue(number, out var cached) && !cached) warnings.Add(new(ChangeErrorCode.FormulaCache, number, weekday));
            else if (!ChangeNormalizer.WeekdayMatches(printed, day)) warnings.Add(new(ChangeErrorCode.WeekdayMismatch, number, weekday));
        }
        return warnings;
    }
}
