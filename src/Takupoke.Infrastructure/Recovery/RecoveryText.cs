using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Takupoke.Core;
using Takupoke.Infrastructure.Parsing;

namespace Takupoke.Infrastructure.Recovery;

internal static partial class RecoveryText
{
    private static readonly string[][] Labels =
    [
        ["科目", "科目名", "授業", "授業名", "授業科目"],
        ["教員", "教員名", "教師", "教師名", "担当", "担当者", "担当教員"],
        ["教室", "教室名", "授業教室", "場所", "会場"]
    ];
    public static readonly RecoveryRole[] Roles = [RecoveryRole.Subject, RecoveryRole.Teacher, RecoveryRole.Room];
    public static readonly string[] SpecialClasses =
        ["1_1", "1_2", "1_3", .. Enumerable.Range(2, 4).SelectMany(year => new[] { "CN", "ES", "IT" }.Select(name => year + "_" + name)), "AI_1", "AI_2"];
    public static readonly string[] KnownClasses = [.. SpecialClasses, "1_CN", "1_ES", "1_IT"];
    public static IReadOnlyList<string> LabelsOf(RecoveryRole role) => Labels[(int)role];
    public static string Key(string text) => PdfGrid.Key(text);
    public static string Joined(IEnumerable<PdfGlyph> glyphs) => string.Concat(glyphs.Select(g => g.Text));
    public static int Bytes(string text) => Encoding.UTF8.GetByteCount(text);
    public static bool Single(string text) => text.Length > 0 && StringInfo.GetNextTextElementLength(text) == text.Length;
    public static string[] Parts(string text) => text.Replace('･', '・').Split('・');
    public static bool HasLabelPrefix(string text) => Parts(Regex.Replace(text, @"\s", ""))
        .Any(part => Labels.SelectMany(l => l).Any(label => part.StartsWith(label + ":", StringComparison.Ordinal) || part.StartsWith(label + "：", StringComparison.Ordinal)));

    /// <summary>Text elements [First, End) of the row that print a school year.</summary>
    public sealed record YearMarker(int Year, int First, int End);
    [GeneratedRegex(@"(?<!\p{N})(?:令和[^年]*?|\p{N}+)年度")] private static partial Regex YearPattern();
    public static IReadOnlyList<YearMarker> YearMarkers(string header)
    {
        // Numeric characters keep their printed form until the marker is found: normalizing first could turn
        // an unsupported Roman numeral into letters and hide the marker.
        var normalized = new StringBuilder(); var origins = new List<int>();
        var elements = StringInfo.GetTextElementEnumerator(header);
        for (var element = 0; elements.MoveNext(); element++)
            foreach (var rune in elements.GetTextElement().EnumerateRunes())
            {
                var value = Rune.GetUnicodeCategory(rune) switch
                {
                    UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber =>
                        rune.IsBmp ? rune.ToString() : Rune.IsDigit(rune) ? ((int)Rune.GetNumericValue(rune)).ToString(CultureInfo.InvariantCulture) : "Ⅿ",
                    _ => rune.ToString().Normalize(NormalizationForm.FormKC)
                };
                foreach (var c in value.Where(c => !char.IsWhiteSpace(c))) { normalized.Append(c); origins.Add(element); }
            }
        var markers = new List<YearMarker>();
        foreach (Match match in YearPattern().Matches(normalized.ToString()))
        {
            var era = match.Value.StartsWith("令和", StringComparison.Ordinal);
            var digits = match.Value[(era ? 2 : 0)..^2].Normalize(NormalizationForm.FormKC);
            if ((era ? digits.Length is not (1 or 2) : digits.Length != 4) || digits.Any(c => !char.IsAsciiDigit(c))) throw new RecoveryException(RecoveryCode.Unsupported, "P03");
            var value = int.Parse(digits, CultureInfo.InvariantCulture); var year = era ? 2018 + value : value;
            if (era && value < 1 || year is < 1900 or > 9998) throw new RecoveryException(RecoveryCode.Unsupported, "P03");
            markers.Add(new(year, origins[match.Index], origins[match.Index + match.Length - 1] + 1));
        }
        return markers;
    }
    public static DateOnly? ExamDate(string text, int schoolYear) => PdfScheduleParser.Date(text, schoolYear, false);
    /// <summary>A return heading: a slash date, one or two digits each.</summary>
    public static DateOnly? ReturnDate(string text, int schoolYear) => PdfScheduleParser.Date(text, schoolYear, true);
    public static string WeekdayName(DateOnly date) => "月火水木金土日"[date.SchoolWeekday() - 1].ToString();
}
