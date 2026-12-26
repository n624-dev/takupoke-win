using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Takupoke.Core;

namespace Takupoke.Win;

public sealed partial class MainWindow
{
    private ScrollViewer? _timetableScroller;
    private string _timetableScrollKey = "";
    private (string Key, double Horizontal, double Vertical)? _timetableScrollPosition;
    private bool _changesExpanded = true;
    private bool _restoringTimetableScroll;
    /// <summary>Where a scroll that is still running will end.</summary>
    private double? _pageScrollTarget;

    /// <summary>A redraw puts the page back where it was. A scroll that is running, or starts before that, decides the position instead.</summary>
    private void KeepPageScroll()
    {
        PageScroller.ViewChanging += (_, args) =>
        {
            var target = args.FinalView.VerticalOffset; _pageScrollTarget = target;
            if (!_restoringTimetableScroll || _timetableScrollPosition is not { } saved) return;
            // The new table is lower until its rows are fitted. Being moved up to its end for that reason is not a scroll.
            if (target > saved.Vertical + 1 || target < Math.Min(saved.Vertical, PageScroller.ScrollableHeight) - 1)
                _timetableScrollPosition = (saved.Key, saved.Horizontal, target);
        };
        PageScroller.ViewChanged += (_, args) => { if (!args.IsIntermediate) _pageScrollTarget = null; };
    }
    private Button WeekNavigationButton(string label, string icon, Action action, bool enabled, string id)
    {
        var button = IconButton(label, icon, () => { action(); return Task.CompletedTask; }, id);
        button.Content = FluentIcon(icon); button.Width = 44; button.Height = 44; button.Padding = new Thickness(12); button.IsEnabled = enabled;
        AutomationProperties.SetName(button, label); ToolTipService.SetToolTip(button, label); return button;
    }
    private static Grid TimetableControlRow(FrameworkElement primary, FrameworkElement secondary)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.RowDefinitions.Add(new() { Height = GridLength.Auto });
        row.RowDefinitions.Add(new() { Height = GridLength.Auto });
        row.Children.Add(primary); Grid.SetColumn(secondary, 1); row.Children.Add(secondary);
        bool? stacked = null;
        void Reflow()
        {
            if (row.ActualWidth <= 0) return;
            primary.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            secondary.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            var needsStack = primary.DesiredSize.Width + secondary.DesiredSize.Width + 12 > row.ActualWidth + 0.5;
            if (stacked == needsStack) return;
            stacked = needsStack;
            row.ColumnDefinitions[1].Width = needsStack ? new GridLength(0) : GridLength.Auto;
            row.ColumnSpacing = needsStack ? 0 : 12; row.RowSpacing = needsStack ? 12 : 0;
            Grid.SetColumn(secondary, needsStack ? 0 : 1); Grid.SetRow(secondary, needsStack ? 1 : 0);
            secondary.HorizontalAlignment = needsStack ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        }
        row.Loaded += (_, _) => Reflow(); row.SizeChanged += (_, _) => Reflow();
        return row;
    }
    /// <summary>One line each, as on iOS, so that the lessons stay in view below them.</summary>
    private void AddMissingData(bool changes, bool events)
    {
        var rows = new List<UIElement>();
        if (events) rows.Add(SettingsRow(Tr("学校行事は未取得です"), () => OpenPage("events"), "missing-events", Tr("学校行事を取得"), icon: "calendar"));
        if (changes) rows.Add(SettingsRow(Tr("時間割変更を表示できません"), () => OpenPage("materials"), "missing-changes", Tr("時間割ファイルを開く"), icon: "document"));
        if (rows.Count > 0) Add(SettingsGroup([.. rows]));
    }
    private void BuildTimetable()
    {
        TitleText(Tr("時間割"), "page-timetable");
        var bounds = _model.Engine.ReachableWeeks(_model.NavigationAnchor, _model.Preferences.SelectedClasses);
        var start = _model.WeekStart;
        if (start < bounds.Lower) start = bounds.Lower; if (start > bounds.Upper) start = bounds.Upper; _model.WeekStart = start;
        var calendar = new CalendarDatePicker { Date = new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local)),
            MinDate = new DateTimeOffset(bounds.Lower.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local)),
            MaxDate = new DateTimeOffset(bounds.Upper.AddDays(6).ToDateTime(TimeOnly.MinValue, DateTimeKind.Local)), MinWidth = 156, MinHeight = 44,
            Language = Platform.DisplayLanguage.Tag, DateFormat = PickerDateFormat, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(calendar, "timetable-week-picker"); AutomationProperties.SetName(calendar, Tr("表示する週を選択"));
        calendar.DateChanged += (_, args) => { if (args.NewDate is { } value && DateOnly.FromDateTime(value.LocalDateTime).Monday() != _model.WeekStart) { _model.OpenWeek(DateOnly.FromDateTime(value.LocalDateTime).Monday()); Render(); } };
        var navigation = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        navigation.Children.Add(WeekNavigationButton(Tr("前の週"), "chevron-left", () => { _model.OpenWeek(start.AddDays(-7)); Render(); }, start > bounds.Lower, "timetable-previous"));
        var current = IconButton(Tr("今週"), "calendar", () => { _model.OpenTodayWeek(); Render(); return Task.CompletedTask; }, "timetable-current");
        current.MinHeight = 44; navigation.Children.Add(current);
        navigation.Children.Add(WeekNavigationButton(Tr("次の週"), "chevron-right", () => { _model.OpenWeek(start.AddDays(7)); Render(); }, start < bounds.Upper, "timetable-next"));
        var weekRow = TimetableControlRow(calendar, navigation);
        var classLabel = Trf($"クラス：{(_model.Preferences.SelectedClasses.Length == 0 ? Tr("未選択") : string.Join(Tr("・"), _model.Preferences.SelectedClasses.Select(ClassSelection.Display)))}");
        var classes = IconButton(classLabel, "people", ChooseClasses, "timetable-classes"); AutomationProperties.SetName(classes, classLabel); classes.HorizontalAlignment = HorizontalAlignment.Stretch; classes.HorizontalContentAlignment = HorizontalAlignment.Left;
        var displayMenu = new MenuFlyout();
        if (_model.OfflineTest)
        {
            displayMenu.Opened += (_, _) => RecordOfflineDisplayLifecycle(opened: true);
            displayMenu.Closed += (_, _) => RecordOfflineDisplayLifecycle(opened: false);
        }
        var included = PreferenceControl(new ToggleMenuFlyoutItem { Text = Tr("時間割変更を反映"), IsChecked = _model.Preferences.IncludesChanges });
        BindPreferenceToggleMenu(included, current => current.IncludesChanges, (current, enabled) => current with { IncludesChanges = enabled },
            (completed, selected) => RecordOfflineDisplayClick(completed: completed, selected: selected));
        var international = PreferenceControl(new ToggleMenuFlyoutItem { Text = Tr("留学生向け授業を表示"), IsChecked = _model.Preferences.International });
        BindPreferenceToggleMenu(international, current => current.International, (current, enabled) => current with { International = enabled });
        displayMenu.Items.Add(included); displayMenu.Items.Add(international);
        if (_model.PersonalCalendars.Enabled)
        {
            var personal = PreferenceControl(Identified(new ToggleMenuFlyoutItem { Text = Tr("個人予定を重ねる"), IsChecked = _model.PersonalCalendars.ShowsInTimetable }, "timetable-personal-events"));
            personal.Click += async (_, _) => { var shown = personal.IsChecked; await _model.SavePersonalCalendarsAsync(current => current with { ShowsInTimetable = shown }); };
            displayMenu.Items.Add(personal);
        }
        var displayLabel = Text(Tr("表示設定"), 15); displayLabel.IsTextSelectionEnabled = false;
        var displayOptions = new DropDownButton { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { FluentIcon("settings"), displayLabel } }, Flyout = displayMenu, MinHeight = 44, Padding = new Thickness(16, 10, 16, 10) };
        AutomationProperties.SetAutomationId(displayOptions, "timetable-display-options"); AutomationProperties.SetName(displayOptions, Tr("時間割の表示設定"));
        displayOptions.HorizontalAlignment = HorizontalAlignment.Left; Add(Panel(classes, weekRow, displayOptions));
        AddMaterialWarnings();
        if (_model.EventsWarning is { } eventWarning) Add(Card(Text(eventWarning)));
        if (_model.EventsUpdateMessage is { } eventFailure) Add(Card(Text(eventFailure)));
        if (_model.EventStorageMessage is { } storageFailure) Add(Card(Text(storageFailure)));
        if (_model.NoticeMessage is { } notice)
        {
            var explanation = Text(notice); AutomationProperties.SetAutomationId(explanation, "timetable-notice-message"); Add(Card(explanation));
        }
        AddMissingData(_model.Data.Changes is null, Enumerable.Range(0, 7).Any(offset => !_model.SavedEventYears.Contains(start.AddDays(offset).SchoolYear())));
        if (_model.Preferences.SelectedClasses.Length == 0) Add(ScheduleNotice(Tr("クラスが未選択です"), "", Tr("クラスを選択"), "people", ChooseClasses));
        else
        {
            AddWeekPendingNotice(start);
            if (!_model.PersonalWeekComplete(start)) Add(Card(Text(Tr("この週の個人予定が多すぎるか、一部を読み取れないため、すべては表示していません。"))));
            BuildWeekGrid(start);
        }
        var weeklyEvents = Enumerable.Range(0, 7).Select(offset => start.AddDays(offset)).Select(day => (Day: day, Events: _model.Engine.Plan(day).Events)).Where(item => item.Events.Count > 0).ToArray();
        if (weeklyEvents.Length > 0)
        {
            // As on iOS, the events follow the table as small secondary lines below a divider.
            var events = Panel(new Border { Height = 1, Margin = new Thickness(0, 0, 0, 8), Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"] });
            events.Spacing = 6;
            foreach (var item in weeklyEvents)
                events.Children.Add(Identified(SettingsDescription(DateText.Numeric(item.Day) + " " + DisplayText.FullWidthKana(string.Join(Tr("・"), item.Events.Select(e => e.Title)))), "timetable-week-events-" + item.Day.Iso()));
            Add(events);
        }
        var list = new StackPanel { Spacing = 16, Padding = new Thickness(16) };
        void AddChange(UIElement element) => list.Children.Add(element);
        var range = new ComboBox { Header = Tr("表示する期間"), ItemsSource = new[] { Tr("今日以降"), Tr("この週"), Tr("全件") }, SelectedIndex = (int)_model.Preferences.ChangeRange, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(range, "timetable-change-range");
        BindPreferenceSelection(range, (int)_model.Preferences.ChangeRange, () => (range.SelectedIndex is >= 0 and <= 2, range.SelectedIndex),
            (current, value) => current with { ChangeRange = (ChangeRange)value }); AddChange(range);
        AddChange(IconButton(Tr("一覧のクラスを選択"), "people", () => ChooseClasses(changes: true), "timetable-change-classes"));
        var selected = (_model.Preferences.ChangeClasses.Length > 0 ? _model.Preferences.ChangeClasses : _model.Preferences.SelectedClasses).ToHashSet();
        var parsedClasses = (_model.Data.Timetable?.Lessons.Select(l => l.ClassName) ?? []).Concat(ChangeClassNames()).ToHashSet();
        if (_model.Preferences.ChangeClasses.Any(cls => !parsedClasses.Contains(cls))) AddChange(Text(Tr("保存した対象クラスの一部は現在の資料にありません。選択は保持しています。")));
        if (_model.Preferences.ChangeClasses.Length > 0) AddChange(IconButton(Tr("時間割と同じクラスにする"), "people", () => _model.SavePreferencesAsync(current => current with { ChangeClasses = [] })));
        var changeCount = AddChangeRows(list, selected, start);
        var changeList = new Expander { HorizontalContentAlignment = HorizontalAlignment.Stretch, Header = Trf($"時間割変更（{changeCount}件）"), Content = list, HorizontalAlignment = HorizontalAlignment.Stretch, IsExpanded = _changesExpanded };
        AutomationProperties.SetAutomationId(changeList, "timetable-change-list");
        changeList.Expanding += (_, _) => _changesExpanded = true; changeList.Collapsed += (_, _) => _changesExpanded = false; Add(changeList);
    }
    private sealed partial class TimetableTestGrid : Grid
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
    }

    // A Border has no automation peer. Stretch it to the grid's exact bounds and keep margins outside.
    private FrameworkElement TimetableBorder(Border border, string id)
    {
        if (!_model.OfflineTest) return border;
        var grid = new TimetableTestGrid { IsHitTestVisible = border.IsHitTestVisible, Children = { border } };
        AutomationProperties.SetAccessibilityView(grid, AccessibilityView.Control);
        return Identified(grid, id);
    }

    private void BuildWeekGrid(DateOnly start)
    {
        var classes = _model.Preferences.SelectedClasses; var engine = _model.Engine;
        var days = engine.DisplayedDays(start, classes); var grid = new Grid { ColumnSpacing = 0, RowSpacing = 0 };
        var scale = Math.Max(1, _uiSettings.TextScaleFactor);
        var timeWidth = 84.0 * scale;
        var layouts = days.Select(day => engine.Layout(day, classes)).ToArray();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(timeWidth) });
        foreach (var layout in layouts) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 128 * layout.LaneCount * scale });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var allNoClass = days.All(day => engine.FullDayEventTitle(day, classes) is not null);
        // At least 8 periods, and later ones only in a week that has a lesson or change there.
        var periodCount = TimetablePeriods.Shown(layouts.SelectMany(layout => layout.Placements).Select(place => place.Card.Block.EndPeriod));
        // The time before, between and after the periods opens only for personal events; its rows have no height otherwise.
        static int RowOf(int period) => period * 2;
        var allRows = periodCount * 2 + 1;
        void AddOpening() => grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0) });
        var secondary = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        var personalDays = PersonalGridDays(days, classes, periodCount, layouts); var personalLayers = new List<Canvas>();
        var lessonGrids = new List<Grid>(); var lessonCards = new List<(Button Button, Grid Cells, double Share)>();
        var fullDayCards = new List<Border>();
        var timeLabels = new List<Border>();
        for (var period = 1; period <= periodCount; period++)
        {
            AddOpening();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(100 * scale) });
            var time = engine.CommonPeriodTime(period, days, classes);
            var texts = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var periodLabel = Text(allNoClass ? "" : period.ToString(System.Globalization.CultureInfo.InvariantCulture), 15); periodLabel.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            var clockLabel = Text(allNoClass || time is null ? "" : DisplayText.PeriodTime(time), 12);
            clockLabel.Foreground = secondary; clockLabel.Visibility = allNoClass || time is null ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetAutomationId(periodLabel, "timetable-period-label-" + period);
            AutomationProperties.SetAutomationId(clockLabel, "timetable-clock-label-" + period);
            foreach (var label in new[] { periodLabel, clockLabel }) { label.TextAlignment = TextAlignment.Center; label.TextWrapping = TextWrapping.NoWrap; texts.Children.Add(label); }
            var timeCell = new Border { Child = texts, Padding = new Thickness(12, 10, 12, 10) };
            var cell = TimetableBorder(timeCell, "timetable-time-" + period);
            AutomationProperties.SetName(cell, Trf($"{period}限の時刻"));
            texts.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            timeWidth = Math.Max(timeWidth, Math.Ceiling(texts.DesiredSize.Width) + 24);
            timeLabels.Add(timeCell); Grid.SetRow(cell, RowOf(period)); grid.Children.Add(cell);
        }
        AddOpening();
        if (!allNoClass)
        {
            var periods = CenteredText(Tr("時限"), 12, bold: true); periods.Margin = new Thickness(0, 6, 0, 0); periods.VerticalAlignment = VerticalAlignment.Top; grid.Children.Add(periods);
        }
        void AddDayContent(FrameworkElement content, int column)
        {
            // Every day has a layer above its lessons or full-day card. Clicks beside the boxes pass through.
            var layer = new Canvas { HorizontalAlignment = HorizontalAlignment.Stretch };
            personalLayers.Add(layer);
            foreach (var element in new FrameworkElement[] { content, layer })
            {
                Grid.SetColumn(element, column); Grid.SetRow(element, 1); Grid.SetRowSpan(element, allRows); grid.Children.Add(element);
            }
        }
        for (var dayIndex = 0; dayIndex < days.Count; dayIndex++)
        {
            var day = days[dayIndex]; var plan = engine.Plan(day); var fullDay = engine.FullDayEventTitle(day, classes);
            // The date, the weekday, today and then the events, centered one below the other as on iOS. Only today has a box.
            var header = Panel(CenteredText(DateText.Numeric(day), 16, bold: true), CenteredText(DateText.NumericWeekday(day), 12)); header.Spacing = 2;
            var dayHeader = new Border { Child = header, Padding = new Thickness(6), CornerRadius = new CornerRadius(10) };
            if (day == _model.Today)
            {
                header.Children.Add(CenteredText(Tr("今日"), 12, bold: true));
                if (_accessibility.HighContrast) { dayHeader.BorderThickness = new Thickness(1); dayHeader.BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorPrimaryBrush"]; }
                else
                {
                    var color = _uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent);
                    dayHeader.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(36, color.R, color.G, color.B));
                }
            }
            var issues = classes.SelectMany(cls => engine.MissingMessages(day, cls).Select(message => Trf($"{ClassSelection.Display(cls)}：{message}")));
            if (plan.WeekdayOverrideWarning is { } warning) issues = issues.Prepend(warning);
            var unread = false;
            foreach (var issue in issues) { unread = true; var line = CenteredText(issue, 12); line.Foreground = WarningBrush; header.Children.Add(line); }
            var pending = _model.Preferences.IncludesChanges ? engine.PendingTargets(classes, day) : [];
            foreach (var schoolEvent in plan.HeaderEvents(fullDay is not null)) header.Children.Add(CenteredText(DisplayText.FullWidthKana(schoolEvent.Title), 12));
            if (PersonalHeader(day) is { } personalHeader) header.Children.Add(personalHeader);
            var heading = TimetableBorder(dayHeader, "timetable-day-" + day.Iso());
            heading.Margin = new Thickness(3, 0, 3, 6);
            Grid.SetColumn(heading, dayIndex + 1); grid.Children.Add(heading);
            if (fullDay is not null)
            {
                var title = Text(fullDay, 14); title.FontWeight = Microsoft.UI.Text.FontWeights.Bold; title.TextAlignment = TextAlignment.Center;
                title.VerticalAlignment = VerticalAlignment.Center;
                AutomationProperties.SetAutomationId(title, "timetable-full-day-" + day.Iso());
                var card = EventCard(title); card.Padding = new Thickness(16); fullDayCards.Add(card);
                AddDayContent(card, dayIndex + 1); continue;
            }
            var cellGrid = new Grid { ColumnSpacing = 0, RowSpacing = 0 };
            for (var row = 0; row < allRows; row++) cellGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(row % 2 == 0 ? 0 : 100 * scale) });
            var layout = layouts[dayIndex];
            // The lanes of a day can be shared unevenly, so its columns are the spaces between the edges of its cards.
            var edges = layout.Placements.SelectMany(place => new[] { place.Start, place.End }).Append(0).Append(layout.LaneCount).Select(edge => Math.Round(edge, 6)).Distinct().Order().ToArray();
            for (var edge = 1; edge < edges.Length; edge++) cellGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(edges[edge] - edges[edge - 1], GridUnitType.Star) });
            for (var index = 0; index < layout.Placements.Count; index++)
            {
                var place = layout.Placements[index]; var block = place.Card.Block;
                var button = LessonButton(day, place.Card, showTime: block.StartPeriod != block.EndPeriod || engine.CommonPeriodTime(block.StartPeriod, days, classes) is null, lane: place.Lane, index: index); button.VerticalAlignment = VerticalAlignment.Stretch;
                NamePersonalOverlaps(button, day, place.Card); lessonCards.Add((button, cellGrid, place.Width / layout.LaneCount));
                var background = LessonBox(); background.IsHitTestVisible = false;
                AutomationProperties.SetAccessibilityView(background, AccessibilityView.Raw);
                var firstColumn = Array.IndexOf(edges, Math.Round(place.Start, 6)); var columnSpan = Array.IndexOf(edges, Math.Round(place.End, 6)) - firstColumn;
                foreach (var element in new FrameworkElement[] { background, button })
                {
                    Grid.SetColumn(element, firstColumn); Grid.SetColumnSpan(element, columnSpan);
                    Grid.SetRow(element, RowOf(block.StartPeriod) - 1); Grid.SetRowSpan(element, RowOf(block.EndPeriod) - RowOf(block.StartPeriod) + 1); cellGrid.Children.Add(element);
                }
            }
            foreach (var period in layout.EmptyPeriods(periodCount))
            {
                // Without its source, or with a change that is not confirmed, a period cannot be called free.
                var unknown = unread || pending.Any(target => ScheduleChange.ParsePeriods(target.Period) is not { } periods || periods.Contains(period));
                var mark = CenteredText(unknown ? "?" : plan.IsNoClass ? "" : "—", 14); mark.Foreground = secondary; mark.VerticalAlignment = VerticalAlignment.Center;
                if (unknown) AutomationProperties.SetName(mark, Trf($"{DateText.MonthDay(day)}、{period}限、資料の確認が必要です"));
                var empty = plan.IsNoClass ? EventCard(mark) : LessonBox(mark);
                Grid.SetColumnSpan(empty, edges.Length - 1); Grid.SetRow(empty, RowOf(period) - 1); cellGrid.Children.Add(empty);
            }
            lessonGrids.Add(cellGrid);
            AddDayContent(cellGrid, dayIndex + 1);
        }
        grid.ColumnDefinitions[0].Width = new GridLength(timeWidth);
        void FitRows()
        {
            var heights = Enumerable.Repeat(allNoClass ? 12.5 * scale : 100.0 * scale, periodCount).ToArray();
            for (var row = 0; !allNoClass && row < timeLabels.Count; row++)
            {
                // Measure the content without the previous fixed row constraint.
                timeLabels[row].Child.Measure(new Windows.Foundation.Size(Math.Max(1, timeWidth - 24), double.PositiveInfinity));
                heights[row] = Math.Max(heights[row], Math.Ceiling(timeLabels[row].Child.DesiredSize.Height) + 20);
            }
            foreach (var (button, cells, share) in lessonCards)
            {
                var width = cells.ActualWidth * share;
                if (width <= 0) continue;
                button.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
                var first = (Grid.GetRow(button) - 1) / 2; var span = (Grid.GetRowSpan(button) + 1) / 2; var needed = Math.Ceiling(button.DesiredSize.Height / span);
                for (var row = first; row < first + span; row++) heights[row] = Math.Max(heights[row], needed);
            }
            if (allNoClass)
                foreach (var card in fullDayCards)
                {
                    var width = (grid.ActualWidth - timeWidth) / Math.Max(1, days.Count);
                    if (width <= 0) continue;
                    card.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
                    var needed = Math.Ceiling(card.DesiredSize.Height / periodCount);
                    for (var row = 0; row < periodCount; row++) heights[row] = Math.Max(heights[row], needed);
                }
            var gaps = new double[periodCount + 1]; IReadOnlyList<IReadOnlyList<PersonalEventBox>>? boxes = null;
            // An hour is as high as in the period rows, so an event keeps its proportions outside of them.
            var eventScale = scale * 1.4; var style = _model.PersonalCalendars.ExactStyle;
            if (personalDays.Any(day => day.Items.Any(item => item.Minutes is not null)))
            {
                if (_model.PersonalCalendars.ShowsInTimetable)
                {
                    // A week without lessons has no rows, and its height comes from the events and the titles of its days.
                    var layout = new PersonalEventGrid(personalDays, allNoClass ? [] : heights, 0, eventScale, style); boxes = layout.Days;
                    if (allNoClass) for (var row = 0; row < periodCount; row++) heights[row] = Math.Max(heights[row], Math.Ceiling((layout.Height + 6) / periodCount));
                    else
                    {
                        for (var row = 0; row < periodCount; row++) gaps[row] = layout.RowOrigins[row] - (row == 0 ? 0 : layout.RowOrigins[row - 1] + heights[row - 1]);
                        gaps[periodCount] = layout.Height - layout.RowOrigins[^1] - heights[^1];
                    }
                }
                else if (!allNoClass) boxes = PersonalEventGrid.Outlines(personalDays, heights, 0, eventScale, style);
            }
            for (var row = 0; row <= periodCount; row++)
            {
                var gap = new GridLength(Math.Max(0, gaps[row]));
                grid.RowDefinitions[row * 2 + 1].Height = gap;
                foreach (var cells in lessonGrids) cells.RowDefinitions[row * 2].Height = gap;
                if (row == periodCount) break;
                grid.RowDefinitions[RowOf(row + 1)].Height = new GridLength(heights[row]);
                foreach (var cells in lessonGrids) cells.RowDefinitions[row * 2 + 1].Height = new GridLength(heights[row]);
            }
            if (boxes is not null) for (var index = 0; index < days.Count; index++) DrawPersonalBoxes(personalLayers[index], days[index], boxes[index], scale);
        }
        grid.Loaded += (_, _) => FitRows();
        grid.SizeChanged += (_, args) => { if (Math.Abs(args.PreviousSize.Width - args.NewSize.Width) > 0.5) FitRows(); };
        var scroll = new ScrollViewer { Content = grid, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(scroll, "timetable-grid-scroller");
        void FitWidth()
        {
            foreach (var label in timeLabels)
            {
                label.Child.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                timeWidth = Math.Max(timeWidth, Math.Ceiling(label.Child.DesiredSize.Width) + 24);
            }
            grid.ColumnDefinitions[0].Width = new GridLength(timeWidth);
            var minimum = timeWidth + grid.ColumnDefinitions.Skip(1).Sum(column => column.MinWidth);
            var width = Math.Max(minimum, scroll.ActualWidth);
            if (Math.Abs(grid.Width - width) > 0.5 || double.IsNaN(grid.Width)) grid.Width = width;
        }
        scroll.Loaded += (_, _) => FitWidth(); scroll.SizeChanged += (_, _) => FitWidth();
        _timetableScroller = scroll;
        _timetableScrollKey = start.Iso() + ":" + string.Join(",", classes);
        _restoringTimetableScroll = _timetableScrollPosition is { } position && position.Key == _timetableScrollKey;
        if (_timetableScrollPosition is { } saved && _restoringTimetableScroll)
            scroll.Loaded += (_, _) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (_timetableScroller != scroll) return;
                PageContent.UpdateLayout();
                scroll.ChangeView(saved.Horizontal, 0, null, true);
                PageScroller.ChangeView(null, (_timetableScrollPosition ?? saved).Vertical, null, true);
                _restoringTimetableScroll = false;
            });
        if (_model.OfflineTest)
        {
            void LayoutDiagnostic(object? sender, object args)
            {
                if (_timetableScroller != scroll) return;
                // Expose only geometry from the isolated fake-data UI test.
                // ScrollViewer's UIA bounds may include unclipped content.
                var pageOrigin = PageScroller.TransformToVisual(RootGrid).TransformPoint(new Windows.Foundation.Point(0, 0));
                var geometry = FormattableString.Invariant($"Synthetic layout: root={RootGrid.ActualWidth:R},{RootGrid.ActualHeight:R}; page={PageScroller.ActualWidth:R},{PageScroller.ActualHeight:R}; viewport={PageScroller.ViewportWidth:R},{PageScroller.ViewportHeight:R}; pageOrigin={pageOrigin.X:R},{pageOrigin.Y:R}; host={PageHost.ActualWidth:R},{PageHost.ActualHeight:R}; table={scroll.ActualWidth:R},{scroll.ActualHeight:R}; tableHeight={scroll.ActualHeight:R}; contentHeight={grid.ActualHeight:R}; tableTop={scroll.TransformToVisual(PageContent).TransformPoint(new Windows.Foundation.Point(0, 0)).Y:R}; pageBottomPadding={PageContent.Padding.Bottom:R}; textScale={_uiSettings.TextScaleFactor:R}; scale={RootGrid.XamlRoot.RasterizationScale:R}");
                if (AutomationProperties.GetName(scroll) != geometry) AutomationProperties.SetName(scroll, geometry);
            }
            scroll.LayoutUpdated += LayoutDiagnostic;
            scroll.Unloaded += (_, _) => scroll.LayoutUpdated -= LayoutDiagnostic;
        }
        Add(scroll);
    }
    private static TextBlock CenteredText(string value, double size, bool bold = false)
    {
        var text = Text(value, size); text.TextAlignment = TextAlignment.Center;
        if (bold) text.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        return text;
    }
    private Border LessonBox(UIElement? content = null) => new() { Child = content, Background = TimetableCardBackground(), CornerRadius = new CornerRadius(10), Margin = new Thickness(3),
        BorderThickness = new Thickness(1), BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"] };
    /// <summary>A day without lessons, orange as on iOS.</summary>
    private Border EventCard(UIElement content)
    {
        var box = LessonBox(content); if (_accessibility.HighContrast) return box;
        var orange = LinkColor("orange");
        box.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(31, orange.R, orange.G, orange.B));
        box.BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(77, orange.R, orange.G, orange.B));
        return box;
    }
    private Microsoft.UI.Xaml.Media.Brush TimetableCardBackground()
    {
        var color = _accessibility.HighContrast ? _uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background)
            : RootGrid.ActualTheme == ElementTheme.Dark ? Windows.UI.Color.FromArgb(255, 50, 50, 50) : Windows.UI.Color.FromArgb(255, 255, 255, 255);
        return new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, color.R, color.G, color.B));
    }
    private Task ChooseClasses() => ChooseClasses(false);
    private async Task ChooseClasses(bool changes)
    {
        var available = changes ? ClassSelection.Candidates.Concat(_model.Preferences.ChangeClasses).Concat(ChangeClassNames()).Distinct().Order().ToArray() : ClassSelection.Candidates.ToArray();
        var selected = (changes ? _model.Preferences.ChangeClasses : _model.Preferences.SelectedClasses).ToHashSet();
        var checks = available.Select(cls =>
        {
            var label = Text(ClassSelection.Display(cls), 16); label.IsTextSelectionEnabled = false;
            return new CheckBox { Content = label, Tag = cls, IsChecked = selected.Contains(cls), MinHeight = 40,
                HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 4, 0, 4) };
        }).ToArray();
        foreach (var check in checks)
        {
            AutomationProperties.SetAutomationId(check, "class-" + (string)check.Tag);
            AutomationProperties.SetName(check, ClassSelection.Display((string)check.Tag));
        }
        var warning = Text(changes ? Tr("変更一覧に表示するクラスを選んでください。時間割とは別に選べます。") : Tr("クラスを1つ選んでください。1年生はホームルームと学科を1つずつ組み合わせて選べます。"));
        if (changes)
        {
            foreach (var check in checks) check.Checked += (_, _) => { if (checks.Count(c => c.IsChecked == true) > 30) { check.IsChecked = false; warning.Text = Tr("選択できるクラスは30件までです。"); } };
        }
        if (!changes)
            foreach (var check in checks) check.Checked += (_, _) =>
            {
                var chosen = (string)check.Tag;
                foreach (var other in checks.Where(c => c != check && c.IsChecked == true && !ClassSelection.Compatible(chosen, (string)c.Tag))) other.IsChecked = false;
            };
        var choices = Panel(warning);
        if (changes) choices.Children.Add(Button(Tr("時間割と同じクラスに戻す"), () => { foreach (var check in checks) check.IsChecked = false; return Task.CompletedTask; }));
        string Group(string cls) => cls is "1_1" or "1_2" or "1_3" ? Tr("1年 ホームルーム") : cls.StartsWith("AI_", StringComparison.Ordinal) ? Tr("専攻科") : cls.Length > 1 && cls[1] == '_' && cls[0] is >= '1' and <= '5' ? Trf($"{cls[0]}年 学科") : Tr("その他");
        foreach (var group in checks.GroupBy(check => Group((string)check.Tag)))
        {
            var heading = Text(group.Key, 18); heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            var groupHeader = Panel(heading);
            if (changes)
            {
                var groupChecks = group.ToArray();
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                actions.Children.Add(Button(Tr("すべて選択"), () =>
                {
                    var count = checks.Count(check => check.IsChecked == true);
                    foreach (var check in groupChecks.Where(check => check.IsChecked != true))
                    { if (count >= 30) { warning.Text = Tr("選択できるクラスは30件までです。"); break; } check.IsChecked = true; count++; }
                    return Task.CompletedTask;
                }, "class-group-select-" + group.Key));
                actions.Children.Add(Button(Tr("すべて解除"), () => { foreach (var check in groupChecks) check.IsChecked = false; return Task.CompletedTask; }, "class-group-clear-" + group.Key));
                groupHeader.Children.Add(actions);
            }
            var groupChoices = new Grid { ColumnSpacing = 12 };
            for (var column = 0; column < 3; column++) groupChoices.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            var position = 0;
            foreach (var check in group)
            {
                if (position % 3 == 0) groupChoices.RowDefinitions.Add(new() { Height = GridLength.Auto });
                Grid.SetColumn(check, position % 3); Grid.SetRow(check, position / 3); groupChoices.Children.Add(check); position++;
            }
            choices.Children.Add(Card(Panel(groupHeader, groupChoices)));
        }
        if (await Dialog(changes ? Tr("変更一覧のクラス") : Tr("時間割のクラス"), choices, Tr("保存"), Tr("キャンセル")) == ContentDialogResult.Primary)
        {
            var values = checks.Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToArray();
            if (!changes && !ClassSelection.IsValid(values)) return;
            await _model.SavePreferencesAsync(current => changes ? current with { ChangeClasses = values } : current with { SelectedClasses = values });
        }
    }
}
