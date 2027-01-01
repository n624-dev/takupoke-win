using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Takupoke.Core;

namespace Takupoke.Win;

/// <summary>The Learning tab: the syllabus, the links, and one search over both. Without syllabus data it is the links alone, and nothing says so.</summary>
public sealed partial class MainWindow
{
    /// <summary>What a page shows when it opens from another one: the focused control and the scroll position.</summary>
    /// <param name="Open">Whether the control is pressed too, which opens the lesson that was left.</param>
    private sealed record PageArrival(string Page, string Focus, double Offset, bool Open);
    private PageArrival? _arrival;
    private readonly Dictionary<string, double> _leftOffsets = [];
    private AutoSuggestBox? _pageSearch;
    private string _learningQuery = "";

    /// <summary>Goes one page deeper, keeping the selected tab.</summary>
    private Task ShowPage(string page, string focus)
    {
        _leftOffsets[_page] = PageScroller.VerticalOffset;
        return ShowPage(new PageArrival(page, focus, 0, false));
    }
    /// <summary>Returns to where <see cref="ShowPage(string, string)"/> left a page.</summary>
    private Task ReturnToPage(string page, string focus, bool open = false) =>
        ShowPage(new PageArrival(page, focus, _leftOffsets.GetValueOrDefault(page), open));
    private Task ShowPage(PageArrival arrival)
    {
        // With a dialog still open, closing it draws the page.
        _arrival = arrival; _page = arrival.Page; Render();
        return Task.CompletedTask;
    }
    private void BackButton(string id, Func<Task> action) => Add(IconButton(Tr("戻る"), "back", action, id));

    /// <summary>Keeps the controls of the page while the data is updated, so that neither typing nor a choice is interrupted.</summary>
    private void KeepPage(Action refresh)
    {
        var notices = (_model.StorageRecoveryNeeded, _model.PreferencesMessage, _model.PreferencesDamaged);
        _formPage = _page;
        _formRefresh = () =>
        {
            if (notices != (_model.StorageRecoveryNeeded, _model.PreferencesMessage, _model.PreferencesDamaged)) { RebuildForm(); return; }
            var focus = FocusedId();
            refresh();
            if (focus.Length > 0) QueueFocus(focus, quiet: true);
        };
    }
    private string FocusedId() => RootGrid.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is FrameworkElement focused
        ? AutomationProperties.GetAutomationId(focused) : "";
    /// <param name="quiet">Leaves the scroll position alone: the control may have been scrolled out of view.</param>
    private void QueueFocus(string id, bool quiet, bool open = false)
    {
        var page = _page;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_page != page || _dialogOpen || _activePopups.Count > 0 || _model.Locked) return;
            // New controls need to enter the visual tree before accepting focus.
            PageContent.UpdateLayout();
            if ((FindById(PageContent, id) ?? FindById(WeekPane, id) ?? LearningReplacement(id)) is not { } target) return;
            PageScroller.BringIntoViewOnFocusChange = !quiet;
            target.Focus(FocusState.Programmatic);
            if (quiet) DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => PageScroller.BringIntoViewOnFocusChange = true);
            if (open && target is Button { IsEnabled: true } button) new ButtonAutomationPeer(button).Invoke();
        });
    }
    /// <summary>「クラス」 gives way to 「シラバス」 once the class is known, and either can leave 「リンク」 alone.</summary>
    private Control? LearningReplacement(string id) => id is "learning-class" or "learning-syllabus"
        ? FindById(PageContent, "learning-syllabus") ?? FindById(PageContent, "learning-links") : null;

    private AutoSuggestBox AddSearch(string id, string label, string query, Action<string> search)
    {
        var box = Identified(new AutoSuggestBox { Text = query }, id);
        LabelSearch(box, label);
        var epoch = _model.PrivateEpoch; _pageSearch = box;
        box.TextChanged += (sender, _) =>
        {
            // TextChanged can arrive after navigation or replacement of the search box.
            if (!ReferenceEquals(_pageSearch, box) || epoch != _model.PrivateEpoch || sender.Text == query) return;
            query = sender.Text; search(query);
        };
        Add(box);
        return box;
    }
    private static void LabelSearch(AutoSuggestBox box, string label)
    {
        box.PlaceholderText = label; AutomationProperties.SetName(box, label);
    }

    private void BuildLearning()
    {
        TitleText(Tr("学習"), "page-learning");
        string Label() => _model.CurrentSyllabus is null ? Tr("リンクを検索") : Tr("科目・リンクを検索");
        var content = new StackPanel { Spacing = 24 };
        void Fill() { if (!DeferRenderForPopups()) Refill(content, LinkSearch.Normalize(_learningQuery).Length == 0 ? [LearningEntries()] : LearningResults()); }
        var search = AddSearch("learning-search", Label(), _learningQuery, query => { _learningQuery = query; Fill(); });
        Add(content); Fill();
        KeepPage(() => { LabelSearch(search, Label()); Fill(); });
    }

    /// <summary>One large button each, side by side as far as the text and the window leave room, together as wide as the search box.</summary>
    private Grid LearningEntries()
    {
        var buttons = new List<Button>();
        switch (_model.LearningEntrance)
        {
            case LearningEntrance.Syllabus:
                buttons.Add(LearningButton(Tr("シラバス"), "book", OpenSyllabus, "learning-syllabus")); break;
            case LearningEntrance.Classes:
                buttons.Add(LearningClassButton()); break;
        }
        buttons.Add(LearningButton(Tr("リンク"), "link", () =>
        {
            _ = _model.CheckLinkRevisionAsync();
            return ShowPage("links", "back-learning");
        }, "learning-links"));
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        foreach (var button in buttons) grid.Children.Add(button);
        void Arrange(int columns)
        {
            if (grid.ColumnDefinitions.Count == columns) return;
            grid.ColumnDefinitions.Clear(); grid.RowDefinitions.Clear();
            for (var column = 0; column < columns; column++) grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            for (var index = 0; index < buttons.Count; index++)
            {
                if (index % columns == 0) grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
                Grid.SetRow(buttons[index], index / columns); Grid.SetColumn(buttons[index], index % columns);
            }
        }
        var scale = Math.Max(1, _uiSettings.TextScaleFactor);
        int Columns(double width) => scale >= LargeTextScale || width < 320 * scale ? 1 : buttons.Count;
        // The first guess for the width inside the page; SizeChanged brings the real one.
        Arrange(Columns(PageHost.ActualWidth > 0 ? PageHost.ActualWidth - PageContent.Padding.Left - PageContent.Padding.Right : double.PositiveInfinity));
        grid.SizeChanged += (_, args) => Arrange(Columns(args.NewSize.Width));
        return grid;
    }
    /// <summary>From here on texts stand below each other instead of side by side.</summary>
    private const double LargeTextScale = 1.45;

    private Button LearningButton(string label, string icon, Func<Task> action, string id, params UIElement[] details)
    {
        var button = Button(label, action, id);
        button.HorizontalAlignment = HorizontalAlignment.Stretch; button.VerticalAlignment = VerticalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch; button.VerticalContentAlignment = VerticalAlignment.Top;
        button.Padding = new Thickness(12, 22, 12, 22); button.CornerRadius = new CornerRadius(12);
        button.Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"];
        button.BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];
        var symbol = FluentIcon(icon, 32); symbol.Foreground = ActionBrush; symbol.HorizontalAlignment = HorizontalAlignment.Center;
        if (details.Length == 0) details = [CenteredLine(Text(label, 18))];
        var content = Panel([symbol, .. details]); content.Spacing = 10;
        button.Content = content;
        return button;
    }
    private static TextBlock CenteredLine(TextBlock text)
    {
        text.TextAlignment = TextAlignment.Center; text.IsTextSelectionEnabled = false; return text;
    }
    private Button LearningClassButton()
    {
        var selected = _model.Preferences.SelectedClasses;
        var value = selected.Length == 0 ? Tr("未選択") : ClassNames(selected);
        // In one text, the value moves below the name when both do not fit on a line.
        var line = CenteredLine(Text("", 18));
        line.Inlines.Add(new Run { Text = Tr("クラス") }); line.Inlines.Add(new Run { Text = "  " });
        line.Inlines.Add(new Run { Text = value, Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] });
        var name = Trf($"クラス：{value}");
        if (!_model.CurrentSyllabusScope.NeedsAdditionalClass)
            return Named(LearningButton(Tr("クラス"), "people", ChooseClasses, "learning-class", line), name);
        var request = Tr("追加クラスで学科を選んでください");
        return Named(LearningButton(Tr("クラス"), "people", ChooseClasses, "learning-class", line, CenteredLine(SettingsDescription(request))), Trf($"{name}、{request}"));
        static Button Named(Button button, string name) { AutomationProperties.SetName(button, name); return button; }
    }

    private IEnumerable<UIElement> LearningResults()
    {
        var subjects = _model.CurrentSyllabus?.Search(_learningQuery) ?? [];
        var links = _model.Links?.Search(_learningQuery, _model.Preferences.HiddenIds).ToArray() ?? [];
        if (subjects.Count > 0) yield return Panel(SettingsSectionTitle(Tr("科目")), SubjectRows(subjects, showsGrade: true));
        if (links.Length > 0) yield return Panel(SettingsSectionTitle(Tr("リンク")), Card(LinkResults(links)));
        if (subjects.Count == 0 && links.Length == 0) yield return NothingFound();
    }
    private static TextBlock NothingFound() => Identified(SettingsDescription(Tr("見つかりませんでした。")), "search-nothing");
}
