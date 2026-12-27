using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Takupoke.Core;
using Takupoke.Win.ViewModels;
using Color = Windows.UI.Color;

namespace Takupoke.Win;

/// <summary>The user's own events: settings, the day's list, and the boxes over the lessons.</summary>
public sealed partial class MainWindow
{
    private Guid _personalItem;
    private string _personalAddress = "", _personalName = "";
    private string? _personalError;
    private bool _personalAdding;

    // MARK: Colors

    private static Color PersonalColor(PersonalEventColor? value)
    {
        static byte Part(double part) => (byte)Math.Round(Math.Clamp(part, 0, 1) * 255);
        value ??= PersonalCalendar.Rgb(PersonalCalendar.Colors[0].Key)!;
        return Color.FromArgb(255, Part(value.Red), Part(value.Green), Part(value.Blue));
    }
    /// <summary>The line and the opaque fill, so that nothing of a covered lesson shows through, with a text color that stays readable.</summary>
    private (Brush Line, Brush Fill, Brush Text) PersonalBrushes(PersonalEventColor? value)
    {
        if (_accessibility.HighContrast)
        {
            var foreground = new SolidColorBrush(_uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Foreground));
            return (foreground, TimetableCardBackground(), foreground);
        }
        var color = PersonalColor(value); var card = ((SolidColorBrush)TimetableCardBackground()).Color;
        var part = RootGrid.ActualTheme == ElementTheme.Dark ? 0.42 : 0.22;
        byte Mix(byte from, byte to) => (byte)Math.Round(from + (to - from) * part);
        var fill = Color.FromArgb(255, Mix(card.R, color.R), Mix(card.G, color.G), Mix(card.B, color.B));
        return (new SolidColorBrush(color), new SolidColorBrush(fill), new SolidColorBrush(TextOnTint(fill)));
    }
    private Microsoft.UI.Xaml.Shapes.Ellipse PersonalDot(PersonalEventColor? color, double size)
    {
        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = size, Height = size, Fill = PersonalBrushes(color).Line, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAccessibilityView(dot, AccessibilityView.Raw); return dot;
    }

    // MARK: Lists

    private StackPanel PersonalEventRow(PersonalEventItem item, bool dayDetails)
    {
        var title = Identified(Text(item.Event.Title, 16), "personal-event-title"); title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var heading = new Grid { ColumnSpacing = 8 };
        heading.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); heading.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        if (dayDetails) heading.Children.Add(PersonalDot(item.Event.Color, 10));
        else
        {
            var person = FluentIcon("person", 16);
            person.VerticalAlignment = VerticalAlignment.Top;
            person.Margin = new Thickness(0, 4, 0, 0);
            if (!_accessibility.HighContrast) person.Foreground = new SolidColorBrush(ReadableTextColor(LinkColor("teal"), RootGrid.ActualTheme == ElementTheme.Dark));
            heading.Children.Add(person);
        }
        var lines = Panel(title, SettingsDescription(item.Time)); lines.Spacing = 2;
        if (dayDetails && item.Event.Location is { } location) lines.Children.Add(SettingsDescription(location));
        if (dayDetails) lines.Children.Add(SettingsDescription(item.Event.CalendarTitle));
        Grid.SetColumn(lines, 1); heading.Children.Add(lines);
        return Identified(Panel(heading), "personal-event-row");
    }
    private void AddPersonalHome(DateOnly day)
    {
        if (!_model.PersonalCalendars.Active || !_model.PersonalCalendars.ShowsOnHome) return;
        var items = _model.PersonalItems(day); var failed = _model.PersonalFailures.Count > 0;
        if (items.Count == 0 && !failed) return;
        var heading = Identified(SettingsDescription(Tr("個人予定")), "home-personal-heading"); heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var panel = Panel(heading);
        foreach (var item in items) panel.Children.Add(PersonalEventRow(item, dayDetails: false));
        if (failed) panel.Children.Add(PersonalFailureNote());
        Add(Identified(panel, "home-personal-events"));
    }
    private TextBlock PersonalFailureNote() => CountdownWarning(Trf($"{string.Join(Tr("・"), _model.PersonalFailures.Select(calendar => calendar.Name))}を更新できませんでした。前に読み取った予定を表示しています。"));
    /// <summary>Every personal event of one day.</summary>
    private async Task PersonalDay(DateOnly day)
    {
        var items = _model.PersonalItems(day);
        var panel = Panel(items.Count == 0 ? [SettingsDescription(Tr("個人予定はありません。"))] : items.Select(item => (UIElement)PersonalEventRow(item, dayDetails: true)).ToArray());
        panel.Spacing = 16;
        if (_model.PersonalFailures.Count > 0) panel.Children.Add(PersonalFailureNote());
        panel.Children.Insert(0, SettingsSectionTitle(DateText.MonthDayWithWeekday(day)));
        await Dialog(Tr("個人予定"), panel);
    }

    // MARK: Timetable

    /// <summary>What a day shows below its date, together one button. While the layer is off, a timed event follows as a dot and its start.</summary>
    private Button? PersonalHeader(DateOnly day)
    {
        var items = _model.PersonalItems(day);
        var shown = _model.PersonalCalendars.ShowsInTimetable ? items.Where(item => item.Minutes is null).ToArray() : items;
        if (shown.Count == 0) return null;
        var lines = Panel(); lines.Spacing = 3;
        foreach (var item in shown)
        {
            var (line, fill, foreground) = PersonalBrushes(item.Event.Color);
            if (item.Minutes is { } minutes)
            {
                var clock = Text(PersonalEventItem.ShortClock(minutes.Start), 12); clock.IsTextSelectionEnabled = false;
                lines.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { PersonalDot(item.Event.Color, 8), clock } });
                continue;
            }
            var title = Text(item.Event.Title, 12); title.IsTextSelectionEnabled = false; title.MaxLines = 1; title.TextTrimming = TextTrimming.CharacterEllipsis;
            title.Foreground = foreground; title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            lines.Children.Add(new Border { Child = title, Background = fill, BorderBrush = line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1, 6, 1) });
        }
        var button = PersonalButton(day, "personal-events-" + day.Iso(), Trf($"{DateText.MonthDay(day)}の個人予定、{items.Count}件"), lines);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        return button;
    }
    private Button PersonalButton(DateOnly day, string id, string name, UIElement content, Brush? background = null)
    {
        var button = Button(name, () => PersonalDay(day), id);
        background ??= new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        // Pointing at a box must not let the lesson below show through.
        foreach (var state in new[] { "", "PointerOver", "Pressed" }) button.Resources["ButtonBackground" + state] = background;
        button.Content = content; button.Background = background; button.Padding = button.BorderThickness = new Thickness(0); button.CornerRadius = new CornerRadius(5);
        button.MinHeight = button.MinWidth = 0; button.HorizontalContentAlignment = HorizontalAlignment.Stretch; button.VerticalContentAlignment = VerticalAlignment.Stretch;
        return button;
    }

    /// <summary>The events of the shown days with what they are drawn over.</summary>
    private PersonalEventGridDay[] PersonalGridDays(IReadOnlyList<DateOnly> days, IReadOnlyList<string> classes, int periodCount, IReadOnlyList<DayLayout> layouts)
    {
        var engine = _model.Engine;
        return days.Select((day, index) => new PersonalEventGridDay(_model.PersonalItems(day),
            engine.PersonalPeriodTimes(day, days, classes, periodCount),
            layouts[index].Placements.Select(place => new PersonalEventLesson(place.Card.Block.StartPeriod - 1, place.Card.Block.EndPeriod - 1, MinuteRange.From(engine.CardTime(day, place.Card)))).ToArray())).ToArray();
    }
    /// <summary>Adds the events that cover or frame a lesson to its spoken name.</summary>
    private void NamePersonalOverlaps(Button lesson, DateOnly day, DayCard card)
    {
        if (!_model.PersonalCalendars.ShowsInTimetable) return;
        var ranges = card.Blocks.Zip(card.Classes).SelectMany(item => _model.Engine.ActivityMinuteRanges(day, item.Second, item.First)).Select(range => new MinuteRange(range.Start, range.End)).ToArray();
        var titles = _model.PersonalItems(day).Where(item => PersonalEventDay.Overlaps(item, ranges)).Select(item => item.Event.Title).ToArray();
        if (titles.Length > 0) AutomationProperties.SetName(lesson, Trf($"{AutomationProperties.GetName(lesson)}、重なる個人予定、{string.Join(Tr("、"), titles)}"));
    }

    /// <summary>The margin of a lesson card inside its cell.</summary>
    private const double CardMargin = 3, CardRadius = 10;
    private const double PersonalStripHeight = 16;
    // Keep the existing overflow summary for crowded frames instead of growing a row for every event.
    private static double PersonalFramePadding(int count, double scale) =>
        Math.Min(100 * scale, (count * (PersonalStripHeight + 1) + 5) * scale + count * 2);
    private void DrawPersonalBoxes(Canvas canvas, DateOnly day, IReadOnlyList<PersonalEventBox> boxes, double scale)
    {
        canvas.Children.Clear();
        var width = canvas.ActualWidth - CardMargin * 2;
        if (width <= 0) return;
        void Place(FrameworkElement element, double x, double y, double elementWidth, double height)
        {
            element.Width = Math.Max(0, elementWidth); element.Height = Math.Max(0, height);
            Canvas.SetLeft(element, CardMargin + x); Canvas.SetTop(element, y); canvas.Children.Add(element);
        }
        Border Line(Brush brush, double thickness, double inset)
        {
            var line = new Border { BorderBrush = brush, BorderThickness = new Thickness(thickness), CornerRadius = new CornerRadius(Math.Max(0, CardRadius - inset)), IsHitTestVisible = false };
            AutomationProperties.SetAccessibilityView(line, AccessibilityView.Raw); return line;
        }
        for (var number = 0; number < boxes.Count; number++)
        {
            var box = boxes[number]; var (line, fill, foreground) = PersonalBrushes(box.Item.Event.Color);
            var id = "personal-event-box-" + day.Iso() + "-" + number; var name = Trf($"{box.Item.Event.Title}、{box.Item.Time}");
            var top = box.Y + CardMargin; var height = box.Height - CardMargin * 2;
            switch (box.Style)
            {
                case PersonalEventBoxStyle.Outline outline:
                    // In place of the lesson card's own line. The event's start is shown below the date.
                    var border = TimetableBorder(Line(line, 1, outline.Index * 2), "personal-event-outline-" + day.Iso() + "-" + number);
                    Place(border, outline.Index * 2, top + outline.Index * 2, width - outline.Index * 4, height - outline.Index * 4);
                    break;
                case PersonalEventBoxStyle.Frame frame:
                {
                    double thickness = frame.Count > 2 ? 1.5 : 2, step = frame.Count > 2 ? 1.5 : 2.5;
                    // The names lie slightly under the innermost line, so that no gap shows between them.
                    double inset = frame.Index * step, inner = (frame.Count - 1) * step + thickness - 0.5, stripHeight = PersonalStripHeight * scale;
                    // The last strip that fits inside the frame also names the events that have none.
                    var strips = Math.Max(1, (int)((height - inner * 2 + scale) / (stripHeight + scale)));
                    if (frame.Index < strips)
                    {
                        var title = box.Item.Event.Title;
                        if (frame.Index == strips - 1 && frame.Count > strips)
                        {
                            title = string.Join(Tr("、"), boxes.Where(other => other.Y == box.Y && other.Style is PersonalEventBoxStyle.Frame).OrderBy(other => ((PersonalEventBoxStyle.Frame)other.Style).Index)
                                .Skip(frame.Index).Select(other => other.Item.Event.Title));
                            name = Trf($"{title}、{box.Item.Time}");
                        }
                        // Only the name takes clicks; the lesson inside the frame keeps its own.
                        var strip = PersonalButton(day, id, name, PersonalBoxText(title, 12, foreground, 1), fill);
                        strip.CornerRadius = frame.Index == 0 ? new CornerRadius(Math.Max(0, CardRadius - inner), Math.Max(0, CardRadius - inner), 0, 0) : new CornerRadius(0);
                        Place(strip, inner, top + inner + frame.Index * (stripHeight + scale), width - inner * 2, stripHeight);
                    }
                    Place(Line(line, thickness, inset), inset, top + inset, width - inset * 2, height - inset * 2);
                    break;
                }
                case PersonalEventBoxStyle.Filled filled:
                {
                    var lane = width / filled.Lanes;
                    var button = PersonalButton(day, id, name, PersonalBoxContent(box.Item, lane - 8, box.Height - 2, foreground), fill);
                    button.BorderBrush = line; button.BorderThickness = new Thickness(1); button.CornerRadius = new CornerRadius(Math.Min(CardRadius, box.Height / 2));
                    foreach (var state in new[] { "PointerOver", "Pressed" }) button.Resources["ButtonBorderBrush" + state] = line;
                    ToolTipService.SetToolTip(button, box.Item.Event.Title + "\n" + box.Item.Time);
                    Place(button, filled.Lane * lane, box.Y, lane, box.Height);
                    break;
                }
            }
        }
    }
    private static TextBlock PersonalBoxText(string value, double size, Brush foreground, int lines)
    {
        var text = Text(value, size); text.LineHeight = 0; text.IsTextSelectionEnabled = false;
        text.Foreground = foreground; text.TextAlignment = TextAlignment.Center; text.VerticalAlignment = VerticalAlignment.Center; text.MaxLines = lines; text.TextTrimming = TextTrimming.CharacterEllipsis;
        if (lines == 1) text.TextWrapping = TextWrapping.NoWrap;
        return text;
    }
    /// <summary>Nothing when the name does not fit the height, otherwise the name and below it as much of the time as fits.</summary>
    private UIElement PersonalBoxContent(PersonalEventItem item, double width, double height, Brush foreground)
    {
        static Windows.Foundation.Size Measured(TextBlock text, double width) { text.Measure(new(width, double.PositiveInfinity)); return text.DesiredSize; }
        var one = Measured(PersonalBoxText(item.Event.Title, 13, foreground, 1), double.PositiveInfinity).Height;
        var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 3, 0) };
        if (one > height + 0.5 || width <= 0 || item.Minutes is not { } minutes) return content;
        var size = 11d;
        TextBlock Clock(string value)
        {
            var text = PersonalBoxText(value, size, foreground, 1);
            if (!_accessibility.HighContrast) text.Opacity = 0.75;
            return text;
        }
        var start = PersonalEventItem.ShortClock(minutes.Start);
        var whole = Measured(PersonalBoxText(item.Event.Title, 13, foreground, 0), width).Height;
        var natural = Measured(Clock(item.Time), double.PositiveInfinity);
        size *= Math.Clamp(width / Math.Max(1, natural.Width), 0.85, 1);
        string[] time;
        var scaled = Measured(Clock(item.Time), double.PositiveInfinity);
        if (scaled.Width <= width && one + scaled.Height <= height)
            time = [item.Time];
        else
        {
            size = 11;
            var lineHeight = Measured(Clock(start), double.PositiveInfinity).Height;
            bool Fits(string[] lines) => whole + lines.Length * lineHeight <= height && lines.All(line => Measured(Clock(line), double.PositiveInfinity).Width <= width);
            string[] split = [start, DateText.Range, PersonalEventItem.ShortClock(minutes.End)];
            time = !minutes.IsEmpty && Fits(split) ? split : Fits([start]) ? [start] : [];
        }
        var clock = Measured(Clock(start), double.PositiveInfinity).Height;
        var name = PersonalBoxText(item.Event.Title, 13, foreground, Math.Max(1, (int)((height - time.Length * clock) / one))); name.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        content.Children.Add(name);
        foreach (var line in time) content.Children.Add(Clock(line));
        return content;
    }

    // MARK: Settings

    private ToggleSwitch PersonalToggle(string header, bool value, string id, Func<PersonalCalendarSettings, bool, PersonalCalendarSettings> edit)
    {
        var toggle = PreferenceControl(Identified(Switch(header, value), id));
        toggle.Toggled += async (_, _) => { if (toggle.IsLoaded) await _model.SavePersonalCalendarsAsync(settings => edit(settings, toggle.IsOn)); };
        return toggle;
    }
    private void PersonalStatusChanged()
    {
        if (_page is "personal" or "personal.item") Render();
    }
    private void BuildPersonalEvents()
    {
        TitleText(Tr("個人予定"), "page-personal"); BackToSettings();
        if (_model.PersonalMessage is { } message) Add(Card(CountdownWarning(message)));
        if (_model.PersonalStorage == PersonalCalendarStorage.Unavailable)
        {
            Add(Card(Panel(Button(Tr("もう一度読み込む"), _model.RetryPersonalEventsAsync, "personal-retry"), Button(Tr("個人予定の設定を初期化"), async () =>
            {
                if (await Dialog(Tr("個人予定の設定を初期化しますか？"), Text(Tr("登録したカレンダーと表示の設定を、このPCから削除します。元のカレンダーは変わりません。")), Tr("初期化"), Tr("キャンセル")) == ContentDialogResult.Primary)
                    await _model.ResetPersonalEventsAsync();
            }, "personal-reset"))));
            return;
        }
        if (_model.PersonalStorage != PersonalCalendarStorage.Ready) { Add(SettingsDescription(Tr("読み込み中です。"))); return; }
        var settings = _model.PersonalCalendars;
        Add(Card(Panel(PersonalToggle(Tr("カレンダーを表示"), settings.Enabled, "personal-enabled", (current, value) => current with { Enabled = value }),
            SettingsDescription(Tr("オフにすると、読み取った予定をこのPCから削除します。")))));
        if (!settings.Enabled) return;

        Add(SettingsSectionTitle(Tr("表示する場所")));
        Add(Card(Panel(PersonalToggle(Tr("時間割"), settings.ShowsInTimetable, "personal-timetable", (current, value) => current with { ShowsInTimetable = value }),
            PersonalToggle(Tr("ホームの「今日の予定」"), settings.ShowsOnHome, "personal-home", (current, value) => current with { ShowsOnHome = value }))));

        Add(SettingsSectionTitle(Tr("カレンダー")));
        if (settings.Calendars.Count > 0)
            Add(SettingsGroup(settings.Calendars.Select(calendar =>
            {
                var status = _model.PersonalStatus(calendar.Id);
                var state = !calendar.Shown ? Tr("表示しない") : status.Updating ? Tr("更新中") : status.Failure is not null ? Tr("更新できませんでした") : status.UpdatedAt is { } at ? Trf($"{DisplayDateTime(at)}に更新") : Tr("未取得");
                var row = SettingsRow(calendar.Name, () => { _personalItem = calendar.Id; _formPage = null; return OpenPage("personal.item"); }, "personal-calendar-" + calendar.Id.ToString("N"), state, calendar.Source, "calendar",
                    calendar.Shown && status.Failure is not null ? WarningBrush : null);
                var content = (Grid)row.Content; content.Children.RemoveAt(0);
                var dot = PersonalDot(_model.PersonalColor(calendar), 16); if (!calendar.Shown) { dot.Stroke = dot.Fill; dot.StrokeThickness = 2; dot.Fill = null; }
                content.Children.Insert(0, dot);
                return (UIElement)row;
            }).ToArray()));
        else Add(SettingsDescription(Tr("カレンダーは登録されていません。")));
        var add = Panel(WrappingIconButton(Tr("URLで追加"), "link", () => { _personalAddress = _personalName = ""; _personalError = null; _formPage = null; return OpenPage("personal.add"); }, "personal-add-address"),
            WrappingIconButton(Tr("このPCの.icsファイルを追加"), "document", AddPersonalFile, "personal-add-file"));
        if (_personalError is { } error && !_personalAdding) add.Children.Add(CountdownWarning(error));
        if (settings.Active) add.Children.Add(WrappingIconButton(Tr("今すぐ更新"), "refresh", () => { _model.RefreshPersonalEvents(force: true); return Task.CompletedTask; }, "personal-refresh"));
        add.Children.Add(SettingsDescription(Tr("カレンダーは、アプリを使っている間に約15分ごとに読み直します。サービス側で共有用の内容が更新されるまで、変更が反映されないことがあります。")));
        Add(Card(add));

        Add(SettingsSectionTitle(Tr("表示")));
        var style = PreferenceControl(Identified(new ComboBox { ItemsSource = new[] { Tr("枠と名前"), Tr("塗りつぶし") }, SelectedIndex = (int)settings.ExactStyle }, "personal-exact-style"));
        style.SelectionChanged += async (_, _) =>
        { if (style.IsLoaded && style.SelectedIndex is 0 or 1) await _model.SavePersonalCalendarsAsync(current => current with { ExactStyle = (PersonalEventExactStyle)style.SelectedIndex }); };
        Add(Card(Panel(SettingField(Tr("授業とぴったりの予定"), style), SettingsDescription(Tr("授業の始まりから終わりまでと同じ時刻の予定の表示です。")))));
    }
    private async Task AddPersonalFile()
    {
        _personalError = null; _selectingMaterial = true; string? path = null;
        try
        {
            var picker = new FileOpenPicker(AppWindow.Id) { Title = Tr("カレンダーのファイルを選択"), SettingsIdentifier = "takupoke-calendar" };
            picker.FileTypeFilter.Add(".ics");
            path = (await picker.PickSingleFileAsync())?.Path;
        }
        finally { _selectingMaterial = false; }
        if (path is not null) _personalError = path.Length == 0 ? Tr("ファイルの場所を確認できません。") : await _model.AddPersonalFileAsync(path);
        Render();
    }
    private void BuildPersonalAdd()
    {
        TitleText(Tr("カレンダーをURLで追加"), "page-personal-add"); Add(WrappingIconButton(Tr("戻る"), "back", () => { _personalAddress = _personalName = ""; _personalError = null; return OpenPage("personal"); }, "back-personal"));
        var address = Identified(new TextBox { Text = _personalAddress, PlaceholderText = "https://…/basic.ics", IsSpellCheckEnabled = false, MaxLength = CalendarAddress.MaximumLength }, "personal-address");
        var name = Identified(new TextBox { Text = _personalName, PlaceholderText = Tr("空欄ならカレンダーの名前"), IsSpellCheckEnabled = false }, "personal-name");
        void UpdateName()
        {
            _personalName = CalendarAddress.Hide(name.Text, address.Text);
            if (name.Text != _personalName) name.Text = _personalName;
        }
        address.TextChanged += (_, _) => { _personalAddress = address.Text; UpdateName(); };
        name.TextChanged += (_, _) => UpdateName();
        var result = Panel();
        var add = AccentButton(Tr("追加"), async () =>
        {
            if (_personalAdding) return;
            var visit = _pageVersion;
            _personalAdding = true; _personalError = null; _formRefresh?.Invoke();
            string? error;
            try { error = await _model.AddPersonalAddressAsync(_personalAddress, _personalName); }
            finally { _personalAdding = false; }
            if (visit != _pageVersion)
            {
                if (error is not null) _model.ReportWriteFailure(error);
                if (_page == "personal.add") _formRefresh?.Invoke();
                return;
            }
            _personalError = error;
            if (error is null) { _personalAddress = _personalName = ""; _formPage = null; await OpenPage("personal"); }
            else _formRefresh?.Invoke();
        }, "personal-add");
        Add(Card(Panel(SettingField(Tr("カレンダーの共有URL（iCal形式）"), address), SettingField(Tr("名前（任意）"), name), add, result)));
        Add(SettingsSectionTitle(Tr("URLの調べ方")));
        Add(Card(Panel(DataField(Tr("Googleカレンダー"), Tr("パソコンのブラウザで、カレンダーの「設定と共有」→「カレンダーの統合」にある「iCal形式の非公開URL」をコピーします。")),
            DataField("Outlook", Tr("Web版の「設定」→「予定表」→「共有予定表」の「予定表を公開する」で公開し、ICSのリンクをコピーします。")),
            SettingsDescription(Tr("学校や職場のアカウントでは、管理者の設定で使えないことがあります。")))));
        Add(Card(CountdownWarning(Tr("このURLを知っている人は誰でも予定を見られます。ほかの人に渡さないでください。アプリでは暗号化して保存し、追加したあとは表示しません。"))));
        _formPage = _page;
        _formRefresh = () =>
        {
            address.IsEnabled = name.IsEnabled = add.IsEnabled = !_personalAdding && _model.PreferencesReady;
            Refill(result, _personalAdding ? [SettingsDescription(Tr("カレンダーを読み取っています。"))] : _personalError is { } error ? [CountdownWarning(error)] : []);
        };
        _formRefresh();
    }
    private void BuildPersonalItem()
    {
        if (_model.PersonalCalendars.Calendars.FirstOrDefault(item => item.Id == _personalItem) is not { } calendar) { _page = _renderedPage = "personal"; BuildPersonalEvents(); return; }
        TitleText(Tr("カレンダーの設定"), "page-personal-item"); Add(WrappingIconButton(Tr("個人予定に戻る"), "back", () => OpenPage("personal"), "back-personal"));
        var id = calendar.Id; var visit = _pageVersion;
        bool Current() => visit == _pageVersion && _page == "personal.item" && _personalItem == id;
        var shown = Identified(Switch(Tr("このカレンダーを表示"), calendar.Shown), "personal-shown");
        shown.Toggled += async (_, _) => { if (shown.IsLoaded && !await _model.EditPersonalCalendarAsync(id, current => current with { Shown = shown.IsOn }) && Current()) RebuildForm(); };
        var name = Identified(new TextBox { Text = calendar.Name, IsSpellCheckEnabled = false }, "personal-name");
        var save = Button(Tr("名前を保存"), async () =>
        {
            var draft = name.Text;
            var proposed = draft.Trim();
            await _model.EditPersonalCalendarAsync(id, current => current with { Name = proposed });
            if (Current() && name.Text == draft && _model.PersonalCalendars.Calendars.FirstOrDefault(item => item.Id == id) is { } saved)
                name.Text = saved.Name;
        }, "personal-save-name");
        var keys = new List<(string Key, string Label)>();
        if (_model.HasOwnColor(id) || calendar.Color == PersonalCalendar.OwnColor) keys.Add((PersonalCalendar.OwnColor, Tr("カレンダーの色")));
        keys.AddRange(PersonalCalendar.Colors.Select(item => (item.Key, item.Label)));
        var color = Identified(new ComboBox { ItemsSource = keys.Select(item => item.Label).ToArray(), SelectedIndex = keys.FindIndex(item => item.Key == calendar.Color) }, "personal-color");
        color.SelectionChanged += async (_, _) => { if (color.IsLoaded && color.SelectedIndex >= 0 && !await _model.EditPersonalCalendarAsync(id, current => current with { Color = keys[color.SelectedIndex].Key }) && Current()) RebuildForm(); };
        var problem = Panel();
        Add(Card(Panel(shown, SettingField(Tr("名前"), name), save, SettingField(Tr("色"), color), problem)));
        var state = Panel(); Add(Card(state));
        Add(Button(Tr("このカレンダーを削除"), async () =>
        {
            if (await Dialog(Tr("カレンダーを削除しますか？"), Text(Tr("登録と、読み取った予定をこのPCから削除します。元のカレンダーは変わりません。")), Tr("削除"), Tr("キャンセル")) != ContentDialogResult.Primary) return;
            if (await _model.RemovePersonalCalendarAsync(id))
            {
                if (Current()) { _formPage = null; await OpenPage("personal"); }
            }
            else if (!Current() && _model.PersonalMessage is { } failure) _model.ReportWriteFailure(failure);
        }, "personal-remove"));
        _formPage = _page;
        _formRefresh = () =>
        {
            if (_model.PersonalCalendars.Calendars.FirstOrDefault(item => item.Id == id) is not { } current)
            { DispatcherQueue.TryEnqueue(() => { if (Current()) { _formPage = null; Render(); } }); return; }
            save.IsEnabled = PersonalCalendar.ValidName(name.Text.Trim()) && name.Text != current.Name;
            Refill(problem, _model.PersonalMessage is { } message ? [CountdownWarning(message)] : []);
            var status = _model.PersonalStatus(id);
            var rows = new List<UIElement> { DataField(current.Address is not null ? Tr("取得元のサービス") : Tr("ファイル名"), current.Source),
                DataField(Tr("最終更新"), status.UpdatedAt is { } at ? DisplayDateTime(at) : Tr("未取得")) };
            if (status.UpdatedAt is not null) rows.Add(DataField(Tr("予定の件数"), Trf($"{status.Events}件（繰り返しは1件と数えます）")));
            if (status.Unreadable > 0) rows.Add(CountdownWarning(Trf($"{status.Unreadable}件は、日時または繰り返しの形式を読み取れないため、表示していません。")));
            if (status.Updating) rows.Add(SettingsDescription(Tr("更新中です。"))); else if (current.Shown && status.Failure is { } failure) rows.Add(CountdownWarning(failure));
            Refill(state, rows);
        };
        name.TextChanged += (_, _) =>
        {
            var safe = CalendarAddress.Hide(name.Text, calendar.Address);
            if (safe != name.Text) name.Text = safe;
            _formRefresh?.Invoke();
        };
        _formRefresh();
    }
}
