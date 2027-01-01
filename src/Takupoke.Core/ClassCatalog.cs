namespace Takupoke.Core;

/// <summary>The classes that 「全」 names, defined per school year and never inferred from a workbook's other rows.</summary>
public static class ClassCatalog
{
    // Bump XlsxChangeReader.Version whenever a confirmed edition changes.
    public const int Version = 10;
    public sealed record Edition(int Version, IReadOnlyDictionary<string, IReadOnlyList<string>> ClassesByGrade);
    public sealed record Resolution(IReadOnlyList<string> Confirmed, ChangePendingScope? Pending = null, int? CatalogVersion = null);

    public static IReadOnlyDictionary<int, Edition> Editions { get; } = new Dictionary<int, Edition>
    {
        [2026] = new(Version, new Dictionary<string, IReadOnlyList<string>>
        {
            ["1"] = ["1_1", "1_2", "1_3", "1_CN", "1_ES", "1_IT"],
            ["2"] = ["2_CN", "2_ES", "2_IT"],
            ["3"] = ["3_CN", "3_ES", "3_IT"],
            ["4"] = ["4_CN", "4_ES", "4_IT"],
            ["5"] = ["5_CN", "5_ES", "5_IT"],
            ["AI"] = ["AI_1", "AI_2"]
        })
    };

    // The picker and printed tables keep their order even for years without a confirmed 「全」 definition.
    public static IReadOnlyList<string> Classes { get; } = Editions[2026].ClassesByGrade.Values.SelectMany(names => names).ToArray();
    public static IReadOnlyList<string> FirstYearDepartments { get; } = Editions[2026].ClassesByGrade["1"]
        .Where(name => !char.IsAsciiDigit(name[2])).ToArray();
    public static IReadOnlyList<string> Departments { get; } = FirstYearDepartments.Select(cls => cls[2..]).ToArray();
    public static IReadOnlyList<string> PrintedClasses { get; } = Classes.Except(FirstYearDepartments).ToArray();

    private static readonly HashSet<string> PrintedLabels = PrintedClasses.Select(name => name.Split('_')[1]).ToHashSet();
    public static bool IsPrintedLabel(string label) => PrintedLabels.Contains(label);

    public static Resolution AllTargets(IEnumerable<string> grades, int schoolYear, IReadOnlyDictionary<int, Edition> editions)
    {
        var edition = editions.GetValueOrDefault(schoolYear);
        var confirmed = new List<string>(); var pending = new List<string>();
        foreach (var grade in grades)
        {
            if (edition?.ClassesByGrade.GetValueOrDefault(grade) is { } classes) confirmed.AddRange(classes.Where(name => !confirmed.Contains(name)));
            else pending.Add(grade);
        }
        return new(confirmed, pending.Count == 0 ? null : new(schoolYear, pending,
            edition is null ? PendingScopeReason.UndefinedSchoolYear : PendingScopeReason.UndefinedGrade), edition?.Version);
    }
}
