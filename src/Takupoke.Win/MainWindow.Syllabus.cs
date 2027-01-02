using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Takupoke.Core;
using Windows.System;

namespace Takupoke.Win;

/// <summary>The syllabus inside the app: the subjects of a department, and one subject with its plan, evaluation and method.</summary>
public sealed partial class MainWindow
{
    private const string SubjectPage = "syllabus.subject";
    private string _syllabusQuery = "";
    /// <summary>The grade the user switched to. Opening the page again shows the class's own.</summary>
    private int? _chosenGrade;
    private SyllabusEntry? _syllabusEntry;
    /// <summary>The page and the control that opened the subject: the Learning tab, the syllabus, or a lesson on Home or in the timetable.</summary>
    private (string Page, string Focus) _subjectOrigin = ("learning", "");
    private int _planTerm;

    private void ClearSyllabus()
    {
        _learningQuery = _syllabusQuery = ""; _chosenGrade = null; _syllabusEntry = null; _arrival = null; _leftOffsets.Clear();
    }
    /// <summary>A subject cleared with the school data cannot be drawn again, so its page gives way to the one that opened it.</summary>
    private void LeaveClearedSubject()
    {
        if (_syllabusEntry is null && _page.StartsWith("syllabus.", StringComparison.Ordinal))
            _page = _subjectOrigin.Page is "home" or "timetable" ? _subjectOrigin.Page : "learning";
    }

    // MARK: The subjects

    private Task OpenSyllabus()
    {
        _chosenGrade = null; _syllabusQuery = "";
        return ShowPage("syllabus", "back-learning");
    }
    private void BuildSyllabus()
    {
        TitleText(Tr("シラバス"), "page-syllabus");
        BackButton("back-learning", () => ReturnToPage("learning", "learning-syllabus"));
        var grades = new StackPanel(); var content = new StackPanel { Spacing = 24 };
        (string Library, int? Own)? offered = null;
        void Fill()
        {
            if (DeferRenderForPopups()) return;
            if (_model.CurrentSyllabus is not { } library) { offered = null; Refill(grades, []); Refill(content, []); return; }
            var own = _model.CurrentSyllabusScope.GradeInDepartment;
            // The switch stays in place while its own choice fills the list below it.
            if (offered != (library.Id, own))
            {
                offered = (library.Id, own);
                Refill(grades, library.OffersGrades(own) ? [GradeSwitch(library, own, Fill)] : []);
            }
            if (LinkSearch.Normalize(_syllabusQuery).Length > 0)
            {
                grades.Visibility = Visibility.Collapsed;
                var found = library.Search(_syllabusQuery);
                Refill(content, [found.Count == 0 ? (UIElement)NothingFound() : SubjectRows(found, showsGrade: true)]);
                return;
            }
            grades.Visibility = grades.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            Refill(content, library.ShownGrade(_chosenGrade, own) is { } grade ? library.Groups(grade).Select(SubjectGroup) : []);
        }
        AddSearch("syllabus-search", Tr("科目を検索"), _syllabusQuery, query => { _syllabusQuery = query; Fill(); });
        Add(grades); Add(content); Fill();
        KeepPage(Fill);
    }
    private RadioButtons GradeSwitch(SyllabusLibrary library, int? own, Action changed)
    {
        var grades = library.Grades;
        var labels = grades.Select(grade => SyllabusLookup.GradeName(grade, library.Saved.Data.DepartmentId)).ToArray();
        return Choice(Tr("学年"), labels, library.ShownGrade(_chosenGrade, own) is { } shown ? grades.ToList().IndexOf(shown) : -1, "syllabus-grade",
            index => { _chosenGrade = grades[index]; changed(); });
    }
    private static RadioButtons Choice(string label, string[] choices, int selected, string id, Action<int> choose)
    {
        var choice = Identified(new RadioButtons { Header = label, MaxColumns = choices.Length, ItemsSource = choices, SelectedIndex = selected,
            HorizontalAlignment = HorizontalAlignment.Stretch }, id);
        AutomationProperties.SetName(choice, label);
        choice.SelectionChanged += (_, _) =>
        {
            if (!choice.IsLoaded || choice.SelectedIndex < 0 || choice.SelectedIndex >= choices.Length || choice.SelectedIndex == selected) return;
            selected = choice.SelectedIndex; choose(selected);
        };
        return choice;
    }
    private UIElement SubjectGroup(SyllabusGroup group)
    {
        var section = Panel();
        if (group.Category.Length > 0) section.Children.Add(SettingsSectionTitle(group.Category));
        if (group.Entries.Any(entry => entry.Subject.IsAltered(SyllabusField.Category))) section.Children.Add(AlteredNote());
        section.Children.Add(SubjectRows(group.Entries, showsGrade: false));
        return section;
    }
    /// <param name="showsGrade">Search results come from every grade, so each row names its own.</param>
    private Border SubjectRows(IEnumerable<SyllabusEntry> entries, bool showsGrade) => SettingsGroup(entries.Select(entry =>
    {
        var subject = entry.Subject;
        var details = showsGrade ? Summary(entry.GradesText, subject.Requirement, entry.TeachersText) : Summary(subject.Requirement, entry.CreditsText, entry.TeachersText);
        var id = "syllabus-entry-" + entry.Id[(entry.Id.LastIndexOf('/') + 1)..];
        return (UIElement)SettingsRow(subject.Name, () => OpenSubject(entry, _page, id), id, details.Length == 0 ? null : details, icon: "book");
    }).ToArray());
    /// <summary>The parts that are not blank.</summary>
    private static string Summary(params string[] parts) => string.Join(Tr("・"), parts.Select(part => part.Trim()).Where(part => part.Length > 0));

    // MARK: One subject

    /// <summary>The same page from the syllabus, a search and a lesson.</summary>
    private Task OpenSubject(SyllabusEntry entry, string page, string focus)
    {
        _syllabusEntry = entry; _subjectOrigin = (page, focus);
        return ShowPage(SubjectPage, "back-subject");
    }
    private void BuildSubject(SyllabusEntry entry)
    {
        var subject = entry.Subject;
        TitleText(Tr("科目詳細"), "page-syllabus-subject");
        // A lesson left by its details opens them again.
        BackButton("back-subject", () => ReturnToPage(_subjectOrigin.Page, _subjectOrigin.Focus, open: _subjectOrigin.Page is "home" or "timetable"));
        var name = Identified(Text(subject.Name, 22), "syllabus-subject-name"); name.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        AutomationProperties.SetHeadingLevel(name, AutomationHeadingLevel.Level2);
        var fields = Panel(name);
        if (subject.IsAltered(SyllabusField.Name)) fields.Children.Add(AlteredNote());
        void Field(string label, string value, params SyllabusField[] sources)
        {
            var altered = subject.IsAltered(sources); value = value.Trim();
            if (value.Length == 0 && !altered) return;
            var caption = Text(label); caption.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
            var field = Panel(FieldColumns(caption, Text(value))); field.Spacing = 4;
            if (altered) field.Children.Add(AlteredNote());
            fields.Children.Add(field);
        }
        Field(Tr("科目番号"), subject.SubjectCode, SyllabusField.SubjectCode);
        Field(Tr("単位"), Summary(subject.CreditType, entry.CreditsText), SyllabusField.CreditType, SyllabusField.Credits);
        Field(Tr("必修・選択"), subject.Requirement, SyllabusField.Requirement);
        Field(Tr("学年"), entry.GradesText, SyllabusField.Grades);
        Field(Tr("開設期"), subject.Term, SyllabusField.Term);
        Field(Tr("週時間数"), subject.WeeklyHours, SyllabusField.WeeklyHours);
        Field(Tr("授業形態"), subject.ClassFormat, SyllabusField.ClassFormat);
        Field(Tr("担当教員"), entry.TeachersText, SyllabusField.Teachers);
        Add(Card(fields));
        AddSyllabusText(Tr("概要"), subject.Overview, subject.IsAltered(SyllabusField.Overview));
        AddSyllabusText(Tr("教科書"), subject.Textbook, subject.IsAltered(SyllabusField.Textbook));
        var pages = new List<UIElement>();
        void Page(string label, string page, string id, string icon) => pages.Add(SettingsRow(label, () => ShowPage(page, "back-syllabus-subject"), id, icon: icon));
        if (subject.HasPlan()) pages.Add(SettingsRow(Tr("授業計画"), () => { _planTerm = 0; return ShowPage("syllabus.plan", "back-syllabus-subject"); }, "syllabus-plan", icon: "calendar"));
        if (subject.HasEvaluation()) Page(Tr("評価"), "syllabus.evaluation", "syllabus-evaluation", "good");
        if (subject.HasMethodOrNotes()) Page(Tr("進め方・注意点"), "syllabus.method", "syllabus-method", "info");
        if (pages.Count > 0) Add(SettingsGroup([.. pages]));
        Add(SyllabusSiteButton(Tr("高専Webシラバスで開く"), entry.Url, "syllabus-web"));
        Add(Identified(SettingsDescription(Trf($"{entry.OpeningYear}年度")), "syllabus-year"));
        KeepPage(() => { });
    }
    /// <summary>Stands directly under every item whose text is not exactly that of the public site.</summary>
    private static TextBlock AlteredNote() =>
        Identified(SettingsDescription(Tr("原文から一部を変更しています。「高専Webシラバスで開く」から原文を読めます。")), "syllabus-altered");
    /// <summary>Text of the syllabus under its heading; nothing when it is blank.</summary>
    private void AddSyllabusText(string title, string text, bool altered)
    {
        text = text.Trim();
        if (text.Length == 0 && !altered) return;
        var body = Panel();
        if (text.Length > 0) body.Children.Add(Text(text));
        if (altered) body.Children.Add(AlteredNote());
        Add(Panel(SettingsSectionTitle(title), Card(body)));
    }
    /// <summary>A button that opens a page of the public site as 「リンクの開き方」 says, with room for its failure.</summary>
    private StackPanel SyllabusSiteButton(string label, Uri url, string id)
    {
        var failure = Text(Tr("シラバスを開けませんでした。")); failure.Foreground = WarningBrush; failure.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(failure, AutomationLiveSetting.Polite);
        Button? button = null;
        button = WrappingIconButton(label, "open", async () =>
        {
            failure.Visibility = Visibility.Collapsed;
            var opened = SyllabusLookup.Allowed(url.OriginalString);
            if (opened && _model.OfflineTest) AutomationProperties.SetHelpText(button!, url.Query);
            else if (opened && _model.Preferences.OpeningMode == LinkOpeningMode.External) opened = await Launcher.LaunchUriAsync(url);
            else if (opened) await OpenBrowser(url, Tr("シラバス"));
            if (!opened) failure.Visibility = Visibility.Visible;
        }, id);
        var panel = Panel(button, failure); panel.Spacing = 8;
        return panel;
    }

    // MARK: Plan, evaluation and method

    private void SyllabusDetailTitle(string title, string id, string opener)
    {
        TitleText(title, id);
        BackButton("back-syllabus-subject", () => ReturnToPage(SubjectPage, opener));
        KeepPage(() => { });
    }
    private void BuildPlan(DepartmentSyllabusSubject subject)
    {
        SyllabusDetailTitle(Tr("授業計画"), "page-syllabus-plan", "syllabus-plan");
        var terms = subject.PlanTerms(); var content = new StackPanel { Spacing = 24 };
        if (_planTerm >= terms.Count) _planTerm = 0;
        void Fill() => Refill(content, terms.Count == 0 ? [] : terms[_planTerm].Quarters.Select(quarter =>
        {
            var rows = Card(Divided(quarter.Rows.Select(PlanRow)));
            // A plan of one term has no switch, so its heading names the term.
            var title = Summary(terms.Count > 1 ? "" : terms[_planTerm].Name, quarter.Name);
            return title.Length == 0 ? (UIElement)rows : Panel(SettingsSectionTitle(title), rows);
        }));
        if (terms.Count > 1) Add(Choice(Tr("開設期"), terms.Select(term => term.Name).ToArray(), _planTerm, "syllabus-plan-term", index => { _planTerm = index; Fill(); }));
        Add(content); Fill();
        if (subject.IsAltered(SyllabusField.Plan)) Add(AlteredNote());
    }
    private UIElement PlanRow(SyllabusPlanRow row)
    {
        string week = row.Week.Trim(), content = row.Content.Trim(), goal = row.Goal.Trim();
        var body = Panel(); body.Spacing = 4;
        if (content.Length > 0) body.Children.Add(Text(content));
        if (goal.Length > 0)
        {
            var text = SettingsDescription(goal); AutomationProperties.SetName(text, Trf($"目標：{goal}"));
            body.Children.Add(text);
        }
        if (week.Length == 0) return body;
        var label = Text(week); label.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        // The largest texts leave no room for a column of weeks.
        var scale = Math.Max(1, _uiSettings.TextScaleFactor);
        if (scale >= LargeTextScale) { body.Children.Insert(0, label); return body; }
        var line = new Grid { ColumnSpacing = 12 };
        line.ColumnDefinitions.Add(new() { Width = GridLength.Auto, MinWidth = 52 * scale });
        line.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        line.Children.Add(label); Grid.SetColumn(body, 1); line.Children.Add(body);
        return line;
    }
    private void BuildEvaluation(DepartmentSyllabusSubject subject)
    {
        SyllabusDetailTitle(Tr("評価"), "page-syllabus-evaluation", "syllabus-evaluation");
        AddSyllabusTable(Tr("割合"), subject.Evaluation, subject.IsAltered(SyllabusField.Evaluation));
        AddSyllabusText(Tr("到達目標"), subject.Goals, subject.IsAltered(SyllabusField.Goals));
        AddSyllabusTable(Tr("ルーブリック"), subject.Rubric, subject.IsAltered(SyllabusField.Rubric));
    }
    /// <summary>Each row of the table holds every column under its name, so nothing scrolls sideways. A value that fits on the line
    /// stands beside the name of its column, a longer one below it. Every line of it is shown.</summary>
    private void AddSyllabusTable(string title, SyllabusTable table, bool altered)
    {
        var rows = table.FilledRows();
        if (rows.Count == 0 && !altered) return;
        var body = Divided(rows.Select(row =>
        {
            var cells = Panel(); cells.Spacing = 8;
            if (row.Name.Trim() is { Length: > 0 } name)
            {
                var heading = Text(name, 15); heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold; cells.Children.Add(heading);
            }
            foreach (var cell in table.Cells(row))
            {
                if (cell.Column.Length == 0) { cells.Children.Add(Text(cell.Value)); continue; }
                var column = Text(cell.Column); column.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
                cells.Children.Add(TimetableControlRow(column, Text(cell.Value)));
            }
            return (UIElement)cells;
        }));
        if (altered) body.Children.Add(AlteredNote());
        Add(Panel(SettingsSectionTitle(title), Card(body)));
    }
    private static StackPanel Divided(IEnumerable<UIElement> rows)
    {
        var panel = Panel();
        foreach (var row in rows)
        {
            if (panel.Children.Count > 0) panel.Children.Add(new Border { Height = 1, Background = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"] });
            panel.Children.Add(row);
        }
        return panel;
    }
    private void BuildMethod(DepartmentSyllabusSubject subject)
    {
        SyllabusDetailTitle(Tr("進め方・注意点"), "page-syllabus-method", "syllabus-method");
        AddSyllabusText(Tr("進め方"), subject.Method, subject.IsAltered(SyllabusField.Method));
        AddSyllabusText(Tr("注意点"), subject.Notes, subject.IsAltered(SyllabusField.Notes));
    }

    // MARK: A lesson

    /// <summary>Leads from a lesson's details to its subject. Without syllabus data it shows nothing.</summary>
    private void AddSyllabus(StackPanel details, string subject, string className, DateOnly day, string lessonId)
    {
        if (_model.FindLessonSyllabus(subject, className, day) is not { } destination) return;
        var panel = Panel(SettingsSectionTitle(Tr("シラバス"))); panel.Spacing = 8; details.Children.Add(panel);
        Task Show(SyllabusEntry entry) { _activeDialog?.Hide(); return OpenSubject(entry, _page, lessonId); }
        switch (destination)
        {
            case LessonSyllabus.Subject found:
                panel.Children.Add(WrappingIconButton(Tr("シラバスを開く"), "book", () => Show(found.Entry), "syllabus-open")); break;
            case LessonSyllabus.Candidates choices:
                var menu = new MenuFlyout();
                menu.Items.Add(Identified(new MenuFlyoutItem { Text = Tr("開く科目を選択"), IsEnabled = false }, "syllabus-choices"));
                var counts = choices.Items.CountBy(choice => choice.Name).ToDictionary();
                foreach (var choice in choices.Items)
                {
                    var title = counts[choice.Name] == 1 ? choice.Name : choice.Label;
                    var item = new MenuFlyoutItem { Text = title };
                    AutomationProperties.SetName(item, title);
                    if (choice.Label != title) ToolTipService.SetToolTip(item, choice.Label);
                    item.Click += async (_, _) => await Show(choice.Entry);
                    menu.Items.Add(item);
                }
                var trigger = WrappingIconButton(Tr("シラバスを開く"), "book", () => Task.CompletedTask, "syllabus-open");
                trigger.Flyout = menu; panel.Children.Add(trigger);
                if (_model.OfflineTest)
                {
                    void Record(string step)
                    {
                        try
                        {
                            var path = System.IO.Path.Combine(_model.Root, $"offline-syllabus-{Environment.ProcessId}.txt");
                            System.IO.File.AppendAllText(path, $"{step} focus={trigger.FocusState}\n");
                        }
                        catch (System.IO.IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                    trigger.Loaded += (_, _) => Record("loaded");
                    trigger.GotFocus += (_, _) => Record("focused");
                    trigger.LostFocus += (_, _) => Record("blurred");
                    trigger.Click += (_, _) => Record("clicked");
                    menu.Opened += (_, _) => Record("opened");
                    menu.Closed += (_, _) => Record("closed");
                }
                break;
            case LessonSyllabus.SubjectList list:
                panel.Children.Add(SyllabusSiteButton(Tr("科目一覧を開く"), list.Url, "syllabus-open"));
                panel.Children.Add(Identified(SettingsDescription(Tr("この授業に当てはまる科目が見つからないため、学科の科目一覧を開きます。")), "syllabus-subject-list")); break;
        }
    }
}
