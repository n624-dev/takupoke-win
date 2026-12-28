using System.Globalization;
using System.Text.RegularExpressions;

namespace Takupoke.Core;

public sealed record SyllabusSubject(string SubjectCode, string LinkParameter, string Name, string Category, string Requirement,
    IReadOnlyList<int> Grades, IReadOnlyList<string> Quarters, int LinkYear, IReadOnlyList<string> Teachers);
public sealed record SyllabusDepartment(string DepartmentId, int OpeningYear, IReadOnlyList<SyllabusSubject> Subjects);
/// <summary>Subjects of the public syllabus site per department and opening year. Teachers retain their published order.</summary>
public sealed record SyllabusData(int SchemaVersion, int SchoolId, IReadOnlyList<SyllabusDepartment> Departments)
{
    public const int MaximumBytes = 1024 * 1024;
    private static readonly string[] QuarterNames = ["1Q", "2Q", "3Q", "4Q"];
    public SyllabusData Validated()
    {
        static bool Year(int value) => value is >= 1990 and <= 2100;
        static bool Text(string? value, int maximum) => value is { Length: > 0 } && value.Trim() == value
            && new StringInfo(value).LengthInTextElements <= maximum && !value.Any(char.IsControl);
        static bool Ascending(IEnumerable<int> values) => values.Zip(values.Skip(1)).All(pair => pair.First < pair.Second);
        static bool Subject(SyllabusSubject? subject) => subject is { Grades.Count: > 0, Quarters: not null }
            && subject.SubjectCode is not null && Regex.IsMatch(subject.SubjectCode, @"\A[A-Za-z0-9_-]{1,32}\z") && subject.LinkParameter is "subject_code" or "subject_id"
            && Text(subject.Name, 200) && Text(subject.Category, 40) && Text(subject.Requirement, 40) && Year(subject.LinkYear)
            && subject.Teachers is { Count: <= 30 } && subject.Teachers.All(name => Text(name, 80))
            && subject.Teachers.Select(name => name.Normalize()).Distinct().Count() == subject.Teachers.Count
            && subject.Grades.All(grade => grade is >= 1 and <= 5) && Ascending(subject.Grades)
            && subject.Quarters.All(QuarterNames.Contains) && Ascending(subject.Quarters.Select(quarter => Array.IndexOf(QuarterNames, quarter)));
        if (SchemaVersion != 2 || SchoolId <= 0 || Departments is not { Count: <= 100 }
            || Departments.Any(department => department?.Subjects is null || department.DepartmentId is null
                || !Regex.IsMatch(department.DepartmentId, @"\A[0-9]{1,6}\z") || !Year(department.OpeningYear))
            || Departments.DistinctBy(department => (department.DepartmentId, department.OpeningYear)).Count() != Departments.Count
            || Departments.Sum(department => department.Subjects.Count) > 5000 || !Departments.SelectMany(department => department.Subjects).All(Subject))
            throw new InvalidDataException("シラバスの科目データの形式を確認できませんでした。");
        return this;
    }
}

public sealed record SyllabusCandidate(string Name, Uri Url)
{
    public string Label { get; init; } = Name;
}
/// <summary>Where 「シラバスを開く」 goes for one lesson.</summary>
public abstract record SyllabusDestination
{
    /// <summary>The subject was found.</summary>
    public sealed record Subject(Uri Url) : SyllabusDestination;
    /// <summary>The timetable names several elective subjects, so the user chooses.</summary>
    public sealed record Candidates(IReadOnlyList<SyllabusCandidate> Items) : SyllabusDestination;
    /// <summary>No subject matches, such as an activity or a year the data lacks.</summary>
    public sealed record SubjectList(Uri Url) : SyllabusDestination;
    /// <summary>The syllabus data was never downloaded.</summary>
    public sealed record NeedsData(Uri List) : SyllabusDestination;
    public sealed record NeedsDepartment : SyllabusDestination;
}

public static class SyllabusLookup
{
    private const string Pages = "https://syllabus.kosen-k.go.jp/Pages/";
    private const int DefaultSchool = 39;
    /// <summary>The departments of the syllabus site, by admission year.</summary>
    public static IReadOnlyList<(string Id, string Name)> Departments =>    [
        ("49", Tr("通信ネットワーク工学科（2026年度以降入学者）")), ("50", Tr("電子システム工学科（2026年度以降入学者）")), ("51", Tr("情報工学科（2026年度以降入学者）")),
        ("35", Tr("通信ネットワーク工学科（2019〜2025年度入学者）")), ("36", Tr("電子システム工学科（2019〜2025年度入学者）")), ("37", Tr("情報工学科（2019〜2025年度入学者）")),
        ("38", Tr("電子情報通信工学専攻（2024年度以降入学者）")), ("27", Tr("電子情報通信工学専攻（2023年度以前入学者）")),
        ("17", Tr("通信ネットワーク工学科（2018年度以前入学者）")), ("18", Tr("電子システム工学科（2018年度以前入学者）")), ("19", Tr("情報工学科（2018年度以前入学者）"))
    ];
    public static bool Known(string departmentId) => Departments.Any(department => department.Id == departmentId);
    public static string DepartmentName(string id) => Departments.FirstOrDefault(department => department.Id == id).Name ?? id;

    /// <summary>The grade of a timetable class such as <c>3_IT</c>, <c>1_2</c> or <c>AI_1</c>.</summary>
    public static int? Grade(string className) => Regex.Match(className, @"\A(?:([1-5])_.+|AI_([12]))\z") is { Success: true } match
        ? int.Parse(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value, CultureInfo.InvariantCulture) : null;

    public static SyllabusDestination Destination(string subject, string className, string departmentId, int schoolYear, SyllabusData? data)
    {
        if (!Known(departmentId)) return new SyllabusDestination.NeedsDepartment();
        var school = data?.SchoolId ?? DefaultSchool;
        var list = new Uri($"{Pages}PublicSubjects?school_id={school}&department_id={departmentId}&year={schoolYear}&lang=ja");
        if (data is null) return new SyllabusDestination.NeedsData(list);
        var subjects = data.Departments.FirstOrDefault(item => item.DepartmentId == departmentId && item.OpeningYear == schoolYear)?.Subjects;
        var name = MappingRules.Comparable(subject);
        if (subjects is null || name.Length == 0) return new SyllabusDestination.SubjectList(list);
        // The class's grade is preferred; a subject listed only for another grade still counts.
        var grade = Grade(className);
        var inGrade = subjects.Where(item => grade is null || item.Grades.Contains(grade.Value)).ToArray();
        SyllabusSubject[] Named(IEnumerable<SyllabusSubject> source, string key) => source.Where(item => MappingRules.Comparable(item.Name) == key).ToArray();
        SyllabusCandidate[] Open(IEnumerable<SyllabusSubject> found)
        {
            var items = found.DistinctBy(item => (item.LinkParameter, item.SubjectCode, item.LinkYear)).ToArray();
            var names = items.CountBy(item => item.Name).ToDictionary();
            string Grades(SyllabusSubject item) => string.Join(Tr("・"), item.Grades.Select(value => Trf($"{value}年")));
            var grades = items.CountBy(item => (item.Name, Grades(item))).ToDictionary();
            var years = items.CountBy(item => (item.Name, Grades(item), item.LinkYear)).ToDictionary();
            string Label(SyllabusSubject item)
            {
                if (names[item.Name] == 1) return item.Name;
                var grade = Grades(item);
                var parts = new List<string> { grade };
                if (grades[(item.Name, grade)] > 1) parts.Add(Trf($"{item.LinkYear}年度"));
                if (years[(item.Name, grade, item.LinkYear)] > 1) parts.Add(item.SubjectCode);
                return Trf($"{item.Name}（{string.Join(Tr("、"), parts)}）");
            }
            var labels = items.Select(Label).ToArray();
            var counts = labels.CountBy(label => label).ToDictionary();
            var used = new HashSet<string>(labels.Where(label => counts[label] == 1));
            var ordinals = new Dictionary<string, int>();
            for (var index = 0; index < items.Length; index++)
            {
                if (counts[labels[index]] == 1) continue;
                var label = labels[index];
                var ordinal = ordinals.GetValueOrDefault(label);
                // Keep the distinction visible even when a long name is truncated.
                do
                {
                    ordinal++;
                    labels[index] = Trf($"（{ordinal}）{label}");
                } while (!used.Add(labels[index]));
                ordinals[label] = ordinal;
            }
            var codes = items.CountBy(item => (item.Name, item.SubjectCode)).ToDictionary();
            string CandidateName(SyllabusSubject item)
            {
                if (names[item.Name] == 1) return item.Name;
                return codes[(item.Name, item.SubjectCode)] == 1
                    ? Trf($"{item.Name}（科目コード{item.SubjectCode}）")
                    : Trf($"{item.Name}（科目コード{item.SubjectCode}・{item.LinkYear}年度）");
            }
            return items.Select((item, index) => new SyllabusCandidate(CandidateName(item),
                new($"{Pages}PublicSyllabus?school_id={school}&department_id={departmentId}&{item.LinkParameter}={item.SubjectCode}&year={item.LinkYear}&lang=ja"))
                { Label = labels[index] }).ToArray();
        }
        SyllabusDestination? Answer(SyllabusCandidate[] found) => found.Length switch
        { 0 => null, 1 => new SyllabusDestination.Subject(found[0].Url), _ => new SyllabusDestination.Candidates(found) };
        if (Answer(Open(Named(inGrade, name) is { Length: > 0 } exact ? exact : Named(subjects, name))) is { } direct) return direct;
        // 「芸術」 lists every 「芸術（…）」; 「芸術（美術・書道）」 lists the named ones.
        var (elective, options) = ElectiveParts(name);
        var electives = inGrade.Length == 0 ? subjects : inGrade;
        return Answer(Open(options.Length > 0 ? options.SelectMany(option => Named(electives, $"{elective}({option})"))
            : electives.Where(item => ElectiveParts(MappingRules.Comparable(item.Name)) is { Options.Length: > 0 } parts && parts.Base == elective)))
            ?? new SyllabusDestination.SubjectList(list);
    }
    /// <summary>Splits a compatibility-normalized name such as <c>芸術(美術・書道)</c> into its subject and options.</summary>
    private static (string Base, string[] Options) ElectiveParts(string name)
    {
        var open = name.LastIndexOf('(');
        return !name.EndsWith(')') || open <= 0 ? (name, []) : (name[..open].Trim(),
            name[(open + 1)..^1].Split(['・', ',', '、', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }
    /// <summary>Only https pages of the syllabus site are opened.</summary>
    public static bool Allowed(string url) => Regex.IsMatch(url, @"\Ahttps://syllabus\.kosen-k\.go\.jp/Pages/(PublicSyllabus|PublicSubjects)(\?[^#]*)?\z");

    /// <summary>The distributed syllabus link. Its address always comes from the downloaded links; only this ID is known here.</summary>
    public const string LinkId = "legacy-280";
    /// <summary>The address to open for a link. The syllabus link gets the chosen department and the calendar year; any other link stays as delivered.</summary>
    public static string LinkAddress(LinkItem item, string departmentId, int year)
    {
        if (item.Id != LinkId || !Known(departmentId) || year is < 1900 or > 9999
            || Regex.Match(item.Href, @"\A(https://l\.n624\.jp/[^?#]+)(?:\?([^#]*))?\z") is not { Success: true } match) return item.Href;
        static bool Kept(string pair) => pair.Length > 0 && Uri.UnescapeDataString(pair.Split('=', 2)[0]) is not ("department_id" or "year");
        return match.Groups[1].Value + "?" + string.Join('&', match.Groups[2].Value.Split('&').Where(Kept)
            .Append("department_id=" + departmentId).Append("year=" + year.ToString(CultureInfo.InvariantCulture)));
    }
}
