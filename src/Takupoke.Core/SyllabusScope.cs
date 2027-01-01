namespace Takupoke.Core;

/// <summary>What the Learning page offers beside the links.</summary>
public enum LearningEntrance
{
    /// <summary>The links alone. Nothing says that there is no syllabus.</summary>
    LinksOnly,
    Syllabus,
    /// <summary>A syllabus is distributed, but the chosen classes do not tell whose.</summary>
    Classes
}

/// <summary>Whose syllabus is shown. The department chosen in the settings comes first; without one it follows from the classes
/// and the school year. The grade always comes from the class. Nothing decided here is written back to the settings.</summary>
public sealed record SyllabusScope
{
    /// <summary>Null while the classes are not enough to tell.</summary>
    public string? DepartmentId { get; }
    public int? Grade { get; }
    /// <summary>The class's grade in the list of the department. Null when the settings name a department of the other course,
    /// main or advanced, whose years are not the class's.</summary>
    public int? GradeInDepartment { get; }
    public int SchoolYear { get; }
    /// <summary>A department the class could belong to, for asking whether any syllabus is distributed yet.</summary>
    public string? SampleDepartmentId { get; }

    public bool IsComplete => DepartmentId is not null && Grade is not null;
    /// <summary>A first-year class such as <c>1_2</c> is chosen, and only an additional class can tell the department.</summary>
    public bool NeedsAdditionalClass => DepartmentId is null && Grade == 1;
    /// <summary>The settings name a department of the other course, so the class has no grade of its own in the list.</summary>
    public bool IsOtherCourse => IsComplete && GradeInDepartment is null;

    public SyllabusScope(string setting, IReadOnlyList<string> selectedClasses, int schoolYear)
    {
        var primary = selectedClasses.FirstOrDefault() ?? "";
        SchoolYear = schoolYear;
        DepartmentId = SyllabusLookup.Known(setting) ? setting
            : selectedClasses.Select(name => Department(name, schoolYear)).FirstOrDefault(id => id is not null);
        Grade = SyllabusLookup.Grade(primary);
        GradeInDepartment = DepartmentId is { } department ? SyllabusLookup.GradeInDepartment(primary, department) : null;
        SampleDepartmentId = DepartmentId ?? Candidates(Grade is null ? "1_1" : primary, schoolYear).Min(StringComparer.Ordinal);
    }

    public LearningEntrance Entrance(bool hasSyllabus, bool distributed) => IsComplete
        ? hasSyllabus ? LearningEntrance.Syllabus : LearningEntrance.LinksOnly
        : hasSyllabus || distributed ? LearningEntrance.Classes : LearningEntrance.LinksOnly;

    private static readonly string[] FirstYear = ["1_CN", "1_ES", "1_IT"];
    private static string[] Candidates(string className, int schoolYear) => SyllabusLookup.Grade(className) is { } grade
        ? SchoolNames.DepartmentIds(className, grade, schoolYear) : [];
    /// <summary>The single department of a class such as <c>1_CN</c>, <c>3_IT</c> or <c>AI_1</c>; null for <c>1_2</c>.</summary>
    private static string? Department(string className, int schoolYear)
    {
        var departments = Candidates(className, schoolYear);
        if (departments.Length <= 1) return departments.FirstOrDefault();
        var index = Array.IndexOf(FirstYear, className);
        return index < 0 ? null : departments[index];
    }
}
