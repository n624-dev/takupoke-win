using System.IO;
using System.Windows.Automation;
using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Materials;
using Takupoke.Infrastructure.Storage;
using Takupoke.Integration.Tests;
using Takupoke.Win.Platform;

namespace Takupoke.Win.UITests;

/// <summary>Countdowns, personal calendars, the syllabus of a lesson, automatic downloads, the English display and PDF recovery, with their pictures.</summary>
internal static partial class Program
{
    private static void CheckNewScreens(string executable, string originalRoot)
    {
        Stop();
        var root = Path.Combine(Path.GetDirectoryName(originalRoot)!, "fictional-new-screens-ui-" + Guid.NewGuid().ToString("N"));
        try
        {
            Environment.SetEnvironmentVariable("TAKUPOKE_DATA_ROOT", root);
            SeedAsync(root).GetAwaiter().GetResult();
            var today = SchoolDate.InJapan(DateTimeOffset.UtcNow);
            if (today.SchoolWeekday() > 5)
                new PublicEventsStore(root).SaveAsync(new(DateTimeOffset.UtcNow, SchoolEvents(today, today.SchoolYear(), []), "\"fake-events\"")).GetAwaiter().GetResult();
            var preferences = new PreferencesStore(root);
            var defaults = new UserPreferences { SelectedClasses = ["3_IT"], SetupCompleted = true };
            preferences.SaveAsync(defaults with { ChangeClasses = Enumerable.Range(1, 30).Select(i => $"架空{i}").ToArray() }).GetAwaiter().GetResult();
            Start(executable); OpenLessonWeek(); Invoke("timetable-change-classes");
            Wait(() => Shows("30クラス選択中（上限30クラス）") && Find("class-3_IT")?.Current.IsEnabled == false
                && Find("class-架空1")?.Current.Name.Contains("保存済み・現在の資料に該当なし", StringComparison.Ordinal) == true, "Saved classes at the limit remain identifiable");
            Capture("New-change-class-limit");
            Toggle("class-架空1");
            Wait(() => Shows("29クラス選択中（上限30クラス）") && Find("class-3_IT")?.Current.IsEnabled == true, "Clearing one class makes room for another");
            Invoke(ByName("キャンセル")); Stop();
            preferences.SaveAsync(defaults).GetAwaiter().GetResult();
            Start(executable);
            CheckDisplayOrder();
            CheckCountdown(executable);
            CheckNavigationDuringWrites(root);
            CheckPersonalCalendar(executable, root);
            CheckSyllabusAndAutomaticData();
            CheckSyllabusChoices(executable, root);
            CheckSyllabusPages();
            CheckStatusDetails();
            var monday = EventWeekStart(today);
            CheckWeekEvents(executable, root, today, monday);
            CheckEnglish(executable, monday);
            CheckPdfRecovery(executable, root);
            CheckSavedPdf();
        }
        catch
        {
            // Only the isolated fictional app is in the picture.
            try { Console.Error.WriteLine("Synthetic page: " + string.Join(", ", Identified("page-").Select(page => page.Current.AutomationId))); Capture("New-unresolved"); }
            catch (Exception error) { Console.Error.WriteLine("Synthetic capture: " + error.GetType().Name); }
            throw;
        }
        finally
        {
            Stop(); Environment.SetEnvironmentVariable("TAKUPOKE_DATA_ROOT", originalRoot);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>The controls follow each other on the page as they do on iOS; the accessibility tree has them in reading order.</summary>
    private static void RequireOrder(string page, params string[] prefixes)
    {
        var ids = Read(() => Identified("").Select(element => element.Current.AutomationId).ToArray(), "read the order of " + page);
        var places = prefixes.Select(prefix => Array.FindIndex(ids, id => id.StartsWith(prefix, StringComparison.Ordinal))).ToArray();
        Require(!places.Contains(-1) && places.SequenceEqual(places.Order()), page + " has the display order of iOS: " + string.Join(", ", prefixes.Zip(places)));
    }
    private static void CheckDisplayOrder()
    {
        Navigate("home"); RequireOrder("Home", "refresh-home", "home-timetable", "lesson-home-");
        Require(WaitElement("page-home").Current.Name == "たくポケ" && Shows("架空科目甲（正式名称）"), "Home shows the app title and full subject");
        OpenLessonWeek(); RequireOrder("Timetable", "timetable-classes", "timetable-week-range", "timetable-week-picker", "timetable-layer-changes", "timetable-display-options", "timetable-grid-scroller", "timetable-change-list");
        Navigate("settings"); Capture("New-settings");
        RequireOrder("Settings", "settings-status", "settings-materials", "settings-events", "settings-account", "settings-class", "settings-countdown", "settings-personal",
            "syllabus-department", "use-pdf-recovery", "settings-notifications", "main-color", "link-opening-mode", "settings-setup", "settings-help", "settings-about");
        OpenSetting("materials"); RequireOrder("Timetable files", "refresh-materials", "select-material-Timetable", "select-material-Changes", "select-material-Exam", "select-material-ExamReturn");
        OpenSetting("account"); RequireOrder("Data", "shared-details-Links", "shared-details-Syllabus", "shared-details-Times", "update-account");
    }

    private static void OpenSetting(string name)
    {
        // The navigation item leads back to the first settings page from every page below it.
        Navigate("settings"); Invoke("settings-" + name); Wait(() => Find("page-" + name) is not null, name + " opens from settings");
    }
    private static void Enter(string id, string value) => Wait(() =>
    {
        if (Find(id) is not { Current.IsEnabled: true } box) return false;
        ((ValuePattern)box.GetCurrentPattern(ValuePattern.Pattern)).SetValue(value);
        return ((ValuePattern)WaitElement(id).GetCurrentPattern(ValuePattern.Pattern)).Current.Value == value;
    }, "enter " + id);
    private static bool Shows(string text) => _window!.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, text)) is not null;
    private static AutomationElement[] Identified(string prefix) => _window?.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.IsControlElementProperty, true))
        .Cast<AutomationElement>().Where(element => element.Current.AutomationId.StartsWith(prefix, StringComparison.Ordinal)).ToArray() ?? [];
    /// <summary>
    /// Finds and reads inside one wait: saved data or the clock can replace every control of a page just after it opens.
    /// Only reading is waited for; the caller judges the value once.
    /// </summary>
    private static T Read<T>(Func<T?> read, string label) where T : class
    {
        T? value = null; Wait(() => (value = read()) is not null, label); return value!;
    }
    private static void InvokeFirst(Func<AutomationElement[]> find, string label) => Invoke(Read(() => find().FirstOrDefault()?.Current.AutomationId, label));
    private static bool IsChecked(string id) => (bool)Read<object>(() => Find(id) is { } control ? Checked(control) : null, "read " + id);
    private static bool IsEnabled(string id) => (bool)Read<object>(() => Find(id)?.Current.IsEnabled, "read " + id);
    private static void Toggle(string id) => Wait(() =>
    {
        if (Find(id) is not { Current.IsEnabled: true } control) return false;
        Toggle(control); return true;
    }, "toggle " + id);
    private static void Choose(string id, string name)
    {
        Wait(() => Find(id)?.Current.IsEnabled == true, id + " is enabled");
        var box = WaitElement(id);
        if (box.TryGetCurrentPattern(ScrollItemPattern.Pattern, out var scroll)) ((ScrollItemPattern)scroll).ScrollIntoView();
        var expansion = (ExpandCollapsePattern)box.GetCurrentPattern(ExpandCollapsePattern.Pattern);
        if (expansion.Current.ExpandCollapseState == ExpandCollapseState.Collapsed) expansion.Expand();
        ((SelectionItemPattern)ByName(name, ControlType.ListItem).GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
        // The page may already have been built again in the chosen language.
        try { if (expansion.Current.ExpandCollapseState == ExpandCollapseState.Expanded) expansion.Collapse(); }
        catch (ElementNotAvailableException) { }
        Wait(() => Find(id) is { } current && ((SelectionPattern)current.GetCurrentPattern(SelectionPattern.Pattern)).Current.GetSelection() is [var selected]
            && selected.Current.Name == name, id + " shows the choice");
    }
    /// <summary>Confirms the open question by the button's own ID, because the page behind it can have a button of the same name.</summary>
    private static void Confirm() { Invoke("PrimaryButton"); Wait(() => Find("PrimaryButton") is null, "the question closes"); }

    private static void CheckCountdown(string executable)
    {
        const string name = "架空の締切";
        OpenSetting("countdown"); Capture("New-countdown-empty");
        Invoke("countdown-add-manual");
        Wait(() => Find("page-countdown-edit") is not null, "the countdown editor opens");
        Require(!IsEnabled("countdown-save"), "A countdown without a name cannot be saved.");
        Enter("countdown-name", name);
        Wait(() => WaitElement("countdown-save").Current.IsEnabled, "naming the countdown allows saving");
        Capture("New-countdown-edit");
        Toggle("countdown-notifications");
        Wait(() => Find("countdown-reminder-days-0") is not null && Shows("通知する日") && Shows("日前"), "The reminder shows the day unit");
        if (WaitElement("countdown-reminder-days-0").TryGetCurrentPattern(ScrollItemPattern.Pattern, out var reminderScroll))
            ((ScrollItemPattern)reminderScroll).ScrollIntoView();
        Capture("New-countdown-reminder");
        Toggle("countdown-notifications");
        Wait(() => Find("countdown-reminder-days-0") is null, "Turning notifications off restores the draft");
        Invoke("countdown-save");
        Wait(() => Find("page-countdown") is not null && Find("countdown-list-card-0")?.Current.Name.Contains(name, StringComparison.Ordinal) == true, "the saved countdown is listed");
        RequireOrder("Countdown", "countdown-add-school", "countdown-add-manual", "countdown-list-card-0");
        Capture("New-countdown-list");
        Stop(); Start(executable);
        Wait(() => Find("countdown-home-card-0")?.Current.Name.Contains(name, StringComparison.Ordinal) == true, "Home shows the countdown after a restart");
        RequireOrder("Home", "home-timetable", "lesson-home-", "countdown-home-card-0", "countdown-all");
        var page = WaitElement("page-scroller");
        var scroll = (ScrollPattern)page.GetCurrentPattern(ScrollPattern.Pattern);
        var previous = System.Windows.Rect.Empty;
        Wait(() =>
        {
            if (Find("countdown-home-card-0") is not { } card) return false;
            var bounds = card.Current.BoundingRectangle;
            var view = System.Windows.Rect.Intersect(page.Current.BoundingRectangle, _window!.Current.BoundingRectangle);
            if (view.IsEmpty || !FooterHidden()) return false;
            // Leave room for the heading and for the window frame even if UIA clips the row.
            if (!card.Current.IsOffscreen && !bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0
                && view.Contains(bounds) && bounds.Bottom <= view.Bottom - 32 && bounds.Top >= view.Top + 64)
            {
                if (previous == bounds) return true;
                previous = bounds;
                return false;
            }
            previous = System.Windows.Rect.Empty;
            var above = !bounds.IsEmpty && bounds.Height > 0 && bounds.Top < view.Top + 64;
            var state = scroll.Current;
            if (state.VerticallyScrollable && (above ? state.VerticalScrollPercent > 0 : state.VerticalScrollPercent < 100))
                scroll.Scroll(ScrollAmount.NoAmount, above ? ScrollAmount.SmallDecrement : ScrollAmount.SmallIncrement);
            return false;
        }, "The home countdown card is fully visible before capture");
        Capture("New-home-countdown");
        Invoke("countdown-home-card-0");
        Wait(() => Find("page-countdown-item") is not null, "the countdown's details open from Home");
        Require(!Shows("開始日") && !Shows("終了日") && Shows(DateText.Full(SchoolDate.InJapan(DateTimeOffset.UtcNow))),
            "The one-day plan keeps its date without repeated endpoints.");
        Capture("New-countdown-item");
        Invoke("countdown-delete"); Confirm();
        Wait(() => Find("page-countdown") is not null && Find("countdown-list-card-0") is null, "deleting removes the countdown");
    }

    private static void EnterOnce(string id, string value)
    {
        var box = WaitElement(id);
        Require(box.Current.IsEnabled, id + " accepts input");
        ((ValuePattern)box.GetCurrentPattern(ValuePattern.Pattern)).SetValue(value);
        Wait(() => ((ValuePattern)WaitElement(id).GetCurrentPattern(ValuePattern.Pattern)).Current.Value == value, "the field shows " + value);
    }

    private static void DuringWrite(string root, Action start, Action whileWaiting)
    {
        var hold = Path.Combine(root, "hold-write");
        File.WriteAllText(hold, "");
        try
        {
            start();
            Wait(() => File.Exists(hold + ".waiting"), "the app reached the real write");
            whileWaiting();
            Require(File.Exists(hold + ".waiting"), "the edit lock remained held throughout the interaction");
        }
        finally { File.Delete(hold); }
        Wait(() => !File.Exists(hold + ".waiting"), "the write finished");
    }

    private static void CheckNavigationDuringWrites(string root)
    {
        const string saved = "架空予定A", draft = "架空予定B";
        Invoke("countdown-add-manual"); EnterOnce("countdown-name", saved);
        DuringWrite(root, () => Invoke("countdown-save"), () =>
        {
            Invoke("countdown-cancel"); Invoke("countdown-add-manual"); EnterOnce("countdown-name", draft);
        });
        Require(Find("page-countdown-edit") is not null
            && ((ValuePattern)WaitElement("countdown-name").GetCurrentPattern(ValuePattern.Pattern)).Current.Value == draft,
            "finishing the earlier save leaves the newer draft open");
        Invoke("countdown-cancel");
        Wait(() => Find("countdown-list-card-0")?.Current.Name.Contains(saved) == true, "the first countdown was saved");
        Invoke("countdown-list-card-0");
        DuringWrite(root, () => { Invoke("countdown-delete"); Confirm(); }, () => Navigate("home"));
        Require(Find("page-home") is not null, "deletion leaves Home open");
        OpenSetting("countdown");
        Require(Find("countdown-list-card-0") is null, "the deletion still completed");
    }

    private static string PersonalCalendarPath(string root) => Path.Combine(root, "calendar-input", "fictional-personal.ics");

    private static void CheckPersonalCalendar(string executable, string root)
    {
        // The picker remembers this folder. Leave only the calendar in it for later selections.
        var path = PersonalCalendarPath(root);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Every day has one event for the whole day and one exactly as long as the first period.
        var first = SchoolDate.InJapan(DateTimeOffset.UtcNow).Monday().AddDays(-14).ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
        File.WriteAllText(path, string.Join("\r\n", "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//Fictional//Test//JA", "X-WR-CALNAME:架空カレンダー",
            "BEGIN:VEVENT", "UID:fictional-day", "DTSTAMP:" + first + "T000000Z", "DTSTART;VALUE=DATE:" + first, "RRULE:FREQ=DAILY", "SUMMARY:架空の終日予定", "END:VEVENT",
            "BEGIN:VEVENT", "UID:fictional-period", "DTSTAMP:" + first + "T000000Z", "DTSTART;TZID=Asia/Tokyo:" + first + "T085000", "DTEND;TZID=Asia/Tokyo:" + first + "T093500",
            "RRULE:FREQ=DAILY", "SUMMARY:架空の面談", "LOCATION:架空の部屋", "END:VEVENT", "END:VCALENDAR", ""));
        OpenSetting("personal");
        Require(Find("personal-add-file") is null, "Personal events are off at first.");
        Toggle("personal-enabled");
        Wait(() => Find("personal-add-file")?.Current.IsEnabled == true, "turning personal events on offers to add a calendar");
        PickFile("personal-add-file", path);
        Wait(() => Identified("personal-calendar-").Any(row => row.Current.Name.Contains("架空カレンダー", StringComparison.Ordinal)), "the picked calendar file is registered");
        Require(!IsChecked("personal-home"), "Home does not show personal events unless the user wants it.");
        Toggle("personal-home"); Wait(() => Find("personal-home")?.Current.IsEnabled == true && Checked(WaitElement("personal-home")), "Home may show personal events");
        RequireOrder("Personal events", "personal-enabled", "personal-timetable", "personal-calendar-", "personal-exact-style");
        Require(Shows("オフにすると、読み取った予定をこのPCから削除します。"), "The calendar switch explains local deletion in one sentence.");
        Capture("New-personal");
        Invoke("personal-add-address"); Wait(() => Find("page-personal-add") is not null, "a calendar can be added by address");
        Enter("personal-address", "http://calendar.invalid/fictional.ics"); Invoke("personal-add");
        Wait(() => Find("personal-add")?.Current.IsEnabled == true && Find("page-personal-add") is not null, "an address that is not encrypted is refused on the page");
        Capture("New-personal-address");
        const string feed = "https://calendar.example.invalid/fictional/fictional-calendar.ics";
        Enter("personal-address", feed);
        var field = (ValuePattern)WaitElement("personal-name").GetCurrentPattern(ValuePattern.Pattern);
        field.SetValue(Uri.EscapeDataString(feed));
        Wait(() => field.Current.Value == "calendar.example.invalid", "the name field hides an encoded address before adding");
        Invoke("back-personal");
        InvokeFirst(() => Identified("personal-calendar-"), "the calendar to rename");
        EnterOnce("personal-name", "  架空の新しい名前  ");
        Invoke("personal-save-name");
        Wait(() => ((ValuePattern)WaitElement("personal-name").GetCurrentPattern(ValuePattern.Pattern)).Current.Value == "架空の新しい名前"
            && !WaitElement("personal-save-name").Current.IsEnabled, "the name field reflects the saved value");
        Invoke("back-personal");
        OpenLessonWeek();
        Wait(() => Identified("personal-event-box-").Length > 0 && Identified("personal-events-").Length > 0, "the timetable shows timed boxes and the events of the day");
        Require(!Shows("架空の部屋"), "The timetable omits the location.");
        Require(WaitElement("timetable-layer-personal").Current.Name.Contains("オン"), "The personal layer is visibly enabled.");
        Wait(() => AdjacentButtons("timetable-layer-changes", "timetable-layer-personal"), "The two timetable layers sit together");
        Capture("New-timetable-personal");
        var lesson = Read(() => FindLessons("架空科目甲").FirstOrDefault()?.Current.Name, "a lesson of the week");
        Require(lesson.Contains("重なる個人予定、架空の面談", StringComparison.Ordinal), "A lesson names the personal event over it.");
        InvokeFirst(() => Identified("personal-events-"), "the events of a day");
        Wait(() => Shows("架空の終日予定") && Shows("架空の部屋"), "the day's list tells every personal event"); Capture("New-personal-day");
        Invoke(ByName("閉じる"));
        Stop(); Start(executable);
        var today = SchoolDate.InJapan(DateTimeOffset.UtcNow);
        Wait(() => Shows("個人予定") && Find("home-personal-heading") is not null && Identified("personal-event-title").Length >= 2 && Shows("架空の面談") && Shows("架空の終日予定")
            && Identified($"lesson-home-{today.Iso()}-3_IT-1-1-normal-").Length == 1,
            "Home shows today's personal events and first-period lesson after a restart");
        Require(!Shows("架空の部屋"), "Home omits the location even after restart.");
        OpenSetting("personal"); RemovePersonalCalendar(capture: true);
        Require(File.Exists(path), "Removing the calendar keeps the user's own file.");
        Navigate("home"); Require(!Shows("個人予定") && Find("home-personal-heading") is null && Identified("personal-event-title").Length == 0, "A removed calendar leaves no event behind.");
        OpenSetting("personal"); PickFile("personal-add-file", path);
        InvokeFirst(() => Identified("personal-calendar-"), "the re-added calendar");
        DuringWrite(root, () => { Invoke("personal-remove"); Confirm(); }, () => Navigate("home"));
        Require(Find("page-home") is not null, "calendar removal leaves Home open");
        OpenSetting("personal");
        Require(Identified("personal-calendar-").Length == 0, "the removal still completed");
    }

    private static void RemovePersonalCalendar(bool capture)
    {
        InvokeFirst(() => Identified("personal-calendar-"), "the registered calendar");
        Wait(() => Find("page-personal-item") is not null, "the calendar's settings open");
        if (capture) Capture("New-personal-item");
        Invoke("personal-remove"); Confirm();
        Wait(() => Find("page-personal") is not null && Identified("personal-calendar-").Length == 0, "removing the calendar leaves no registration");
    }

    private static void CheckSyllabusAndAutomaticData()
    {
        CheckLearningWithoutSyllabus();
        OpenSetting("account");
        Wait(() => Find("update-account")?.Current.IsEnabled == true, "the data page is ready");
        Wait(() => Shows("自動で取得するデータ") && Shows("学校アカウントで取得するデータ"), "Automatic downloads and lesson times are separate.");
        Invoke("shared-details-Links");
        Wait(() => Find("refresh-Links") is not null && Shows("公開リンク") && Shows("学内限定のリンク"), "Both lists can be checked together.");
        Confirm();
        Invoke("shared-details-Syllabus");
        WaitElement("refresh-Syllabus"); Confirm();
        if (WaitElement("update-account").TryGetCurrentPattern(ScrollItemPattern.Pattern, out var scroll)) ((ScrollItemPattern)scroll).ScrollIntoView();
        Capture("New-data-selection");
    }

    private static void FocusSyllabusButton()
    {
        // Initial dialog focus or focus restoration after Closed can still move the focus.
        var focused = false;
        Wait(() =>
        {
            var wasFocused = focused;
            focused = false;
            var button = Find("syllabus-open");
            if (button is null || !button.Current.IsEnabled || !button.Current.IsKeyboardFocusable) return false;
            if (button.Current.IsOffscreen && button.TryGetCurrentPattern(ScrollItemPattern.Pattern, out var scroll))
            {
                ((ScrollItemPattern)scroll).ScrollIntoView();
                return false;
            }
            if (!button.Current.HasKeyboardFocus) { button.SetFocus(); return false; }
            focused = !button.Current.IsOffscreen;
            return wasFocused && focused;
        }, "The visible syllabus button has keyboard focus");
    }

    private static void CheckSyllabusChoices(string executable, string root)
    {
        Stop();
        var year = LessonWeekStart(SchoolDate.InJapan(DateTimeOffset.UtcNow)).SchoolYear();
        const string name = "架空科目甲（正式名称）";
        var first = new SyllabusSubject("F1", "subject_code", name, "架空区分", "架空条件", [3], [], year, ["架空教員A"]);
        var department = SyllabusDepartmentOf(year);
        var data = new SyllabusData(2, 1, [new(department, year, [first, first with { LinkParameter = "subject_id" }])]);
        async Task SeedChoices()
        {
            await using var store = new SchoolDataStore(root, new WindowsDpapiProtector());
            await store.WriteAsync(await store.BeginAsync(), "api.syllabus", new SavedSyllabus(new string('A', 43), DateTimeOffset.UtcNow, data.Validated()));
        }
        SeedChoices().GetAwaiter().GetResult();
        SeedDepartmentSyllabusAsync(root, name).GetAwaiter().GetResult();
        Start(executable); OpenLessonWeek(); InvokeFirst(() => FindLessons("架空科目甲"), "a lesson with two subjects in the syllabus");
        var path = Path.Combine(root, $"offline-syllabus-{_process!.Id}.txt");
        string[] TraceLines() => File.Exists(path) && new FileInfo(path).Length <= 4096
            ? ReadProbe(path).Split('\n').Where(line => System.Text.RegularExpressions.Regex.IsMatch(line,
                @"^(loaded|focused|blurred|clicked|opened|closed) focus=(Unfocused|Pointer|Keyboard|Programmatic)$")).ToArray()
            : [];
        (int Opened, int Closed) Events()
        {
            var lines = TraceLines();
            return (lines.Count(line => line.StartsWith("opened ", StringComparison.Ordinal)),
                lines.Count(line => line.StartsWith("closed ", StringComparison.Ordinal)));
        }
        try
        {
            WaitElement("syllabus-open");
            var close = ByName("閉じる");
            Wait(() => close.Current.IsEnabled && !close.Current.IsOffscreen, "The lesson details are visible");
            foreach (var (parameter, ordinal) in new[] { ("subject_code", 1), ("subject_id", 2) })
            {
                Console.WriteLine($"Synthetic syllabus choice {ordinal}: waiting for focus");
                FocusSyllabusButton();
                Console.WriteLine($"Synthetic syllabus choice {ordinal}: invoking focused button");
                Invoke("syllabus-open");
                Wait(() => Events() == (ordinal, ordinal - 1), "The syllabus flyout opens once");
                WaitElement("syllabus-choices");
                Require(Shows("開く科目を選択"), "The subject chooser has a short heading");
                if (parameter == "subject_code") Capture("New-syllabus-choices");
                Invoke(ByName($"（{ordinal}）{name}（3年、{year}年度、F1）", ControlType.MenuItem));
                Wait(() => Find("page-syllabus-subject") is not null && Find("syllabus-subject-name")?.Current.Name == name, "The selected subject opens inside the app");
                Wait(() => Events() == (ordinal, ordinal), "The syllabus flyout raises Closed after selection");
                Wait(() => !Visible("syllabus-choices"), "The syllabus heading disappears after selection");
                Invoke("syllabus-web");
                Wait(() => Find("syllabus-web")?.Current.HelpText == $"?school_id=1&department_id={department}&{parameter}=F1&year={year}&lang=ja",
                    "The selected syllabus label opens its own destination in offline mode");
                Invoke("back-subject");
                Wait(() => Find("page-timetable") is not null && Find("syllabus-open") is not null, "Going back opens the details of the same lesson again");
            }
            Invoke(ByName("閉じる"));
        }
        catch
        {
            // CheckNewScreens removes this isolated root before the outer failure handler runs.
            try
            {
                var lines = TraceLines();
                Console.Error.WriteLine("Synthetic syllabus lifecycle: " + (lines.Length == 0 ? "missing" : string.Join(", ", lines)));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { Console.Error.WriteLine("Synthetic syllabus lifecycle unavailable"); }
            throw;
        }
    }

    private static void CheckStatusDetails()
    {
        OpenSetting("status"); Capture("New-status");
        foreach (var id in new[] { "links", "times", "syllabus" })
        {
            Invoke("status-" + id); WaitElement("shared-detail-status");
            Capture("New-status-" + id); Confirm();
            WaitElement("page-status");
        }
        Invoke("status-service-Api"); WaitElement("status-monitor-current");
        Require(Shows("たくポケAPI"), "Service details identify the service.");
        Capture("New-status-service"); Invoke("back-status");
        Invoke("status-diagnostics"); Wait(() => Find("page-status-diagnostics") is not null, "the diagnosis opens"); Capture("New-status-diagnostics");
        Invoke("back-status"); Wait(() => Find("page-status") is not null, "the diagnosis leads back to the status");
    }

    /// <summary>School events belong to the week as on iOS: short lines between the table and the changes, and a card for a day without lessons.</summary>
    private static void CheckWeekEvents(string executable, string root, DateOnly today, DateOnly monday)
    {
        Stop();
        var holidays = monday.AddDays(7);
        foreach (var year in Enumerable.Range(0, 14).Select(monday.AddDays).GroupBy(day => day.SchoolYear()))
        {
            var rows = year.Select(day => day >= holidays || day.SchoolWeekday() == 3
                ? new EventRow(day.Iso(), day.Iso(), "架空休業日", "授業なし")
                : new EventRow(day.Iso(), day.Iso(), "架空行事", "行事"));
            var saved = new SavedEvents(DateTimeOffset.UtcNow, SchoolEvents(today, year.Key, rows), "\"fake-events\"", "sha256-" + new string('b', 64));
            new PublicEventsStore(root).SaveAsync(saved).GetAwaiter().GetResult();
            // The server no longer compares these years with a PDF.
            new PublicEventsStore(root).SaveSourceStatusAsync(new(DateTimeOffset.UtcNow, new("v1", year.Key, saved.DataVersion!, new string('a', 64), "unknown", null, null, null, null, false, true)
                { SourceLink = EventSourceLink.None }, EventSourceTarget.From(saved))).GetAwaiter().GetResult();
        }
        Start(executable); OpenLessonWeek(monday);
        var lines = Read(() => Identified("timetable-week-events-") is { Length: 7 } found ? found.Select(line => line.Current.Name).ToArray() : null, "every day with an event has one line");
        Require(lines.All(line => System.Text.RegularExpressions.Regex.IsMatch(line, "^[0-9]+/[0-9]+ (架空行事|架空休業日)$")) && lines.Count(line => line.EndsWith("架空休業日", StringComparison.Ordinal)) == 1,
            "The lines have the date and the events as on iOS.");
        Require(!Shows("この週の学校行事") && Shows("架空休業日"), "The day without lessons has its card, and the lines have no heading.");
        RequireOrder("Timetable", "timetable-grid-scroller", "timetable-week-events-", "timetable-change-list");
        Capture("New-timetable-events");
        CheckScrollingAcrossRedraws();
        ((ScrollPattern)WaitElement("page-scroller").GetCurrentPattern(ScrollPattern.Pattern)).SetScrollPercent(ScrollPattern.NoScroll, 100);
        Wait(() => ((ScrollPattern)WaitElement("page-scroller").GetCurrentPattern(ScrollPattern.Pattern)).Current.VerticalScrollPercent > 95, "the page scrolls to the events");
        Capture("New-timetable-events-lines");
        OpenSetting("events");
        Wait(() => Find("events-no-source-link") is not null && Shows("この年度の元PDFへのリンクはありません。"), "a year without a comparison says that there is no link");
        Require(Find("events-source-link") is null, "No other year's PDF is offered instead."); Capture("New-events-no-link");
        CheckPersonalEventColumns(root, monday, holidays);
    }

    private static void CheckPersonalEventColumns(string root, DateOnly monday, DateOnly holidays)
    {
        // Reopen the file kept by CheckPersonalCalendar. Its daily appointment exactly matches period one.
        OpenSetting("personal"); PickFile("personal-add-file", PersonalCalendarPath(root));
        Wait(() => Identified("personal-calendar-").Length == 1, "the daily calendar is registered again");
        Navigate("timetable"); CheckWeek(monday, shown: true);
        Invoke("timetable-next"); CheckWeek(holidays, shown: true);
        ChangeOverlays(false);
        Navigate("timetable"); CheckWeek(holidays, shown: false);
        Invoke("timetable-previous"); CheckWeek(monday, shown: false);
        ChangeOverlays(true); RemovePersonalCalendar(capture: false);

        static void ChangeOverlays(bool shown)
        {
            OpenSetting("personal");
            var previous = WaitElement("personal-timetable").GetRuntimeId();
            Toggle("personal-timetable");
            Wait(() => Find("personal-timetable") is { } current && !current.GetRuntimeId().SequenceEqual(previous)
                && Checked(current) == shown, "the saved overlay setting is shown after redraw");
        }

        void CheckWeek(DateOnly week, bool shown)
        {
            WaitElement("timetable-day-" + week.Iso());
            for (var offset = 0; offset < 5; offset++)
            {
                var day = week.AddDays(offset).Iso();
                var fullDay = week == holidays || offset == 2;
                var box = "personal-event-box-" + day + "-0";
                var outline = "personal-event-outline-" + day + "-0";
                if (fullDay) Require(WaitElement("timetable-full-day-" + day).Current.Name == "架空休業日", day + " keeps its full-day title");
                if (!shown)
                {
                    var header = WaitElement("personal-events-" + day);
                    Require(header.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, "8:50")) is not null,
                        day + " shows the timed start in the header");
                    Require(Find(box) is null, day + " has no event button with overlays off");
                    if (fullDay) { Require(Find(outline) is null, day + " has no lesson to outline"); continue; }
                }
                var id = shown ? box : outline;
                var bounds = Read(() => Find(id) is { } item && Find("timetable-day-" + day) is { } column
                    ? new { Event = item.Current.BoundingRectangle, Header = column.Current.BoundingRectangle } : null, id);
                Require(bounds.Event.Width > 0 && bounds.Event.Height > 0 && bounds.Header.Width > 0
                    && bounds.Event.Left >= bounds.Header.Left - 1 && bounds.Event.Right <= bounds.Header.Right + 1,
                    $"{id} fits its day's column within pixel rounding: {bounds}");
            }
            Require(_process is { HasExited: false } && !File.Exists(Path.Combine(root, "ui-error.txt")), $"The week of {week.Iso()} stays open without a UI error");
        }
    }

    /// <summary>The clock redraws the timetable while the user scrolls. The page must stay where the user went, not where it was before.</summary>
    private static void CheckScrollingAcrossRedraws()
    {
        static ScrollPattern Page() => (ScrollPattern)WaitElement("page-scroller").GetCurrentPattern(ScrollPattern.Pattern);
        var grid = WaitElement("timetable-grid-scroller").GetRuntimeId(); var down = true; var redraws = 0; var scrolls = 0;
        for (var deadline = DateTime.UtcNow.AddSeconds(60); redraws < 2; down = !down)
        {
            Require(DateTime.UtcNow < deadline, "The clock keeps redrawing the timetable.");
            var target = down ? 100 : 0; Page().SetScrollPercent(ScrollPattern.NoScroll, target); scrolls++;
            // A redraw changes the height a little, so only the end that the page is nearer to counts.
            Wait(() => Page().Current.VerticalScrollPercent > 50 == down, $"scroll {scrolls} to {target}% is kept after {redraws} redraws");
            if (Find("timetable-grid-scroller") is not { } current || current.GetRuntimeId().SequenceEqual(grid)) continue;
            // The position is put back just after the redraw. That must not undo the scroll that met it.
            grid = current.GetRuntimeId(); redraws++; Thread.Sleep(500);
            var kept = Page().Current.VerticalScrollPercent; Console.WriteLine($"Synthetic scrolling: redraw {redraws}, scroll {scrolls} to {target}% is at {kept:F0}%");
            Require(kept > 50 == down, "The redraw keeps the page where the last scroll went.");
        }
    }

    private static void CheckEnglish(string executable, DateOnly monday)
    {
        Navigate("settings"); Choose("display-language", UserPreferences.LanguageLabel("en"));
        Wait(() => WaitElement("page-settings").Current.Name == "Settings" && WaitElement("nav-timetable").Current.Name == "Timetable", "the page and the navigation change to English at once");
        Stop(); Start(executable);
        Wait(() => WaitElement("page-home").Current.Name == "Takupoke" && WaitElement("nav-home").Current.Name == "Home", "English stays after a restart"); Capture("English-home");
        Navigate("learning"); Wait(() => WaitElement("page-learning").Current.Name == "Learning" && Find("learning-syllabus") is not null, "The Learning tab is in English"); Capture("English-learning");
        Invoke("learning-syllabus"); WaitElement("syllabus-entry-0"); Capture("English-syllabus");
        Invoke("syllabus-entry-0"); WaitElement("page-syllabus-subject");
        Require(Shows("Course Code") && Shows("Compulsory or Elective") && Shows("Instructor"), "The items of a subject are named as on the public site."); Capture("English-syllabus-subject");
        Invoke("syllabus-evaluation"); WaitElement("page-syllabus-evaluation"); Capture("English-syllabus-evaluation");
        Navigate("links"); Capture("English-links");
        SetSearch("リンク"); Wait(() => Shows("Search Results") && Find("link-fake-second") is not null, "The results heading is in English");
        Capture("English-link-search"); SetSearch("");
        OpenLessonWeek(monday); Capture("English-timetable");
        Navigate("settings"); Capture("English-settings");
        foreach (var page in new[] { "materials", "events", "account", "countdown", "personal", "notifications", "status", "help", "about" })
        {
            OpenSetting(page);
            if (page == "materials") Wait(() => AdjacentButtons("select-material-Timetable", "material-details-Timetable"), "English file actions sit next to each other");
            if (page == "personal") Wait(() => Shows("Turning this off deletes imported events from this PC."), "The deletion notice is translated");
            Capture("English-" + page);
        }
        OpenSetting("status"); Invoke("status-service-Api"); WaitElement("status-monitor-current");
        Require(Shows("Takupoke API"), "Service names follow the current display language.");
        Capture("English-service");
        OpenSetting("countdown"); Invoke("countdown-add-manual"); Wait(() => Find("page-countdown-edit") is not null, "the English countdown editor opens"); Capture("English-countdown-edit");
        Invoke("countdown-cancel");
        var window = _window!.Current.BoundingRectangle;
        Require(SetWindowPos(_process!.MainWindowHandle, 0, (int)window.Left, (int)window.Top, 680, 680, 0x0044), "The English window can be narrowed.");
        foreach (var page in new[] { "materials", "notifications", "status", "events", "account" }) { OpenSetting(page); Capture("English-narrow-" + page); }
        Navigate("timetable");
        Wait(() => AdjacentButtons("timetable-layer-changes", "timetable-layer-personal"), "The English layer buttons stay together at narrow width");
        Require(WaitElement("timetable-layer-changes").Current.Name is "Changes, On" or "Changes, Off",
            "The English layer is labeled Changes and announces its state.");
        Capture("English-narrow-timetable");
        Navigate("settings"); Capture("English-narrow-settings");
        Choose("display-language", UserPreferences.LanguageLabel("ja"));
        Wait(() => WaitElement("page-settings").Current.Name == "設定", "Japanese returns at once");
    }

    private static void CheckPdfRecovery(string executable, string root)
    {
        Stop();
        PrepareRefusedPdfAsync(root).GetAwaiter().GetResult();
        Start(executable);
        void Details() { Navigate("settings"); Invoke("settings-materials"); Invoke("material-details-ExamReturn"); WaitElement("page-material-ExamReturn"); }
        Details();
        Require(Shows("エラーコード") && !Shows("保存済みの解析結果は保持しています。"), "A first PDF failure shows a code without claiming a saved result.");
        Require(!IsEnabled("recover-pdf-ExamReturn"), "Recovery stays unavailable until the user allows it.");
        Navigate("settings"); Toggle("use-pdf-recovery");
        Details();
        Wait(() => Find("recover-pdf-ExamReturn")?.Current.IsEnabled == true, "the refused PDF offers recovery"); Capture("New-recovery-entry");
        Invoke("recover-pdf-ExamReturn"); Wait(() => Find("start-pdf-recovery")?.Current.IsEnabled == true, "the recovery page opens");
        Invoke("start-pdf-recovery");
        Wait(() => Find("adopt-pdf-recovery")?.Current.IsEnabled == true && Find("recovery-class") is not null, "the rules read the refused PDF"); Capture("New-recovery-preview");
        Require(Shows("年度") && Shows("対象"), "The adoption preview identifies the year and scope.");
        Require(FooterHidden() && Shows("選択クラスだけでなく、以下の資料全体を採用します。元のPDFと読み取り結果を確認してください。"),
            "The preview card asks for a source check without a duplicate footer.");
        Invoke("adopt-pdf-recovery");
        Wait(() => Shows("採用前に元のPDFと資料全体の内容を確認してください。"), "Adoption still asks for a full document check");
        Capture("New-recovery-confirm");
        Invoke(ByName("キャンセル"));
        Wait(() => Find("PrimaryButton") is null && Find("adopt-pdf-recovery")?.Current.IsEnabled == true, "declining keeps the preview unused");
        Invoke("adopt-pdf-recovery"); Confirm();
        Wait(() => Find("recovered-analysis") is not null, "the confirmed result is adopted");
        Wait(() => Visible("recovery-adopted") && Visible("recovered-analysis"), "The recovery card is in view");
        Capture("New-recovery-adopted");
        Require(FooterHidden() && Find("recovery-adopted")?.Current.Name == "復旧結果を採用しました。",
            "The adopted result appears on the recovery card without a duplicate footer");
        Invoke("recovered-analysis"); WaitElement("page-analysis-ExamReturn");
        var lesson = Read(() => Identified("").FirstOrDefault(element => element.Current.ControlType == ControlType.Button &&
            element.Current.Name.Contains('\n') && element.Current.Name.Contains(" · ")), "a recovered lesson row");
        Capture("New-recovered-lessons"); Invoke(lesson);
        Wait(() => Shows("授業詳細") && Shows("日付") && Shows("時限") && Shows("科目"), "The special lesson has separate date, period and subject fields");
        Capture("New-recovered-detail"); Confirm();
        Stop(); Start(executable); Details();
        Wait(() => Shows("端末内の復旧結果を確認して採用しました。"), "the adopted result is used after a restart");
    }
    private static async Task PrepareRefusedPdfAsync(string root)
    {
        var period = SchoolDataPeriod.FromInstant(DateTimeOffset.UtcNow); var preferences = new PreferencesStore(root);
        await preferences.SaveAsync((await preferences.LoadAsync()) with { DefaultSchoolYear = null });
        var path = Path.Combine(root, "fictional-return.pdf"); var fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures");
        await File.WriteAllBytesAsync(path, FictionalTimetablePdf.MakeSpecial(fixtures, FictionalPdfPages.RefusedReturn(fixtures, period)));
        await using var store = new SchoolDataStore(root, new WindowsDpapiProtector());
        var materials = new MaterialCoordinator(store, new(new WindowsFileIdentity()));
        Require(!(await materials.SelectAsync(MaterialKind.ExamReturn, path, period.SchoolYear)).Parsed, "The ordinary parser refuses the fictional PDF.");
        var exam = Path.Combine(root, "fictional-pages.pdf");
        await File.WriteAllBytesAsync(exam, FictionalTimetablePdf.ViewerPages(fixtures));
        await materials.SelectAsync(MaterialKind.Exam, exam, period.SchoolYear);
    }

    private static void CheckSavedPdf()
    {
        Navigate("settings"); Invoke("settings-materials"); Invoke("material-details-Exam");
        Invoke("view-pdf-Exam");
        void Page(string text) => Wait(() => Find("pdf-page")?.Current.Name == text, "the image exposes only the current page to UI Automation");
        Page("架空科目A");
        Invoke(ByName("次のページ")); Page("架空教員B");
        Invoke(ByName("次のページ")); Page("このページから文字を読み取れませんでした。");
        Invoke(ByName("前のページ")); Page("架空教員B");
        Invoke(ByName("閉じる"));
        Wait(() => Find("pdf-page") is null, "the PDF page is no longer accessible after closing");
    }
}
