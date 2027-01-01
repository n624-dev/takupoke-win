using System.Globalization;
using System.IO;
using System.Windows.Automation;
using Takupoke.Core;
using Takupoke.Infrastructure.Storage;
using Takupoke.Win.Platform;

namespace Takupoke.Win.UITests;

/// <summary>The Learning tab and the syllabus inside the app, with entirely fictional subjects.</summary>
internal static partial class Program
{
    private const string LongPlanText = "架空の授業内容。一行に収まらない長い文も、途中で切らずに最後まで表示することを確かめるための文です。画面の幅に合わせて折り返します。";
    private const string AlteredText = "原文から一部を変更しています。「高専Webシラバスで開く」から原文を読めます。";

    /// <summary>The department that the class of the fixture belongs to in a school year.</summary>
    private static string SyllabusDepartmentOf(int year) => new SyllabusScope("", ["3_IT"], year).DepartmentId
        ?? throw new InvalidOperationException("The fixture's class has a department.");

    /// <summary>Two pages of the lesson's subject, one more of its grade, and one of the next grade.</summary>
    private static async Task SeedDepartmentSyllabusAsync(string root, string lessonSubject)
    {
        var year = SchoolDate.InJapan(DateTimeOffset.UtcNow).SchoolYear();
        SyllabusTable Table(string[] columns, params SyllabusTableRow[] rows) => new(columns, rows);
        var detailed = new DepartmentSyllabusSubject("F1", "subject_code", year, lessonSubject, "架空区分", "架空条件", [3], ["架空教員A", "架空教員B"],
            "架空単位", "通年", "2", "", "架空の概要です。\n二行目もそのまま表示します。", "", "架空の注意点です。", "架空の教科書", "架空の到達目標です。",
            [new("前期", "1stQ", "1週", LongPlanText, "架空の目標A"), new("前期", "2ndQ", "9週", "架空の内容B", ""), new("後期", "3rdQ", "1週", "架空の内容C", "架空の目標C")],
            Table(["架空の試験", "", "合計"], new SyllabusTableRow("総合評価割合", ["70", "30", "100"])),
            Table(["標準的な到達レベル"], new SyllabusTableRow("架空の評価項目", [LongPlanText])), 2, ["overview", "method"]);
        var empty = Table([]);
        DepartmentSyllabusSubject Plain(string code, string name, int grade) => new(code, "subject_code", year, name, "架空の別区分", "架空条件", [grade], ["架空教員C"],
            "", "", "", "", "", "", "", "", "", [], empty, empty);
        var data = new DepartmentSyllabus(3, 1, SyllabusDepartmentOf(year), year,
            [detailed, detailed with { LinkParameter = "subject_id" }, Plain("F3", "架空科目乙", 3), Plain("F4", "架空科目丙", 4)]).Validated();
        await using var store = new SchoolDataStore(root, new WindowsDpapiProtector());
        await store.WriteAsync(await store.BeginAsync(), "api.syllabus.department", new SavedDepartmentSyllabus(new string('A', 43), DateTimeOffset.UtcNow, data));
    }

    private static void SelectRadio(string name) => Wait(() =>
    {
        if (_window!.FindFirst(TreeScope.Descendants, new AndCondition(new PropertyCondition(AutomationElement.NameProperty, name),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.RadioButton))) is not { } radio) return false;
        ((SelectionItemPattern)radio.GetCurrentPattern(SelectionItemPattern.Pattern)).Select(); return true;
    }, "select " + name);
    private static bool StackedButtons(string first, string second)
    {
        if (Find(first) is not { } upper || Find(second) is not { } lower) return false;
        var a = upper.Current.BoundingRectangle; var b = lower.Current.BoundingRectangle;
        return !a.IsEmpty && !b.IsEmpty && a.Bottom < b.Top && Math.Abs(a.Left - b.Left) < 2;
    }
    /// <summary>Whether the first and the last button of the Learning tab end where its search box does.</summary>
    private static bool AlignedWithSearch(string left, string right)
    {
        if (Find("learning-search") is not { } search || Find(left) is not { } first || Find(right) is not { } last) return false;
        var (bounds, a, b) = (search.Current.BoundingRectangle, first.Current.BoundingRectangle, last.Current.BoundingRectangle);
        return !bounds.IsEmpty && !a.IsEmpty && !b.IsEmpty && Math.Abs(a.Left - bounds.Left) < 2 && Math.Abs(b.Right - bounds.Right) < 2;
    }
    private static void Back(string id, string page) { Invoke(id); Wait(() => Find(page) is not null, "going back shows " + page); }

    /// <summary>Without a syllabus the tab is the links alone, and neither it nor a lesson mentions one.</summary>
    private static void CheckLearningWithoutSyllabus()
    {
        Navigate("settings"); Choose("syllabus-department", SyllabusLookup.DepartmentName(SyllabusDepartmentOf(SchoolDate.InJapan(DateTimeOffset.UtcNow).SchoolYear())));
        Navigate("learning"); WaitElement("learning-links");
        Require(Find("learning-syllabus") is null && Find("learning-class") is null && !Shows("シラバス"), "Nothing says that there is no syllabus.");
        Require(WaitElement("learning-search").Current.Name == "リンクを検索", "The search names only what it can find.");
        Capture("New-learning-links-only");
        SetSearch("存在しない架空検索語", "learning-search"); Wait(() => Shows("見つかりませんでした。") && Find("learning-links") is null, "a search without results says so");
        SetSearch("かくうがくしゅう", "learning-search");
        Wait(() => Find("link-fake-study")?.Current.Name.Contains("架空カテゴリ", StringComparison.Ordinal) == true && !Shows("科目"), "the links are found in the Learning tab");
        SetSearch("", "learning-search"); WaitElement("learning-links");
        Invoke("learning-links"); WaitElement("page-links"); Back("back-learning", "page-learning");
        OpenLessonWeek(); InvokeFirst(() => FindLessons("架空科目甲"), "a lesson of the week");
        Wait(() => Shows("通常の授業"), "the lesson's details open");
        Require(Find("syllabus-open") is null && !Shows("シラバス"), "A lesson does not mention a missing syllabus.");
        Invoke(ByName("閉じる")); Wait(() => !Shows("通常の授業"), "the details close");
    }

    private static void CheckSyllabusPages()
    {
        // A lesson on Home leads to the same page, and back to its details.
        Navigate("home"); InvokeFirst(() => Identified("lesson-home-"), "a lesson of today");
        FocusSyllabusButton(); Invoke("syllabus-open"); WaitElement("syllabus-choices");
        Invoke(Read(() => _window!.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem))
            .Cast<AutomationElement>().FirstOrDefault(item => item.Current.Name.StartsWith("（1）", StringComparison.Ordinal)), "the first subject"));
        WaitElement("page-syllabus-subject"); Back("back-subject", "page-home"); WaitElement("syllabus-open"); Invoke(ByName("閉じる"));
        Wait(() => Find("syllabus-open") is null, "the details close");

        Navigate("learning"); WaitElement("learning-syllabus");
        Wait(() => AdjacentButtons("learning-syllabus", "learning-links")
            && Math.Abs(WaitElement("learning-syllabus").Current.BoundingRectangle.Height - WaitElement("learning-links").Current.BoundingRectangle.Height) < 2,
            "the syllabus and the links are side by side and equally high");
        Wait(() => AlignedWithSearch("learning-syllabus", "learning-links"), "the two buttons are together as wide as the search box");
        RequireOrder("Learning", "page-learning", "learning-search", "learning-syllabus", "learning-links");
        Require(WaitElement("learning-search").Current.Name == "科目・リンクを検索", "The search covers subjects and links."); Capture("New-learning");
        SetSearch("架空", "learning-search");
        Wait(() => Shows("科目") && Shows("リンク") && Find("syllabus-entry-3")?.Current.Name == "架空科目丙、4年・架空条件・架空教員C" && Find("link-fake-study") is not null,
            "subjects of every grade and links are found together");
        RequireOrder("Learning search", "syllabus-entry-", "link-fake-"); Capture("New-learning-search");
        Invoke("syllabus-entry-3"); Wait(() => Find("syllabus-subject-name")?.Current.Name == "架空科目丙", "a found subject opens");
        Require(Find("syllabus-plan") is null && Find("syllabus-evaluation") is null && Find("syllabus-method") is null && !Shows("概要") && Find("syllabus-altered") is null,
            "Blank items are not offered.");
        Back("back-subject", "page-learning");
        Wait(() => Find("syllabus-entry-3")?.Current.HasKeyboardFocus == true, "the search is kept and its row has the focus again");
        SetSearch("", "learning-search");

        Invoke("learning-syllabus"); WaitElement("page-syllabus");
        Wait(() => Find("syllabus-entry-0") is not null && Find("syllabus-entry-2") is not null && Find("syllabus-entry-3") is null, "the class's own grade is shown");
        Require(Shows("架空区分") && Shows("架空の別区分") && Shows("学年"), "Subjects are grouped by category below the grades."); Capture("New-syllabus");
        SelectRadio("4年"); Wait(() => Find("syllabus-entry-3") is not null && Find("syllabus-entry-0") is null, "another grade is shown after switching");
        SetSearch("かもくおつ", "syllabus-search"); Wait(() => Shows("見つかりませんでした。"), "subjects are found by the written name alone");
        SetSearch("架空科目乙", "syllabus-search"); Wait(() => Find("syllabus-entry-2") is not null && Find("link-fake-study") is null, "the syllabus finds only subjects, in every grade");
        SetSearch("", "syllabus-search"); Wait(() => Find("syllabus-entry-3") is not null && Find("syllabus-entry-2") is null, "the switched grade stays after a search");
        Back("back-learning", "page-learning"); Invoke("learning-syllabus");
        Wait(() => Find("syllabus-entry-0") is not null && Find("syllabus-entry-3") is null, "opening the syllabus again shows the class's own grade");

        Invoke("syllabus-entry-0"); WaitElement("page-syllabus-subject");
        Require(Shows("科目番号") && Shows("架空単位・2単位") && Shows("架空教員A、架空教員B") && Shows("架空の教科書") && !Shows("授業形態"), "The subject shows its items, without the blank one.");
        var year = SchoolDate.InJapan(DateTimeOffset.UtcNow).SchoolYear().ToString(CultureInfo.InvariantCulture);
        Require(WaitElement("syllabus-year").Current.Name == year + "年度" && Identified("syllabus-altered") is [{ Current.Name: AlteredText }], "Only the changed item on this page has the note.");
        RequireOrder("Subject", "syllabus-subject-name", "syllabus-altered", "syllabus-plan", "syllabus-evaluation", "syllabus-method", "syllabus-web", "syllabus-year");
        Capture("New-syllabus-subject");
        Invoke("syllabus-plan"); WaitElement("page-syllabus-plan");
        Wait(() => Shows("1stQ") && Shows("2ndQ") && Shows(LongPlanText) && Shows("目標：架空の目標A") && !Shows("架空の内容C"), "the plan of the first term is complete"); Capture("New-syllabus-plan");
        SelectRadio("後期"); Wait(() => Shows("架空の内容C") && !Shows("1stQ"), "the other term is shown");
        Back("back-syllabus-subject", "page-syllabus-subject"); Invoke("syllabus-evaluation"); WaitElement("page-syllabus-evaluation");
        Require(Shows("総合評価割合") && Shows("架空の試験") && Shows("70") && Shows("30") && Shows("架空の到達目標です。") && Shows("架空の評価項目") && Shows(LongPlanText),
            "The evaluation shows every cell as written."); Capture("New-syllabus-evaluation");
        Back("back-syllabus-subject", "page-syllabus-subject"); Invoke("syllabus-method"); WaitElement("page-syllabus-method");
        Require(Shows("進め方") && Shows("架空の注意点です。") && Identified("syllabus-altered").Length == 1, "An item left out completely keeps its heading and the note."); Capture("New-syllabus-method");
        Back("back-syllabus-subject", "page-syllabus-subject"); Back("back-subject", "page-syllabus"); Back("back-learning", "page-learning");
    }

    private static void CaptureSyllabus(string prefix)
    {
        Navigate("learning"); WaitElement("learning-syllabus"); Capture(prefix + "-learning");
        Invoke("learning-syllabus"); WaitElement("syllabus-entry-0"); Capture(prefix + "-syllabus");
        Invoke("syllabus-entry-0"); WaitElement("page-syllabus-subject"); Capture(prefix + "-syllabus-subject");
        Invoke("syllabus-plan"); WaitElement("page-syllabus-plan"); Capture(prefix + "-syllabus-plan");
        Back("back-syllabus-subject", "page-syllabus-subject"); Invoke("syllabus-evaluation"); WaitElement("page-syllabus-evaluation"); Capture(prefix + "-syllabus-evaluation");
    }

    /// <summary>A first-year class does not tell the department: the tab asks for the class, and the syllabus follows the choice.</summary>
    private static void CheckClassEntrance(string executable, string originalRoot)
    {
        Stop();
        var root = Path.Combine(Path.GetDirectoryName(originalRoot)!, "fictional-class-entrance-ui-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("TAKUPOKE_DATA_ROOT", root);
        try
        {
            SeedAsync(root).GetAwaiter().GetResult();
            new PreferencesStore(root).SaveAsync(new() { SelectedClasses = ["1_2"], SetupCompleted = true }).GetAwaiter().GetResult();
            WriteProbe(Path.Combine(root, "offline-syllabus-year.txt"), SchoolDate.InJapan(DateTimeOffset.UtcNow).SchoolYear().ToString(CultureInfo.InvariantCulture));
            WriteProbe(Path.Combine(root, "offline-auth-mode.txt"), "ready");
            Start(executable); Navigate("learning");
            Wait(() => Find("learning-class")?.Current.Name == "クラス：1-2、追加クラスで学科を選んでください", "the tab asks for the class while a syllabus is distributed");
            Require(Find("learning-syllabus") is null && Find("learning-links") is not null, "The class takes the place of the syllabus."); Capture("New-learning-class");
            Invoke("learning-class"); Toggle("class-1_IT"); Confirm();
            Wait(() => Find("learning-syllabus") is not null && Find("learning-class") is null, "the syllabus of the chosen department replaces the class");
            Invoke("learning-syllabus"); Wait(() => Find("syllabus-entry-0")?.Current.Name.StartsWith("架空科目A", StringComparison.Ordinal) == true, "the downloaded subjects are shown");
            Require(!Shows("学年"), "The class's grade alone needs no switch.");
        }
        finally
        {
            Stop(); Environment.SetEnvironmentVariable("TAKUPOKE_DATA_ROOT", originalRoot);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
