using Takupoke.Core;
using Xunit;

namespace Takupoke.Core.Tests;

/// <summary>Every subject and teacher is fictional.</summary>
public sealed class DepartmentSyllabusTests
{
    private static readonly SyllabusTable Empty = new([], []);
    private static DepartmentSyllabusSubject Subject(string name, int[] grades, string code = "F1", string category = "架空区分") =>
        new(code, "subject_code", 2032, name, category, "架空条件", grades, ["架空教員A"], "架空単位", "通年", "2", "架空形態",
            "", "", "", "", "", [], Empty, Empty);
    private static SyllabusLibrary Library(string department, params DepartmentSyllabusSubject[] subjects) =>
        new(new(new('A', 43), DateTimeOffset.UnixEpoch, new DepartmentSyllabus(3, 1, department, 2032, subjects).Validated()));

    [Theory]
    [InlineData("1_CN", 2025, "35", 1)]
    [InlineData("1_ES", 2026, "50", 1)]
    [InlineData("1_IT", 2026, "51", 1)]
    [InlineData("2_IT", 2026, "37", 2)]
    [InlineData("2_IT", 2027, "51", 2)]
    [InlineData("3_CN", 2026, "35", 3)]
    [InlineData("5_ES", 2029, "36", 5)]
    [InlineData("5_ES", 2030, "50", 5)]
    [InlineData("5_IT", 2022, "19", 5)]
    [InlineData("AI_1", 2024, "38", 1)]
    [InlineData("AI_2", 2024, "27", 2)]
    [InlineData("AI_2", 2025, "38", 2)]
    public void TheClassAndSchoolYearTellTheDepartmentAndGrade(string className, int year, string department, int grade)
    {
        var scope = new SyllabusScope("", [className], year);
        Assert.Equal(((string?)department, (int?)grade, (int?)grade, (string?)department), (scope.DepartmentId, scope.Grade, scope.GradeInDepartment, scope.SampleDepartmentId));
        Assert.True(scope.IsComplete); Assert.False(scope.IsOtherCourse); Assert.False(scope.NeedsAdditionalClass);
    }

    [Fact]
    public void TheFirstYearNeedsTheAdditionalClassOrTheSetting()
    {
        var alone = new SyllabusScope("", ["1_2"], 2026);
        Assert.Null(alone.DepartmentId); Assert.Equal(1, alone.Grade); Assert.True(alone.NeedsAdditionalClass); Assert.Equal("49", alone.SampleDepartmentId);
        foreach (var classes in new string[][] { ["1_2", "1_ES"], ["1_ES", "1_2"] })
        {
            var scope = new SyllabusScope("", classes, 2026);
            Assert.Equal("50", scope.DepartmentId); Assert.True(scope.IsComplete); Assert.False(scope.NeedsAdditionalClass);
        }
        Assert.True(new SyllabusScope("51", ["1_2"], 2026) is { DepartmentId: "51", IsComplete: true, NeedsAdditionalClass: false });
    }

    [Fact]
    public void TheSettingComesFirstAndNeverDecidesTheGrade()
    {
        Assert.True(new SyllabusScope("36", ["3_IT"], 2026) is { DepartmentId: "36", Grade: 3, GradeInDepartment: 3 });
        Assert.True(new SyllabusScope("38", ["1_IT"], 2026) is { DepartmentId: "38", Grade: 1, GradeInDepartment: null, IsOtherCourse: true });
        Assert.True(new SyllabusScope("37", ["AI_1"], 2026) is { DepartmentId: "37", GradeInDepartment: null, IsOtherCourse: true });
        Assert.Equal("37", new SyllabusScope("fictional", ["3_IT"], 2026).DepartmentId);
        Assert.True(new SyllabusScope("37", [], 2026) is { DepartmentId: "37", Grade: null, IsComplete: false, IsOtherCourse: false });
        Assert.True(new SyllabusScope("", [], 2026) is { DepartmentId: null, Grade: null, NeedsAdditionalClass: false, SampleDepartmentId: "49" });
    }

    [Theory]
    [InlineData("3_IT", true, false, LearningEntrance.Syllabus)]
    [InlineData("3_IT", false, true, LearningEntrance.LinksOnly)]
    [InlineData("1_2", false, true, LearningEntrance.Classes)]
    [InlineData("1_2", false, false, LearningEntrance.LinksOnly)]
    public void NothingIsOfferedWithoutASyllabus(string className, bool has, bool distributed, LearningEntrance expected) =>
        Assert.Equal(expected, new SyllabusScope("", [className], 2026).Entrance(has, distributed));

    [Fact]
    public void TheShownGradeIsTheClassesUnlessTheUserSwitches()
    {
        var two = Library("51", Subject("架空科目A", [1]), Subject("架空科目B", [2, 3]));
        Assert.Equal([1, 2, 3], two.Grades);
        Assert.Equal(2, two.ShownGrade(null, 2)); Assert.Equal(3, two.ShownGrade(3, 2)); Assert.Equal(2, two.ShownGrade(5, 2)); Assert.True(two.OffersGrades(2));
        // A department without the class's grade leaves the choice to the user, even when it has a single grade.
        var one = Library("51", Subject("架空科目A", [1]));
        Assert.Null(one.ShownGrade(null, 3)); Assert.True(one.OffersGrades(3)); Assert.Null(one.ShownGrade(null, null)); Assert.True(one.OffersGrades(null));
        Assert.Equal(1, one.ShownGrade(null, 1)); Assert.False(one.OffersGrades(1)); Assert.False(Library("51").OffersGrades(1));
    }

    [Fact]
    public void TheAdvancedCourseCountsItsOwnYears()
    {
        Assert.Equal(["専1", "専2", "1年"], new[] { SyllabusLookup.GradeName(1, "38"), SyllabusLookup.GradeName(2, "38"), SyllabusLookup.GradeName(1, "51") });
        using (Localization.Use(AppLanguage.English)) Assert.Equal(["Adv. 1st", "Adv. 2nd", "Year 3"], new[] { SyllabusLookup.GradeName(1, "38"), SyllabusLookup.GradeName(2, "38"), SyllabusLookup.GradeName(3, "37") });
        Assert.Equal(2, SyllabusLookup.GradeInDepartment("AI_2", "38")); Assert.Null(SyllabusLookup.GradeInDepartment("2_IT", "38"));
        Assert.Equal(2, SyllabusLookup.GradeInDepartment("2_IT", "51")); Assert.Null(SyllabusLookup.GradeInDepartment("AI_2", "51"));
        Assert.Equal("専1・専2", Library("38", Subject("架空科目A", [1, 2])).Entries[0].GradesText);
    }

    [Fact]
    public void AClassOfTheOtherCourseIsNotComparedByItsNumber()
    {
        SyllabusSubject Old(string code, int grade) => new(code, "subject_code", "架空科目A", "架空区分", "架空条件", [grade], [], 2032, []);
        var old = new SyllabusData(2, 1, [new("38", 2032, [Old("F1", 1), Old("F2", 2)])]).Validated();
        var choices = Assert.IsType<SyllabusDestination.Candidates>(SyllabusLookup.Destination("架空科目A", "1_IT", "38", 2032, old));
        Assert.Equal(["架空科目A（専1）", "架空科目A（専2）"], choices.Items.Select(item => item.Label));
        Assert.Contains("subject_code=F1&", Assert.IsType<SyllabusDestination.Subject>(SyllabusLookup.Destination("架空科目A", "AI_1", "38", 2032, old)).Url.Query);

        var library = Library("38", Subject("架空科目A", [1]), Subject("架空科目A", [2], "F2"));
        var found = Assert.IsType<LessonSyllabus.Candidates>(SyllabusLookup.Destination("架空科目A", "1_IT", library));
        Assert.Equal(["架空科目A（科目コードF1）", "架空科目A（科目コードF2）"], found.Items.Select(item => item.Name));
        Assert.Equal(["架空科目A（専1）", "架空科目A（専2）"], found.Items.Select(item => item.Label));
        Assert.Same(library.Entries[1], Assert.IsType<LessonSyllabus.Subject>(SyllabusLookup.Destination("架空科目A", "AI_2", library)).Entry);
    }

    [Fact]
    public void ALessonLeadsToItsSubjectItsElectivesOrTheList()
    {
        var library = Library("51", Subject("架空選択（甲）", [1]), Subject("架空選択（乙）", [1], "F2"), Subject("架空科目B", [2], "F3"));
        Assert.Equal(2, Assert.IsType<LessonSyllabus.Candidates>(SyllabusLookup.Destination("架空選択", "1_2", library)).Items.Count);
        Assert.Same(library.Entries[1], Assert.IsType<LessonSyllabus.Subject>(SyllabusLookup.Destination("架空選択(乙)", "1_2", library)).Entry);
        // A subject listed only for another grade still counts.
        var other = Assert.IsType<LessonSyllabus.Subject>(SyllabusLookup.Destination("架空科目B", "1_2", library)).Entry;
        Assert.Same(library.Entries[2], other); Assert.True(SyllabusLookup.Allowed(other.Url.OriginalString));
        Assert.Contains("department_id=51&subject_code=F3&year=2032", other.Url.Query);
        var list = Assert.IsType<LessonSyllabus.SubjectList>(SyllabusLookup.Destination("架空行事", "1_2", library));
        Assert.Contains("PublicSubjects?school_id=1&department_id=51&year=2032", list.Url.OriginalString);
    }

    [Fact]
    public void SubjectsAreGroupedAndSearchedInTheOrderOfThePublicList()
    {
        var library = Library("51", Subject("かくう実験", [1], "F1", "乙"), Subject("実験かくう", [1], "F2", "甲"), Subject("かくう", [2], "F3", "乙"), Subject("架空演習", [1], "F4", "乙"));
        var groups = library.Groups(1);
        Assert.Equal(["乙", "甲"], groups.Select(group => group.Category)); Assert.Equal(["かくう実験", "架空演習"], groups[0].Entries.Select(entry => entry.Subject.Name));
        Assert.Equal(["かくう", "かくう実験", "実験かくう"], library.Search("カクウ").Select(entry => entry.Subject.Name));
        Assert.Equal(3, library.Search("kakuu").Count);
        // Teachers, codes and categories are not searched.
        Assert.Empty(library.Search("架空教員A")); Assert.Empty(library.Search("F1")); Assert.Empty(library.Search("甲")); Assert.Empty(library.Search(" ・ "));
        Assert.True(library.Belongs("51", 2032)); Assert.False(library.Belongs("51", 2033)); Assert.False(library.Belongs("50", 2032)); Assert.False(library.Belongs(null, 2032));
    }

    [Fact]
    public void MalformedDataIsRefused()
    {
        var good = Subject("架空科目A", [1]);
        DepartmentSyllabus Data(DepartmentSyllabusSubject subject) => new(3, 1, "51", 2032, [subject]);
        Data(good with { Teachers = [], Category = "", Requirement = "", Term = "架空の期", WeeklyHours = "前期2、後期2", Credits = 1.5 }).Validated();
        foreach (var bad in new[] { Data(good) with { SchemaVersion = 2 }, Data(good) with { SchoolId = 0 }, Data(good) with { DepartmentId = "x" }, Data(good) with { OpeningYear = 1989 },
            Data(good with { SubjectCode = "a b" }), Data(good with { LinkParameter = "other" }), Data(good with { Name = "" }), Data(good with { LinkYear = 0 }), Data(good with { Grades = [] }),
            Data(good with { Grades = [2, 1] }), Data(good with { Grades = [6] }), Data(good with { Teachers = [" a"] }), Data(good with { Credits = -1 }), Data(good with { Credits = double.NaN }),
            new DepartmentSyllabus(3, 1, "51", 2032, Enumerable.Repeat(good, 2001).ToArray()) })
            Assert.Throws<InvalidDataException>(() => bad.Validated());
    }

    [Fact]
    public void BlankItemsAreNotOfferedUnlessTheirTextWasLeftOut()
    {
        var blank = Subject("架空科目A", [1]) with { Goals = " \n", Evaluation = new(["架空列"], [new("架空行", ["　"])]) };
        Assert.False(blank.HasPlan() || blank.HasEvaluation() || blank.HasMethodOrNotes()); Assert.False(blank.IsAltered(Enum.GetValues<SyllabusField>()));
        Assert.True((blank with { AlteredFields = ["plan"] }).HasPlan()); Assert.True((blank with { AlteredFields = ["rubric"] }).HasEvaluation());
        Assert.True((blank with { Notes = "架空" }).HasMethodOrNotes());
        var altered = blank with { AlteredFields = ["weeklyHours", "linkParameter", "fictionalField"] };
        Assert.True(altered.IsAltered(SyllabusField.Name, SyllabusField.WeeklyHours)); Assert.False(altered.IsAltered(SyllabusField.Name));

        var table = new SyllabusTable(["甲", "", "甲"], [new("架空行", ["1", " 2 ", "3"]), new("空", ["", " ", ""]), new("一部", ["", "", "4"])]);
        Assert.Equal([new SyllabusTableCell("甲", "1"), new SyllabusTableCell("", "2"), new SyllabusTableCell("甲", "3")], table.Cells(table.Rows[0]));
        Assert.Equal(["架空行", "一部"], table.FilledRows().Select(row => row.Name)); Assert.Equal([new SyllabusTableCell("甲", "4")], table.Cells(table.Rows[2]));
    }

    [Fact]
    public void ThePlanKeepsThePageOrderByTermAndQuarter()
    {
        SyllabusPlanRow Row(string term, string quarter, string week) => new(term, quarter, week, "架空内容", "");
        var terms = (Subject("架空科目A", [1]) with { Plan = [Row("前期", "1stQ", "1週"), Row("前期", "1stQ", "2週"), Row("前期", "2ndQ", "9週"), Row("後期", "3rdQ", "1週")] }).PlanTerms();
        Assert.Equal(["前期", "後期"], terms.Select(term => term.Name)); Assert.Equal(["1stQ", "2ndQ"], terms[0].Quarters.Select(quarter => quarter.Name));
        Assert.Equal(["1週", "2週"], terms[0].Quarters[0].Rows.Select(row => row.Week));
    }

    [Fact]
    public void CreditsAreShownAsWritten()
    {
        string Credits(double? value) => Library("51", Subject("架空科目A", [1]) with { Credits = value }).Entries[0].CreditsText;
        Assert.Equal(["2単位", "1.5単位", ""], new[] { Credits(2), Credits(1.5), Credits(null) });
        using (Localization.Use(AppLanguage.English)) Assert.Equal("Credits: 2", Credits(2));
    }
}
