using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Takupoke.Core;

namespace Takupoke.Infrastructure.Parsing;

public static partial class XlsxChangeReader
{
    /// <summary>Cells as written. A cell that cannot be taken as written has an issue; <see cref="Sources"/> records what it depends on.</summary>
    private sealed class WorksheetCells
    {
        public List<IReadOnlyList<string>> Rows { get; } = [];
        public List<(int Row, int Column, bool HasCache)> Formulas { get; } = [];
        public Dictionary<int, Dictionary<int, ChangeErrorCode>> Issues { get; } = [];
        public Dictionary<int, Dictionary<int, string>> Sources { get; } = [];
        public HashSet<(int Row, int Column)> NumericCells { get; } = [];
        public HashSet<(int Row, int Column)> DateCells { get; } = [];
        public Dictionary<(int Row, int Column), bool> FormattedDates { get; } = [];
        public ChangeErrorCode? Issue(int row, int column) => Issues.GetValueOrDefault(row) is { } issues && issues.TryGetValue(column, out var issue) ? issue : null;
        public string? Source(int row, int column) => Sources.GetValueOrDefault(row)?.GetValueOrDefault(column);
        public void Report(int row, int column, ChangeErrorCode issue) => (Issues.TryGetValue(row, out var issues) ? issues : Issues[row] = [])[column] = issue;
        public void SetSource(int row, int column, string source) => (Sources.TryGetValue(row, out var sources) ? sources : Sources[row] = [])[column] = source;
        public void AddSource(int row, int column, string source) => SetSource(row, column, Source(row, column) + source);
    }

    /// <summary>Joins texts with their lengths, so that a separator inside one can never look like another.</summary>
    private static string Framed(IEnumerable<string> fields) => string.Concat(fields.Select(field => Encoding.UTF8.GetByteCount(field).ToString(CultureInfo.InvariantCulture) + ":" + field));
    private static IEnumerable<string> AttributeFields(XElement element, params string[] except) => element.Attributes()
        .Where(attribute => !attribute.IsNamespaceDeclaration && !except.Contains(attribute.Name.LocalName)).OrderBy(attribute => attribute.Name.LocalName, StringComparer.Ordinal)
        .SelectMany(attribute => new[] { attribute.Name.LocalName, attribute.Value });

    /// <param name="editing">Also records formulas and types, which identify an unchanged row in a later version of the file.</param>
    private static WorksheetCells ReadCells(OpenedSheet opened, bool editing, CancellationToken token)
    {
        var data = opened.Sheet.Element(Main + "sheetData") ?? throw new ChangeParseException(ChangeErrorCode.InvalidXml);
        var result = new WorksheetCells();
        var cellCount = 0; long bytes = 0, ranged = 0;
        var ranges = new List<((int Row, int Column) Start, (int Row, int Column) End, string? Fingerprint)>();
        var masters = new Dictionary<string, (int Row, int Column, string Fingerprint)>(); var repeated = new HashSet<string>();
        var followers = new List<(int Row, int Column, string Group)>();
        foreach (var row in data.Elements(Main + "row"))
        {
            token.ThrowIfCancellationRequested();
            if (!int.TryParse((string?)row.Attribute("r"), NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number <= result.Rows.Count || number > ChangeNormalizer.MaximumRows)
                throw new ChangeParseException(ChangeErrorCode.Limit);
            var cells = new List<string>(); var seen = new HashSet<int>();
            foreach (var cell in row.Elements(Main + "c"))
            {
                if (++cellCount > 100_000 || (string?)cell.Attribute("r") is not { } reference) throw new ChangeParseException(ChangeErrorCode.Limit);
                var position = Coordinate(reference); var column = position.Column;
                if (position.Row != number || !seen.Add(column)) throw new ChangeParseException(ChangeErrorCode.InvalidXml);
                var formula = cell.Element(Main + "f"); var kind = (string?)formula?.Attribute("t");
                var type = (string?)cell.Attribute("t") is { Length: > 0 } written ? written : "n"; var value = cell.Element(Main + "v")?.Value ?? "";
                if (formula is not null)
                {
                    if (Encoding.UTF8.GetByteCount(formula.Value) > 32_768) throw new ChangeParseException(ChangeErrorCode.Limit);
                    result.Formulas.Add((number, column, value.Length > 0 && type is "n" or "str" or "s" or "b" or "d"));
                    if (kind is "array" or "dataTable")
                    {
                        // The other cells of the range hold only the formula's last saved result.
                        var (start, end) = Range((string?)formula.Attribute("ref"));
                        if (start != position || start.Row > end.Row || start.Column > end.Column) throw new ChangeParseException(ChangeErrorCode.InvalidXml);
                        ranged += (long)(end.Row - start.Row + 1) * (end.Column - start.Column + 1);
                        if (ranged > 100_000) throw new ChangeParseException(ChangeErrorCode.Limit);
                        ranges.Add((start, end, editing ? NotificationDiff.Digest(Framed([formula.Value, .. AttributeFields(formula, "ref")])) : null));
                    }
                    if (editing)
                    {
                        result.SetSource(number, column, "formula/" + Framed([type, formula.Value, .. AttributeFields(formula)]));
                        if (kind == "shared")
                        {
                            var group = (string?)formula.Attribute("si") ?? "";
                            if (formula.Value.Length == 0) followers.Add((number, column, group));
                            else if (!masters.TryAdd(group, (number, column, NotificationDiff.Digest(formula.Value)))) repeated.Add(group);
                        }
                        result.Report(number, column, ChangeErrorCode.Formula);
                    }
                }
                string decoded;
                switch (type)
                {
                    case "inlineStr": decoded = cell.Element(Main + "is") is { } inline ? RichText(inline) : ""; break;
                    case "s":
                        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index >= opened.Strings.Count) throw new ChangeParseException(ChangeErrorCode.InvalidXml, number);
                        decoded = opened.Strings[index]; break;
                    case "b":
                        if (value is not ("0" or "1")) throw new ChangeParseException(ChangeErrorCode.InvalidXml, number);
                        decoded = value == "1" ? "TRUE" : "FALSE"; break;
                    case "str": decoded = DecodedString(value); break;
                    case "d":
                        decoded = value;
                        if (IsTypedDate(value)) result.DateCells.Add((number, column)); else result.Report(number, column, ChangeErrorCode.Date);
                        break;
                    case "n":
                        decoded = value;
                        if (value.Length == 0) break;
                        result.NumericCells.Add((number, column));
                        if (int.TryParse((string?)cell.Attribute("s") ?? "0", out var style) && opened.Formats.TryGetValue(style, out var clock)) result.FormattedDates[(number, column)] = clock;
                        break;
                    default:
                        decoded = formula is not null && !editing ? "" : value;
                        if (formula is null || editing) result.Report(number, column, ChangeErrorCode.CellType);
                        break;
                }
                // Keep the typed value as written, with the clock of a typed date.
                if (editing && (formula is not null || value.Length > 0 || result.Issue(number, column) is not null) && type is not ("s" or "inlineStr" or "str"))
                    result.AddSource(number, column, "/type/" + type + "/" + value);
                bytes += Encoding.UTF8.GetByteCount(decoded);
                if (bytes > ChangeNormalizer.MaximumTextBytes) throw new ChangeParseException(ChangeErrorCode.Limit);
                while (cells.Count <= column) cells.Add("");
                cells[column] = decoded;
            }
            while (result.Rows.Count < number - 1) result.Rows.Add([]);
            result.Rows.Add(cells);
        }
        foreach (var (start, end, fingerprint) in ranges)
        {
            // A range can reach below the last written row.
            while (result.Rows.Count < end.Row) result.Rows.Add([]);
            for (var row = start.Row; row <= end.Row; row++)
            {
                token.ThrowIfCancellationRequested();
                for (var column = start.Column; column <= end.Column; column++)
                {
                    if ((row, column) == start) continue;
                    if (fingerprint is not null) result.AddSource(row, column, $"/array/{fingerprint}/{start.Row - row}/{start.Column - column}/{end.Row - row}/{end.Column - column}");
                    if (result.Issue(row, column) is null) result.Report(row, column, ChangeErrorCode.Formula);
                }
            }
        }
        foreach (var (row, column, group) in followers)
            if (group.Length > 0 && !repeated.Contains(group) && masters.TryGetValue(group, out var master))
                result.AddSource(row, column, $"/master/{master.Fingerprint}/{master.Row - row}/{master.Column - column}");
            else result.SetSource(row, column, ChangeEditTable.UnresolvedFormula + result.Source(row, column));
        return result;
    }

    private static IEnumerable<((int Row, int Column) Start, (int Row, int Column) End)> Merges(XElement sheet) =>
        (sheet.Element(Main + "mergeCells")?.Elements(Main + "mergeCell") ?? []).Select(merge => Range((string?)merge.Attribute("ref")));
    private static ((int Row, int Column) Start, (int Row, int Column) End) Range(string? reference)
    {
        var ends = reference?.Split(':') ?? [];
        return ends.Length is 1 or 2 ? (Coordinate(ends[0]), Coordinate(ends[^1])) : throw new ChangeParseException(ChangeErrorCode.InvalidXml);
    }
    private static (int Row, int Column) Coordinate(string value)
    {
        var match = Regex.Match(value, @"^([A-Z]{1,3})([1-9][0-9]{0,6})\z");
        if (!match.Success) throw new ChangeParseException(ChangeErrorCode.InvalidXml);
        var column = match.Groups[1].Value.Aggregate(0, (sum, letter) => sum * 26 + letter - 'A' + 1);
        var row = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        return column > ChangeNormalizer.MaximumColumns || row > ChangeNormalizer.MaximumRows ? throw new ChangeParseException(ChangeErrorCode.Limit) : (row, column - 1);
    }

    /// <summary>Phonetic guides are not part of the shown text.</summary>
    private static string RichText(XElement node)
    {
        var value = string.Concat(node.Elements().Select(child => child.Name == Main + "t" ? DecodedString(child.Value)
            : child.Name == Main + "r" ? string.Concat(child.Elements(Main + "t").Select(text => DecodedString(text.Value))) : ""));
        return Encoding.UTF8.GetByteCount(value) > 4096 ? throw new ChangeParseException(ChangeErrorCode.Limit) : value;
    }
    private static string DecodedString(string source)
    {
        // One pass only, so that an escaped underscore protects text that looks like an escape.
        var text = Regex.Replace(source, "_x([0-9A-Fa-f]{4})_", match => ((char)ushort.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString());
        for (var i = 0; i < text.Length; i++)
            if (char.IsHighSurrogate(text[i]) ? i + 1 >= text.Length || !char.IsLowSurrogate(text[++i]) : char.IsLowSurrogate(text[i])) throw new ChangeParseException(ChangeErrorCode.InvalidXml);
        return text;
    }
    /// <summary>
    /// Checks the whole typed value with its clock and offset. The written calendar day is used as it is, because a time zone
    /// must never move a lesson to another day.
    /// </summary>
    private static bool IsTypedDate(string value)
    {
        var match = Regex.Match(value, @"\A([0-9]{4}-[0-9]{2}-[0-9]{2})(?:T([0-9]{2}):([0-9]{2}):([0-9]{2})(?:\.[0-9]{1,9})?(?:Z|[+-]([0-9]{2}):([0-9]{2}))?)?\z");
        if (!match.Success) return false;
        int Part(int group) => match.Groups[group].Success ? int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture) : 0;
        if (Part(2) > 23 || Part(3) > 59 || Part(4) > 59 || Part(5) > 14 || Part(6) > 59 || Part(5) == 14 && Part(6) != 0) return false;
        try { ChangeNormalizer.Date(match.Groups[1].Value, null); return true; } catch (ChangeParseException) { return false; }
    }
}
