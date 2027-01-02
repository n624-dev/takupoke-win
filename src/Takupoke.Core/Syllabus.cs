using System.Globalization;
using System.Text.RegularExpressions;

namespace Takupoke.Core;

/// <summary>What finding a lesson's subject and its page on the public site needs.</summary>
internal interface ISyllabusSubject
{
    string SubjectCode { get; }
    string LinkParameter { get; }
    string Name { get; }
    IReadOnlyList<int> Grades { get; }
    int LinkYear { get; }
}
public sealed record SyllabusSubject(string SubjectCode, string LinkParameter, string Name, string Category, string Requirement,
    IReadOnlyList<int> Grades, IReadOnlyList<string> Quarters, int LinkYear, IReadOnlyList<string> Teachers) : ISyllabusSubject;
public sealed record SyllabusDepartment(string DepartmentId, int OpeningYear, IReadOnlyList<SyllabusSubject> Subjects);
/// <summary>Subjects of the public syllabus site per department and opening year. Teachers retain their published order.</summary>
public sealed record SyllabusData(int SchemaVersion, int SchoolId, IReadOnlyList<SyllabusDepartment> Departments)
{
    public const int MaximumBytes = 1024 * 1024;
    private static readonly string[] QuarterNames = ["1Q", "2Q", "3Q", "4Q"];
    internal static bool Year(int value) => value is >= 1990 and <= 2100;
    internal static bool Text(string? value, int maximum) => value is { Length: > 0 } && value.Trim() == value
        && new StringInfo(value).LengthInTextElements <= maximum && !value.Any(char.IsControl);
    internal static bool Department(string? id) => id is not null && Regex.IsMatch(id, @"\A[0-9]{1,6}\z");
    private static bool Ascending(IEnumerable<int> values) => values.Zip(values.Skip(1)).All(pair => pair.First < pair.Second);
    /// <summary>The rules shared by every version of the distributed subjects.</summary>
    internal static bool Listed(ISyllabusSubject subject) => subject.SubjectCode is not null && Regex.IsMatch(subject.SubjectCode, @"\A[A-Za-z0-9_-]{1,32}\z")
        && subject.LinkParameter is "subject_code" or "subject_id" && Text(subject.Name, 200) && Year(subject.LinkYear)
        && subject.Grades is { Count: > 0 } && subject.Grades.All(grade => grade is >= 1 and <= 5) && Ascending(subject.Grades);
    internal static InvalidDataException Invalid() => new("シラバスの科目データの形式を確認できませんでした。");
    public SyllabusData Validated()
    {
        static bool Subject(SyllabusSubject? subject) => subject is { Quarters: not null } && Listed(subject)
            && Text(subject.Category, 40) && Text(subject.Requirement, 40)
            && subject.Teachers is { Count: <= 30 } && subject.Teachers.All(name => Text(name, 80))
            && subject.Teachers.Select(name => name.Normalize()).Distinct().Count() == subject.Teachers.Count
            && subject.Quarters.All(QuarterNames.Contains) && Ascending(subject.Quarters.Select(quarter => Array.IndexOf(QuarterNames, quarter)));
        if (SchemaVersion != 2 || SchoolId <= 0 || Departments is not { Count: <= 100 }
            || Departments.Any(department => department?.Subjects is null || !Department(department.DepartmentId) || !Year(department.OpeningYear))
            || Departments.DistinctBy(department => (department.DepartmentId, department.OpeningYear)).Count() != Departments.Count
            || Departments.Sum(department => department.Subjects.Count) > 5000 || !Departments.SelectMany(department => department.Subjects).All(Subject))
            throw Invalid();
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

public sealed record LessonSyllabusCandidate(string Name, string Label, SyllabusEntry Entry);
/// <summary>Where a lesson leads when the syllabus of its department is on the device.</summary>
public abstract record LessonSyllabus
{
    /// <summary>The subject was found; show its page in the app.</summary>
    public sealed record Subject(SyllabusEntry Entry) : LessonSyllabus;
    /// <summary>The timetable names several elective subjects, so the user chooses.</summary>
    public sealed record Candidates(IReadOnlyList<LessonSyllabusCandidate> Items) : LessonSyllabus;
    /// <summary>No subject matches, such as an activity: open the subject list of the public site.</summary>
    public sealed record SubjectList(Uri Url) : LessonSyllabus;
}

public static class SyllabusLookup
{
    private const string Pages = "https://syllabus.kosen-k.go.jp/Pages/";
    private const int DefaultSchool = 39;
    /// <summary>The departments of the syllabus site, by admission year.</summary>
    public static IReadOnlyList<(string Id, string Name)> Departments =>
    [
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

    /// <summary>The departments of the advanced course. Its years 1 and 2 are not those of the main course.</summary>
    private static bool Advanced(string departmentId) => departmentId is "38" or "27";
    /// <summary>The class's grade in the list of a department; null when the department belongs to the other course, main or advanced.</summary>
    public static int? GradeInDepartment(string className, string departmentId) =>
        className.StartsWith("AI_", StringComparison.Ordinal) == Advanced(departmentId) ? Grade(className) : null;
    /// <summary>A grade as the public site writes it: the advanced course counts its own years.</summary>
    public static string GradeName(int grade, string departmentId) => (departmentId, grade) switch
    {
        ("38", 1) => Tr("専1"),
        ("38", 2) => Tr("専2"),
        _ => Trf($"{grade}年")
    };

    private static Uri SubjectList(int school, string departmentId, int year) =>
        new($"{Pages}PublicSubjects?school_id={school}&department_id={departmentId}&year={year}&lang=ja");
    internal static Uri SubjectPage(int school, string departmentId, ISyllabusSubject subject) =>
        new($"{Pages}PublicSyllabus?school_id={school}&department_id={departmentId}&{subject.LinkParameter}={subject.SubjectCode}&year={subject.LinkYear}&lang=ja");

    public static SyllabusDestination Destination(string subject, string className, string departmentId, int schoolYear, SyllabusData? data)
    {
        if (!Known(departmentId)) return new SyllabusDestination.NeedsDepartment();
        var school = data?.SchoolId ?? DefaultSchool;
        var list = SubjectList(school, departmentId, schoolYear);
        if (data is null) return new SyllabusDestination.NeedsData(list);
        var subjects = data.Departments.FirstOrDefault(item => item.DepartmentId == departmentId && item.OpeningYear == schoolYear)?.Subjects ?? [];
        var found = Find(subject, className, departmentId, subjects)
            .Select(item => new SyllabusCandidate(item.Name, SubjectPage(school, departmentId, item.Subject)) { Label = item.Label }).ToArray();
        return found.Length switch
        {
            0 => new SyllabusDestination.SubjectList(list),
            1 => new SyllabusDestination.Subject(found[0].Url),
            _ => new SyllabusDestination.Candidates(found)
        };
    }
    /// <summary>The same search in the syllabus shown inside the app.</summary>
    public static LessonSyllabus Destination(string subject, string className, SyllabusLibrary library)
    {
        var data = library.Saved.Data;
        var found = Find(subject, className, data.DepartmentId, library.Entries)
            .Select(item => new LessonSyllabusCandidate(item.Name, item.Label, item.Subject)).ToArray();
        return found.Length switch
        {
            0 => new LessonSyllabus.SubjectList(SubjectList(data.SchoolId, data.DepartmentId, data.OpeningYear)),
            1 => new LessonSyllabus.Subject(found[0].Entry),
            _ => new LessonSyllabus.Candidates(found)
        };
    }

    private static IReadOnlyList<(T Subject, string Name, string Label)> Find<T>(string subject, string className, string departmentId,
        IReadOnlyList<T> subjects) where T : ISyllabusSubject
    {
        var name = MappingRules.Comparable(subject);
        if (name.Length == 0) return [];
        // The class's grade is preferred; a subject listed only for another grade still counts.
        var grade = GradeInDepartment(className, departmentId);
        var inGrade = subjects.Where(item => grade is null || item.Grades.Contains(grade.Value)).ToArray();
        T[] Named(IEnumerable<T> source, string key) => source.Where(item => MappingRules.Comparable(item.Name) == key).ToArray();
        var direct = Distinguish(Named(inGrade, name) is { Length: > 0 } exact ? exact : Named(subjects, name), departmentId);
        if (direct.Count > 0) return direct;
        // 「芸術」 lists every 「芸術（…）」; 「芸術（美術・書道）」 lists the named ones.
        var (elective, options) = ElectiveParts(name);
        var electives = inGrade.Length == 0 ? subjects : inGrade;
        return Distinguish(options.Length > 0 ? options.SelectMany(option => Named(electives, $"{elective}({option})"))
            : electives.Where(item => ElectiveParts(MappingRules.Comparable(item.Name)) is { Options.Length: > 0 } parts && parts.Base == elective), departmentId);
    }
    /// <summary>Each page once, with texts that tell subjects of the same name apart.</summary>
    private static IReadOnlyList<(T Subject, string Name, string Label)> Distinguish<T>(IEnumerable<T> found, string departmentId) where T : ISyllabusSubject
    {
        var items = found.DistinctBy(item => (item.LinkParameter, item.SubjectCode, item.LinkYear)).ToArray();
        var names = items.CountBy(item => item.Name).ToDictionary();
        string Grades(T item) => string.Join(Tr("・"), item.Grades.Select(value => GradeName(value, departmentId)));
        var grades = items.CountBy(item => (item.Name, Grades(item))).ToDictionary();
        var years = items.CountBy(item => (item.Name, Grades(item), item.LinkYear)).ToDictionary();
        string Label(T item)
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
        string CandidateName(T item)
        {
            if (names[item.Name] == 1) return item.Name;
            return codes[(item.Name, item.SubjectCode)] == 1
                ? Trf($"{item.Name}（科目コード{item.SubjectCode}）")
                : Trf($"{item.Name}（科目コード{item.SubjectCode}・{item.LinkYear}年度）");
        }
        return items.Select((item, index) => (item, CandidateName(item), labels[index])).ToArray();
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
