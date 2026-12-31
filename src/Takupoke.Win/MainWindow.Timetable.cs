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
        if (Localization.IsEnglish) { button.Content = FluentIcon(icon); button.Width = 44; button.Height = 44; }
        else button.Content = label;
        button.Foreground = ActionBrush; button.Padding = new Thickness(10); button.IsEnabled = enabled;
        if (!enabled)
        {
            if (Localization.IsEnglish) { button.Opacity = 0; button.IsHitTestVisible = false; AutomationProperties.SetAccessibilityView(button, AccessibilityView.Raw); }
            else button.Visibility = Visibility.Collapsed;
        }
        AutomationProperties.SetName(button, label); ToolTipService.SetToolTip(button, label); return button;
    }
    private static Grid TimetableControlRow(FrameworkElement primary, FrameworkElement secondary, bool adjacent = false)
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
            row.ColumnDefinitions[0].Width = adjacent && !needsStack ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
            row.ColumnDefinitions[1].Width = needsStack ? new GridLength(0) : GridLength.Auto;
            row.ColumnSpacing = needsStack ? 0 : 12; row.RowSpacing = needsStack ? 12 : 0;
            Grid.SetColumn(secondary, needsStack ? 0 : 1); Grid.SetRow(secondary, needsStack ? 1 : 0);
            secondary.HorizontalAlignment = needsStack || adjacent ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        }
        row.Loaded += (_, _) => Reflow(); row.SizeChanged += (_, _) => Reflow();
        return row;
    }
    /// <summary>One line each, as on iOS, so that the lessons stay in view below them.</summary>
    private void AddMissingData(bool changes, bool events)
    {
        var rows = new List<UIElement>();
        if (events) rows.Add(SettingsRow(Tr("学校行事は未取得です。"), () => OpenPage("events"), "missing-events", Tr("学校行事を取得"), icon: "calendar"));
        if (changes) rows.Add(SettingsRow(Tr("時間割変更の解析結果がありません。"), () => OpenPage("material." + MaterialKind.Changes), "missing-changes", Tr("時間割ファイルを開く"), icon: "document"));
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
        navigation.Children.Add(WeekNavigationButton(Tr("前週"), "chevron-left", () => { _model.OpenWeek(start.AddDays(-7)); Render(); }, start > bounds.Lower, "timetable-previous"));
        var current = IconButton(Tr("今週"), "calendar", () => { _model.OpenTodayWeek(); Render(); return Task.CompletedTask; }, "timetable-current");
        current.MinHeight = 44; navigation.Children.Add(current);
        navigation.Children.Add(WeekNavigationButton(Tr("翌週"), "chevron-right", () => { _model.OpenWeek(start.AddDays(7)); Render(); }, start < bounds.Upper, "timetable-next"));
        var weekRow = TimetableControlRow(calendar, navigation);
        var selectedClasses = _model.Preferences.SelectedClasses;
        var parsedClasses = ParsedClasses();
        var classes = SettingsRow(Tr("クラス"), ChooseClasses, "timetable-classes",
            selectedClasses.Length == 0 ? Tr("未選択") : ClassNames(selectedClasses), icon: "people");
        AutomationProperties.SetName(classes, Trf($"クラス：{(selectedClasses.Length == 0 ? Tr("未選択") : ClassNames(selectedClasses))}"));
        var controls = Panel(SettingsSectionTitle(Tr("表示クラス")), classes);
        if (selectedClasses.Any(cls => !parsedClasses.Contains(cls)))
            controls.Children.Add(ScheduleWarning(selectedClasses.Any(parsedClasses.Contains)
                ? Tr("保存したクラスの一部は現在の資料にありません。選択は保持しています。")
                : Tr("保存したクラスは現在の資料にありません。クラスを選び直してください。")));
        var weekTitle = SettingsSectionTitle(Tr("週の時間割"));
        var weekRange = SettingsSectionTitle(DateText.Numeric(start) + DateText.Range + DateText.Numeric(start.AddDays(6)));
        controls.Children.Add(TimetableControlRow(weekTitle, Identified(weekRange, "timetable-week-range")));
        controls.Children.Add(weekRow);
        var displayMenu = new MenuFlyout();
        if (_model.OfflineTest)
        {
            displayMenu.Opened += (_, _) => RecordOfflineDisplayLifecycle(opened: true);
            displayMenu.Closed += (_, _) => RecordOfflineDisplayLifecycle(opened: false);
        }
        var included = PreferenceControl(new ToggleMenuFlyoutItem { Text = Tr("時間割変更を反映"), IsChecked = _model.Preferences.IncludesChanges });
        BindPreferenceToggleMenu(included, current => current.IncludesChanges, (current, enabled) => current with { IncludesChanges = enabled },
            (completed, selected) => RecordOfflineDisplayClick(completed: completed, selected: selected));
        var international = PreferenceControl(new ToggleMenuFlyoutItem { Text = Tr("留学生向けの授業も表示"), IsChecked = _model.Preferences.International });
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
        if (_model.OfflineTest) ObserveWeekHover(displayOptions);
        displayOptions.HorizontalAlignment = HorizontalAlignment.Left;
        var changesLabel = Localization.IsEnglish ? Tr("変更（時間割の切替）") : Tr("変更");
        FrameworkElement layers = LayerButton(changesLabel, _model.Preferences.IncludesChanges, "timetable-layer-changes",
            enabled => _model.SavePreferencesAsync(value => value with { IncludesChanges = enabled }));
        if (_model.PersonalCalendars.Enabled)
            layers = TimetableControlRow(layers, LayerButton(Tr("個人予定"), _model.PersonalCalendars.ShowsInTimetable, "timetable-layer-personal",
                enabled => _model.SavePersonalCalendarsAsync(value => value with { ShowsInTimetable = enabled })), adjacent: true);
        controls.Children.Add(TimetableControlRow(layers, displayOptions));
        Add(controls);
        if (_model.NoticeDay is { } noticeDay)
            Add(Identified(Text(Trf($"通知から表示した日：{DateText.MonthDay(noticeDay)}")), "timetable-update-day"));
        if (_model.NoticeMessage is { } notice)
        {
            var explanation = Text(notice); AutomationProperties.SetAutomationId(explanation, "timetable-notice-message"); Add(Card(explanation));
        }
        AddWeekWarnings(start);
        if (selectedClasses.Length == 0)
            Add(Panel(SettingsDescription(Tr("クラスを設定すると時間割を表示します。")), IconButton(Tr("クラスを選択"), "people", ChooseClasses)));
        else
        {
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
        var ranges = new[] { Tr("今日以降"), Tr("この週"), Tr("全件") };
        var range = PreferenceControl(new RadioButtons { Header = Tr("表示範囲"), MaxColumns = 3, ItemsSource = ranges,
            SelectedIndex = (int)_model.Preferences.ChangeRange, HorizontalAlignment = HorizontalAlignment.Stretch });
        AutomationProperties.SetAutomationId(range, "timetable-change-range");
        AutomationProperties.SetName(range, Tr("表示範囲"));
        var edit = PreferenceEdit((int)_model.Preferences.ChangeRange, (current, value) => current with { ChangeRange = (ChangeRange)value });
        range.SelectionChanged += async (_, _) => { if (range.IsLoaded && range.SelectedIndex is >= 0 and <= 2) await edit(range.SelectedIndex); };
        AddChange(range);
        var selected = (_model.Preferences.ChangeClasses.Length > 0 ? _model.Preferences.ChangeClasses : selectedClasses).ToHashSet();
        AddChange(SettingsRow(Tr("対象クラス"), () => ChooseClasses(changes: true), "timetable-change-classes",
            selected.Count == 0 ? Tr("未選択") : ClassNames(selected), icon: "people"));
        if (_model.Preferences.ChangeClasses.Any(cls => !parsedClasses.Contains(cls))) AddChange(ScheduleWarning(Tr("保存した対象クラスの一部は現在の資料にありません。選択は保持しています。")));
        if (_model.Preferences.ChangeClasses.Length > 0) AddChange(SettingsRow(Tr("時間割設定に戻す"), () => _model.SavePreferencesAsync(current => current with { ChangeClasses = [] }), "timetable-reset-classes", icon: "people"));
        if (!_model.Preferences.IncludesChanges && _model.Data.Changes is null) AddChange(MaterialLink(MaterialKind.Changes, "change-list-source"));
        var changeCount = AddChangeRows(list, selected, start);
        var changeList = new Expander { VerticalAlignment = VerticalAlignment.Top, HorizontalContentAlignment = HorizontalAlignment.Stretch, Header = Tr("時間割変更一覧"), Content = list, HorizontalAlignment = HorizontalAlignment.Stretch, IsExpanded = _changesExpanded };
        AutomationProperties.SetName(changeList, Trf($"時間割変更（{changeCount}件）"));
        AutomationProperties.SetAutomationId(changeList, "timetable-change-list");
        changeList.Expanding += (_, _) => _changesExpanded = true; changeList.Collapsed += (_, _) => _changesExpanded = false; ShowWeekPane(changeList);
    }
    private static void ObserveWeekHover(UIElement button)
    {
        button.PointerEntered += (_, _) => AutomationProperties.SetItemStatus(button, "pointer-over");
        button.PointerExited += (_, _) => AutomationProperties.SetItemStatus(button, "");
    }

    // Offline only. Distinguish missing input from a move routed to another XAML element.
    private void ObserveWeekInput()
    {
        int moves = 0;
        RootGrid.AddHandler(UIElement.PointerMovedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, args) =>
        {
            if (_page != "timetable") return;
            var point = args.GetCurrentPoint(RootGrid).Position;
            var route = new List<string>();
            for (var node = args.OriginalSource as UIElement; node is not null && route.Count < 16;
                 node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node) as UIElement)
            {
                route.Add(node.GetType().Name);
                if (node is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase) break;
            }
            AutomationProperties.SetItemStatus(PageScroller, $"move={++moves}@{point.X},{point.Y} via {string.Join("/", route)}");
        }), true);
    }

    private Button LayerButton(string label, bool enabled, string id, Func<bool, Task> save)
    {
        var caption = Text((enabled ? "✓ " : "") + label);
        caption.IsTextSelectionEnabled = false;
        var button = PreferenceControl(Button(label, () => save(!enabled), id));
        button.Content = caption;
        if (_model.OfflineTest && id == "timetable-layer-changes") ObserveWeekHover(button);
        AutomationProperties.SetName(button, label + Tr("、") + (enabled ? Tr("オン") : Tr("オフ")));
        button.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        button.BorderBrush = ActionBrush;
        if (enabled && !_accessibility.HighContrast)
        {
            var white = Windows.UI.Color.FromArgb(255, 255, 255, 255);
            var black = Windows.UI.Color.FromArgb(255, 0, 0, 0);
            var tint = MainAccentColor();
            while (ContrastRatio(white, tint) < 4.5) tint = CompositeTint(black, tint, 0.04);
            caption.Foreground = button.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(white);
            button.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(tint);
            foreach (var (state, amount) in new[] { ("PointerOver", 0.08), ("Pressed", 0.16) })
            {
                button.Resources["ButtonBackground" + state] = new Microsoft.UI.Xaml.Media.SolidColorBrush(CompositeTint(black, tint, amount));
                button.Resources["ButtonForeground" + state] = caption.Foreground;
            }
        }
        return button;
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
        var timeWidth = WeekClockWidth * scale;
        var layouts = days.Select(day => engine.Layout(day, classes)).ToArray();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(timeWidth) });
        foreach (var layout in layouts) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = WeekLaneWidth * layout.LaneCount * scale });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var allNoClass = days.All(day => engine.FullDayEventTitle(day, classes) is not null);
        // At least 8 periods, and later ones only in a week that has a lesson or change there.
        var periodCount = engine.WeekPeriodCount(start, classes, layouts);
        // The time before, between and after the periods opens only for personal events; its rows have no height otherwise.
        static int RowOf(int period) => period * 2;
        var allRows = periodCount * 2 + 1;
        void AddOpening() => grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0) });
        var secondary = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        var personalDays = PersonalGridDays(days, classes, periodCount, layouts); var personalLayers = new List<Canvas>();
        // Frame membership depends on times, not on the final measured heights.
        // Reserve the title strips before measuring even a long, wrapped lesson.
        var framePadding = new Dictionary<(int Day, int Row), double>();
        if (!allNoClass && _model.PersonalCalendars.ShowsInTimetable
            && _model.PersonalCalendars.ExactStyle == PersonalEventExactStyle.Frame
            && personalDays.Any(day => day.Items.Any(item => item.Minutes is not null)))
        {
            var frames = new PersonalEventGrid(personalDays, Enumerable.Repeat(100 * scale, periodCount).ToArray(), 0, scale * 1.4);
            var origins = frames.RowOrigins.ToList();
            for (var dayIndex = 0; dayIndex < frames.Days.Count; dayIndex++)
                foreach (var box in frames.Days[dayIndex])
                    if (box.Style is PersonalEventBoxStyle.Frame { Index: 0 } frame)
                    {
                        var row = origins.IndexOf(box.Y);
                        framePadding[(dayIndex, row)] = PersonalFramePadding(frame.Count, scale);
                    }
        }
        var lessonGrids = new List<Grid>(); var lessonCards = new List<(Button Button, Grid Cells, double Share, Action<double>? Fit)>();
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
            // The date, the weekday, today and then the events, centered one below the other as on iOS. Today uses the selected accent.
            var header = Panel(CenteredText(DateText.Numeric(day), 16, bold: true), CenteredText(DateText.NumericWeekday(day), 12)); header.Spacing = 2;
            var dayHeader = new Border { Child = header, Background = TimetableCardBackground(), Padding = new Thickness(6), CornerRadius = new CornerRadius(10) };
            if (day == _model.Today)
            {
                header.Children.Add(CenteredText(Tr("今日"), 12, bold: true));
                if (_accessibility.HighContrast) { dayHeader.BorderThickness = new Thickness(1); dayHeader.BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorPrimaryBrush"]; }
                else
                {
                    var color = MainAccentColor();
                    dayHeader.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(36, color.R, color.G, color.B));
                }
            }
            var unread = plan.WeekdayOverrideWarning is not null || classes.Any(cls => engine.MissingDocuments(day, cls).Count > 0);
            var pending = _model.Preferences.IncludesChanges ? engine.PendingTargets(classes, day) : [];
            if (unread || pending.Count > 0)
            {
                var warning = CenteredText("⚠", 15); warning.Foreground = WarningBrush;
                AutomationProperties.SetName(warning, Tr("要確認。詳細は週の時間割の上部にあります"));
                header.Children.Add(Identified(warning, "timetable-warning-" + day.Iso()));
            }
            foreach (var schoolEvent in plan.HeaderEvents(fullDay is not null)) header.Children.Add(CenteredText(DisplayText.FullWidthKana(schoolEvent.Title), 12));
            if (PersonalHeader(day) is { } personalHeader) header.Children.Add(personalHeader);
            var heading = TimetableBorder(dayHeader, "timetable-day-" + day.Iso());
            heading.Margin = new Thickness(3, 0, 3, 6);
            Grid.SetColumn(heading, dayIndex + 1); grid.Children.Add(heading);
            if (fullDay is not null)
            {
                var title = Text(DisplayText.FullWidthKana(fullDay), 14); title.FontWeight = Microsoft.UI.Text.FontWeights.Bold; title.TextAlignment = TextAlignment.Center;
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
                var button = LessonButton(day, place.Card, out var fitCard, showTime: block.StartPeriod != block.EndPeriod || engine.CommonPeriodTime(block.StartPeriod, days, classes) is null, lane: place.Lane, index: index); button.VerticalAlignment = VerticalAlignment.Stretch;
                if (framePadding.TryGetValue((dayIndex, block.StartPeriod - 1), out var topPadding))
                    button.Padding = new Thickness(button.Padding.Left, topPadding, button.Padding.Right, button.Padding.Bottom);
                NamePersonalOverlaps(button, day, place.Card); lessonCards.Add((button, cellGrid, place.Width / layout.LaneCount, fitCard));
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
                var mark = CenteredText(unknown ? "?" : plan.IsNoClass ? "" : "—", 14); mark.Foreground = unknown || _accessibility.HighContrast ? secondary : (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorTertiaryBrush"]; mark.VerticalAlignment = VerticalAlignment.Center;
                if (unknown) AutomationProperties.SetName(mark, Trf($"{DateText.MonthDay(day)}、{period}限、資料の確認が必要です"));
                var empty = plan.IsNoClass ? EventCard(mark, partialDay: true) : LessonBox(mark);
                Grid.SetColumnSpan(empty, edges.Length - 1); Grid.SetRow(empty, RowOf(period) - 1); cellGrid.Children.Add(empty);
            }
            lessonGrids.Add(cellGrid);
            AddDayContent(cellGrid, dayIndex + 1);
        }
        grid.ColumnDefinitions[0].Width = new GridLength(timeWidth);
        double MinimumWidth() => timeWidth + grid.ColumnDefinitions.Skip(1).Sum(column => column.MinWidth);
        _weekGridMinimum = Math.Ceiling(MinimumWidth());
        void FitRows()
        {
            var heights = Enumerable.Repeat(allNoClass ? 12.5 * scale : 100.0 * scale, periodCount).ToArray();
            for (var row = 0; !allNoClass && row < timeLabels.Count; row++)
            {
                // Measure the content without the previous fixed row constraint.
                timeLabels[row].Child.Measure(new Windows.Foundation.Size(Math.Max(1, timeWidth - 24), double.PositiveInfinity));
                heights[row] = Math.Max(heights[row], Math.Ceiling(timeLabels[row].Child.DesiredSize.Height) + 20);
            }
            foreach (var (button, cells, share, fit) in lessonCards)
            {
                var width = cells.ActualWidth * share;
                if (width <= 0) continue;
                fit?.Invoke(Math.Max(1, width - button.Margin.Left - button.Margin.Right - button.Padding.Left - button.Padding.Right - button.BorderThickness.Left - button.BorderThickness.Right - 2));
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
            var minimum = MinimumWidth();
            if (ReferenceEquals(scroll, _timetableScroller) && Math.Ceiling(minimum) != _weekGridMinimum)
            {
                _weekGridMinimum = Math.Ceiling(minimum);
                ResizeWeekPane();
            }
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
    private Border EventCard(UIElement content, bool partialDay = false)
    {
        var box = LessonBox(content); if (_accessibility.HighContrast) return box;
        var orange = Windows.UI.Color.FromArgb(255, 0xEA, 0x58, 0x0C);
        box.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb((byte)(partialDay ? 26 : 31), orange.R, orange.G, orange.B));
        if (!partialDay) box.BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(77, orange.R, orange.G, orange.B));
        return box;
    }
    private Microsoft.UI.Xaml.Media.Brush TimetableCardBackground()
    {
        var color = _accessibility.HighContrast ? _uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background)
            : RootGrid.ActualTheme == ElementTheme.Dark ? Windows.UI.Color.FromArgb(255, 50, 50, 50) : Windows.UI.Color.FromArgb(255, 255, 255, 255);
        return new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, color.R, color.G, color.B));
    }
    private HashSet<string> ParsedClasses() => (_model.Data.Timetable?.Lessons.Select(l => l.ClassName) ?? []).Concat(ChangeClassNames())
        .Concat((_model.Data.Specials ?? []).SelectMany(source => source.CoveredClasses.Concat(source.Lessons.Select(lesson => lesson.ClassName)))).ToHashSet();

    private Task ChooseClasses() => ChooseClasses(false);
    private async Task ChooseClasses(bool changes)
    {
        var inherited = changes && _model.Preferences.ChangeClasses.Length == 0;
        var selected = (changes && !inherited ? _model.Preferences.ChangeClasses : _model.Preferences.SelectedClasses).ToHashSet();
        var timetableClasses = _model.Preferences.SelectedClasses.ToHashSet();
        var available = ClassSelection.Candidates.Concat(selected).Concat(timetableClasses).Distinct();
        if (changes) available = available.Concat(ChangeClassNames()).Distinct().Order();
        var parsed = ParsedClasses();
        string Label(string cls) => selected.Contains(cls) && !parsed.Contains(cls)
            ? Trf($"{ClassSelection.Display(cls)}（保存済み・現在の資料に該当なし）") : ClassSelection.Display(cls);
        var checks = available.Select(cls =>
        {
            var label = Text(Label(cls), 16); label.IsTextSelectionEnabled = false;
            return new CheckBox { Content = label, Tag = cls, IsChecked = selected.Contains(cls), MinHeight = 40,
                HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 4, 0, 4) };
        }).ToArray();
        foreach (var check in checks)
        {
            AutomationProperties.SetAutomationId(check, "class-" + (string)check.Tag);
            AutomationProperties.SetName(check, Label((string)check.Tag));
        }
        var selectionCount = Text("");
        var international = Switch(Tr("留学生向けの授業も表示"), _model.Preferences.International);
        AutomationProperties.SetAutomationId(international, "class-international");
        AutomationProperties.SetName(international, Tr("留学生向けの授業も表示"));
        international.Header = Text(Tr("留学生向けの授業も表示"));
        if (changes)
        {
            AutomationProperties.SetAutomationId(selectionCount, "class-selection-count");
            AutomationProperties.SetLiveSetting(selectionCount, AutomationLiveSetting.Polite);
            void UpdateCount()
            {
                var count = checks.Count(check => check.IsChecked == true);
                selectionCount.Text = Trf($"{count}クラス選択中（上限30クラス）");
                foreach (var check in checks) check.IsEnabled = count < 30 || check.IsChecked == true;
            }
            foreach (var check in checks)
            {
                check.Checked += (_, _) => UpdateCount();
                check.Unchecked += (_, _) => UpdateCount();
            }
            UpdateCount();
        }
        if (!changes)
            foreach (var check in checks) check.Checked += (_, _) =>
            {
                var chosen = (string)check.Tag;
                foreach (var other in checks.Where(c => c != check && c.IsChecked == true && !ClassSelection.Compatible(chosen, (string)c.Tag))) other.IsChecked = false;
            };
        var choices = Panel();
        choices.Children.Add(changes ? selectionCount : international);
        var art = new ComboBox { Header = Tr("芸術の選択科目"), HorizontalAlignment = HorizontalAlignment.Stretch };
        if (!changes)
        {
            AutomationProperties.SetAutomationId(art, "class-art-elective");
            art.ItemsSource = new[] { Tr("未選択"), Tr("音楽"), Tr("美術"), Tr("書道") };
            art.SelectedIndex = Array.IndexOf(ArtElective.Choices.ToArray(), _model.Preferences.ArtElective) + 1;
            var electiveSection = Panel(art, SettingsDescription(Tr("選ぶと、ほかの選択科目だけの授業・試験・返却・変更を表示しません。未選択ではすべて表示します。")));
            void ShowArt() => electiveSection.Visibility = checks.Any(c => c.IsChecked == true && ArtElective.Applies((string)c.Tag))
                ? Visibility.Visible : Visibility.Collapsed;
            foreach (var check in checks)
            {
                check.Checked += (_, _) => ShowArt();
                check.Unchecked += (_, _) => ShowArt();
            }
            ShowArt();
            choices.Children.Add(electiveSection);
        }
        var reset = false;
        if (changes) choices.Children.Add(Button(Tr("時間割と同じクラスに戻す"), () =>
        {
            foreach (var check in checks) check.IsChecked = false;
            foreach (var check in checks) check.IsChecked = timetableClasses.Contains((string)check.Tag);
            reset = true;
            return Task.CompletedTask;
        }));
        string Group(string cls) => ClassSelection.IsHomeroom(cls) ? Tr("1年 ホームルーム") : cls.StartsWith("AI_", StringComparison.Ordinal) ? Tr("専攻科") : cls.Length > 1 && cls[1] == '_' && cls[0] is >= '1' and <= '5' ? Trf($"{cls[0]}年 学科") : Tr("その他");
        foreach (var group in checks.GroupBy(check => Group((string)check.Tag)))
        {
            var heading = Text(group.Key, 18); heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            var groupHeader = Panel(heading);
            if (changes)
            {
                var groupChecks = group.ToArray();
                var select = WrappingButton(Tr("すべて選択"), () =>
                {
                    var count = checks.Count(check => check.IsChecked == true);
                    foreach (var check in groupChecks.Where(check => check.IsChecked != true))
                    { if (count >= 30) break; check.IsChecked = true; count++; }
                    return Task.CompletedTask;
                }, "class-group-select-" + group.Key);
                var clear = WrappingButton(Tr("すべて解除"), () => { foreach (var check in groupChecks) check.IsChecked = false; return Task.CompletedTask; }, "class-group-clear-" + group.Key);
                groupHeader.Children.Add(TimetableControlRow(select, clear, adjacent: true));
            }
            var groupChoices = new Grid { ColumnSpacing = 12 };
            var columns = Math.Clamp((int)(3 / Math.Max(1, _uiSettings.TextScaleFactor)), 1, 3);
            if (group.Any(check => selected.Contains((string)check.Tag) && !parsed.Contains((string)check.Tag))) columns = 1;
            for (var column = 0; column < columns; column++) groupChoices.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            var position = 0;
            foreach (var check in group)
            {
                if (position % columns == 0) groupChoices.RowDefinitions.Add(new() { Height = GridLength.Auto });
                Grid.SetColumn(check, position % columns); Grid.SetRow(check, position / columns); groupChoices.Children.Add(check); position++;
            }
            choices.Children.Add(Card(Panel(groupHeader, groupChoices)));
        }
        if (await Dialog(changes ? Tr("変更一覧のクラス") : Tr("時間割のクラス"), choices, changes ? Tr("適用") : Tr("保存"), Tr("キャンセル")) == ContentDialogResult.Primary)
        {
            var values = checks.Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToArray();
            if (inherited && selected.SetEquals(values)) return;
            if (reset && timetableClasses.SetEquals(values)) values = [];
            if (!changes && !ClassSelection.IsValid(values)) return;
            var showInternational = international.IsOn;
            var elective = art.SelectedIndex > 0 ? ArtElective.Choices[art.SelectedIndex - 1] : "";
            await _model.SavePreferencesAsync(current => changes ? current with { ChangeClasses = values }
                : current with { SelectedClasses = values, International = showInternational, ArtElective = elective });
        }
    }
}
