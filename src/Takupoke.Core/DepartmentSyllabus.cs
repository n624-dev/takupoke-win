using System.Globalization;
using System.Text.Json;

namespace Takupoke.Core;

/// <summary>The fields of a subject that the app shows, by their names in the data.</summary>
public enum SyllabusField
{
    SubjectCode, Name, Category, Requirement, Grades, Teachers, CreditType, Credits, Term, WeeklyHours, ClassFormat,
    Overview, Method, Notes, Textbook, Goals, Plan, Evaluation, Rubric
}

public sealed record SyllabusPlanRow(string Term, string Quarter, string Week, string Content, string Goal);
public sealed record SyllabusPlanQuarter(string Name, IReadOnlyList<SyllabusPlanRow> Rows);
public sealed record SyllabusPlanTerm(string Name, IReadOnlyList<SyllabusPlanQuarter> Quarters);

public sealed record SyllabusTableRow(string Name, IReadOnlyList<string> Values);
public sealed record SyllabusTableCell(string Column, string Value);
/// <summary>A table as written: column names may repeat or be blank, and are never merged.</summary>
public sealed record SyllabusTable(IReadOnlyList<string> Columns, IReadOnlyList<SyllabusTableRow> Rows)
{
    /// <summary>The values of one row that are not blank, each with the name of its column, which can be empty.</summary>
    public IReadOnlyList<SyllabusTableCell> Cells(SyllabusTableRow row) => row.Values
        .Select((value, index) => new SyllabusTableCell(index < Columns.Count ? Columns[index].Trim() : "", value.Trim()))
        .Where(cell => cell.Value.Length > 0).ToArray();
    /// <summary>The rows with at least one value.</summary>
    public IReadOnlyList<SyllabusTableRow> FilledRows() => Rows.Where(row => row.Values.Any(value => !string.IsNullOrWhiteSpace(value))).ToArray();
}

/// <summary>One subject of <see cref="DepartmentSyllabus"/>.</summary>
/// <param name="Teachers">In the order of the public list.</param>
/// <param name="AlteredFields">The names of the fields whose text differs from the public site. Data without the list has none.</param>
public sealed record DepartmentSyllabusSubject(string SubjectCode, string LinkParameter, int LinkYear, string Name, string Category, string Requirement,
    IReadOnlyList<int> Grades, IReadOnlyList<string> Teachers, string CreditType, string Term, string WeeklyHours, string ClassFormat,
    string Overview, string Method, string Notes, string Textbook, string Goals, IReadOnlyList<SyllabusPlanRow> Plan,
    SyllabusTable Evaluation, SyllabusTable Rubric, double? Credits = null, IReadOnlyList<string>? AlteredFields = null) : ISyllabusSubject
{
    /// <summary>Whether any of these fields differs from the public site.</summary>
    public bool IsAltered(params SyllabusField[] fields) => AlteredFields is { } altered
        && fields.Any(field => altered.Contains(JsonNamingPolicy.CamelCase.ConvertName(field.ToString())));

    /// <summary>The plan by term, and by quarter in each term, in page order.</summary>
    public IReadOnlyList<SyllabusPlanTerm> PlanTerms() => Plan.GroupBy(row => row.Term.Trim()).Select(term =>
    {
        var quarters = new List<(string Name, List<SyllabusPlanRow> Rows)>();
        foreach (var row in term)
        {
            var quarter = row.Quarter.Trim();
            if (quarters.Count == 0 || quarters[^1].Name != quarter) quarters.Add((quarter, []));
            quarters[^1].Rows.Add(row);
        }
        return new SyllabusPlanTerm(term.Key, quarters.Select(quarter => new SyllabusPlanQuarter(quarter.Name, quarter.Rows)).ToArray());
    }).ToArray();

    // An item without text is not offered, unless the public site has some that was left out.
    public bool HasPlan() => Plan.Count > 0 || IsAltered(SyllabusField.Plan);
    public bool HasEvaluation() => Evaluation.FilledRows().Count > 0 || Rubric.FilledRows().Count > 0 || !string.IsNullOrWhiteSpace(Goals)
        || IsAltered(SyllabusField.Evaluation, SyllabusField.Rubric, SyllabusField.Goals);
    public bool HasMethodOrNotes() => !string.IsNullOrWhiteSpace(Method) || !string.IsNullOrWhiteSpace(Notes)
        || IsAltered(SyllabusField.Method, SyllabusField.Notes);
}

/// <summary>The public syllabus of one department as written there, for reading inside the app. Nothing in it is calculated or guessed;
/// a missing value is empty. Fields this version does not know are ignored. <see cref="SyllabusData"/> is the other, shorter list
/// that completes the names of the timetable.</summary>
public sealed record DepartmentSyllabus(int SchemaVersion, int SchoolId, string DepartmentId, int OpeningYear,
    IReadOnlyList<DepartmentSyllabusSubject> Subjects)
{
    public const int MaximumBytes = 4 * 1024 * 1024;
    public DepartmentSyllabus Validated()
    {
        static bool Subject(DepartmentSyllabusSubject? subject) => subject is { Teachers.Count: <= 30 } && SyllabusData.Listed(subject)
            && subject.Teachers.All(name => SyllabusData.Text(name, 80))
            && (subject.Credits is not { } credits || double.IsFinite(credits) && credits >= 0);
        if (SchemaVersion != 3 || SchoolId <= 0 || !SyllabusData.Department(DepartmentId) || !SyllabusData.Year(OpeningYear)
            || Subjects is not { Count: <= 2000 } || !Subjects.All(Subject)) throw SyllabusData.Invalid();
        return this;
    }
}
public sealed record SavedDepartmentSyllabus(string Revision, DateTimeOffset FetchedAt, DepartmentSyllabus Data);

/// <summary>One subject to show, with what its page on the public site needs. Two are the same when they come from the same position
/// of the same revision, so a page does not compare the whole text.</summary>
public sealed record SyllabusEntry(string Id, DepartmentSyllabusSubject Subject, int SchoolId, string DepartmentId, int OpeningYear) : ISyllabusSubject
{
    string ISyllabusSubject.SubjectCode => Subject.SubjectCode;
    string ISyllabusSubject.LinkParameter => Subject.LinkParameter;
    string ISyllabusSubject.Name => Subject.Name;
    IReadOnlyList<int> ISyllabusSubject.Grades => Subject.Grades;
    int ISyllabusSubject.LinkYear => Subject.LinkYear;

    public bool Equals(SyllabusEntry? other) => other?.Id == Id;
    public override int GetHashCode() => Id.GetHashCode();

    /// <summary>The page to open with 「高専Webシラバスで開く」.</summary>
    public Uri Url => SyllabusLookup.SubjectPage(SchoolId, DepartmentId, Subject);
    public string GradesText => string.Join(Tr("・"), Subject.Grades.Select(grade => SyllabusLookup.GradeName(grade, DepartmentId)));
    public string TeachersText => string.Join(Tr("、"), Subject.Teachers);
    /// <summary>Empty when the site gives no number.</summary>
    public string CreditsText => Subject.Credits is { } credits ? Trf($"{credits.ToString("0.###", CultureInfo.InvariantCulture)}単位") : "";
}

/// <summary>The subjects of one category, in the order of the public list.</summary>
public sealed record SyllabusGroup(string Category, IReadOnlyList<SyllabusEntry> Entries);

/// <summary>The saved syllabus of one department, ready to be shown.</summary>
public sealed class SyllabusLibrary
{
    private readonly Lazy<string[][]> _names;
    public SavedDepartmentSyllabus Saved { get; }
    public string Id { get; }
    public IReadOnlyList<SyllabusEntry> Entries { get; }
    /// <summary>The grades that have subjects, in order.</summary>
    public IReadOnlyList<int> Grades { get; }

    public SyllabusLibrary(SavedDepartmentSyllabus saved)
    {
        Saved = saved;
        var data = saved.Data;
        Id = data.DepartmentId + "/" + saved.Revision;
        Entries = data.Subjects.Select((subject, position) =>
            new SyllabusEntry($"{Id}/{position}", subject, data.SchoolId, data.DepartmentId, data.OpeningYear)).ToArray();
        Grades = data.Subjects.SelectMany(subject => subject.Grades).Distinct().Order().ToArray();
        _names = new(() => Entries.Select(entry => LinkSearch.Prepare(entry.Subject.Name)).ToArray());
    }

    /// <summary>The data of another department or school year is not used.</summary>
    public bool Belongs(string? departmentId, int schoolYear) => Saved.Data.DepartmentId == departmentId && Saved.Data.OpeningYear == schoolYear;

    /// <summary>The subjects of one grade by category, both in the order of the public list.</summary>
    public IReadOnlyList<SyllabusGroup> Groups(int grade) => Entries.Where(entry => entry.Subject.Grades.Contains(grade))
        .GroupBy(entry => entry.Subject.Category.Trim()).Select(group => new SyllabusGroup(group.Key, group.ToArray())).ToArray();

    /// <summary>The grade to show: the user's choice, else the class's grade. Null leaves the choice to the user when the department
    /// does not have the class's grade, even if it has only one.</summary>
    public int? ShownGrade(int? chosen, int? own) => chosen is { } first && Grades.Contains(first) ? first
        : own is { } second && Grades.Contains(second) ? second : null;

    /// <summary>Whether there is a grade to choose: nothing is when the class's grade is the only one.</summary>
    public bool OffersGrades(int? own) => Grades.Count > 1 || Grades.Count == 1 && Grades[0] != own;

    /// <summary>Finds subjects of every grade by their names alone. The closest names come first; the public order decides the rest.</summary>
    public IReadOnlyList<SyllabusEntry> Search(string query)
    {
        var normalized = LinkSearch.Normalize(query);
        if (normalized.Length == 0) return [];
        return Entries.Zip(_names.Value, (entry, names) => (Entry: entry, Score: LinkSearch.Score(names, normalized)))
            .Where(item => item.Score >= 0).OrderByDescending(item => item.Score).Select(item => item.Entry).ToArray();
    }
}
