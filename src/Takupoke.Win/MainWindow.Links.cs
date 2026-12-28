using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Takupoke.Core;
using Windows.System;
using Takupoke.Infrastructure.Api;

namespace Takupoke.Win;

public sealed partial class MainWindow
{
    private AutoSuggestBox? _linkSearch;
    private string _linkQuery = "";
    private void BuildLinks()
    {
        TitleText(Tr("一覧"), "page-links");
        var search = new AutoSuggestBox { PlaceholderText = Tr("リンクを検索"), Text = _linkQuery };
        AutomationProperties.SetAutomationId(search, "link-search");
        AutomationProperties.SetName(search, Tr("リンクを検索"));
        var panel = new StackPanel { Spacing = 24 };
        var epoch = _model.PrivateEpoch;
        _linkSearch = search;
        search.TextChanged += (sender, _) =>
        {
            // TextChanged can arrive after navigation or replacement of the search box.
            if (!ReferenceEquals(_linkSearch, search) || epoch != _model.PrivateEpoch) return;
            var query = sender.Text;
            if (_linkQuery == query) return;
            _linkQuery = query; PopulateLinks(panel);
        };
        Add(search);
        Add(WrappingIconButton(Tr("非表示のリンクを管理"), "settings", RestoreHiddenLinks));
        Add(panel); PopulateLinks(panel);
    }
    private void PopulateLinks(StackPanel panel)
    {
        if (DeferRenderForPopups()) return;
        _inlineStatus = null; _statusInView = false;
        panel.Children.Clear();
        string? Error(DataSet kind) => _model.DamagedData.Contains(kind)
            ? Tr("保存したリンクを読み込めません。取得し直してください。") : SharedFailure(kind);
        var errors = new[] { Error(DataSet.Links), Error(DataSet.Campus) }.OfType<string>().Distinct().ToArray();
        Task Retry() => _model.CheckLinkRevisionAsync(force: true);
        if (_model.Links is not { } links)
        {
            if (_model.FetchingLinks)
                panel.Children.Add(Card(Panel(new ProgressBar { IsIndeterminate = true }, Text(Tr("一覧を取得中⋯")))));
            else
            {
                var message = _model.ScheduleReadFailed ? Tr("保存したリンクを読み込めません。取得し直してください。") : string.Join("\n", errors);
                panel.Children.Add(Card(Panel(message.Length == 0 ? SettingsDescription(Tr("一覧はまだ取得されていません。")) : SharedWarning(message),
                    WrappingIconButton(Tr("再試行"), "download", Retry, "links-fetch"))));
            }
            return;
        }
        if (errors.Length > 0)
        {
            var warnings = Panel();
            foreach (var error in errors) warnings.Children.Add(ScheduleWarning(error));
            warnings.Children.Add(WrappingIconButton(Tr("再試行"), "download", Retry, "links-retry"));
            panel.Children.Add(Card(warnings));
        }
        if (LinkSearch.Normalize(_linkQuery).Length > 0)
        {
            panel.Children.Add(SettingsSectionTitle(Tr("検索結果")));
            var results = links.Search(_linkQuery, _model.Preferences.HiddenIds).ToArray();
            panel.Children.Add(results.Length == 0 ? SettingsDescription(Tr("該当するリンクがありません。"))
                : Card(LinkColumns(results.Select(link => LinkButton(link, links.Categories.FirstOrDefault(category => category.Id == link.CategoryId)?.Label)))));
            return;
        }
        var empty = true;
        foreach (var category in links.Categories)
        {
            var items = category.Buttons.Where(i => i.Visible && !_model.Preferences.HiddenIds.Contains(i.Id)).ToArray();
            if (items.Length == 0) continue;
            empty = false;
            panel.Children.Add(Panel(SettingsSectionTitle(category.Label), Card(LinkColumns(items.Select(link => LinkButton(link))))));
        }
        if (empty) panel.Children.Add(SettingsDescription(Tr("表示できるリンクがありません。")));
        if (_model.OutsideSchool && _model.CampusRecord is null)
            panel.Children.Add(SettingsDescription(Tr("学内ネットワークに接続すると、学内限定のリンクも表示されます。")));
    }

    // Keep children in reading and tab order across resizes, including the partial last row.
    private Grid LinkColumns(IEnumerable<FrameworkElement> items)
    {
        var grid = new Grid { ColumnSpacing = 20, RowSpacing = 8 };
        foreach (var item in items) { item.VerticalAlignment = VerticalAlignment.Top; grid.Children.Add(item); }
        void Arrange(int columns)
        {
            if (grid.ColumnDefinitions.Count == columns) return;
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();
            for (var i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            for (var i = 0; i < grid.Children.Count; i++)
            {
                if (i % columns == 0) grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
                Grid.SetRow((FrameworkElement)grid.Children[i], i / columns);
                Grid.SetColumn((FrameworkElement)grid.Children[i], i % columns);
            }
        }
        Arrange(1);
        grid.SizeChanged += (_, args) => Arrange(Math.Clamp((int)(args.NewSize.Width / (300 * Math.Max(1, _uiSettings.TextScaleFactor))), 1, 4));
        return grid;
    }
    private FrameworkElement LinkButton(LinkItem link, string? subtitle = null)
    {
        var favorite = _model.Preferences.FavoriteIds.Contains(link.Id);
        var button = Button(link.Label, () => OpenLink(link), "link-" + link.Id);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.BorderThickness = new Thickness(0);
        button.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        button.Padding = new Thickness(12); button.MinHeight = 64;
        var color = _model.Preferences.LinkColor(link);
        var icon = FluentIcon("link", 20); icon.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255));
        var badge = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(10), Child = icon,
            Background = _accessibility.HighContrast ? (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"] : new SolidColorBrush(LinkColor(color)) };
        if (_accessibility.HighContrast) icon.Foreground = (Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"];
        var row = new Grid { ColumnSpacing = 12 }; row.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.Children.Add(badge);
        var labels = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        var label = Text(link.Label, 16); label.IsTextSelectionEnabled = false; labels.Children.Add(label);
        if (!string.IsNullOrEmpty(link.Note)) { var note = SettingsDescription(link.Note); note.IsTextSelectionEnabled = false; labels.Children.Add(note); }
        if (subtitle is not null) { var category = SettingsDescription(subtitle); category.IsTextSelectionEnabled = false; labels.Children.Add(category); }
        Grid.SetColumn(labels, 1); row.Children.Add(labels);
        if (favorite) { var star = FluentIcon("star-filled", 18); star.VerticalAlignment = VerticalAlignment.Center; if (!_accessibility.HighContrast) star.Foreground = new SolidColorBrush(ReadableTextColor(LinkColor("yellow"), RootGrid.ActualTheme == ElementTheme.Dark)); Grid.SetColumn(star, 2); row.Children.Add(star); }
        button.Content = row; button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetName(button, link.Label + (string.IsNullOrEmpty(link.Note) ? "" : Trf($"、{link.Note}")) + (subtitle is null ? "" : Trf($"、{subtitle}")) + (favorite ? Tr("、お気に入り") : ""));
        var menu = new MenuFlyout();
        void Item(string label, string iconName, Func<Task> action) { var item = new MenuFlyoutItem { Text = label, Icon = FluentIcon(iconName) }; item.Click += async (_, _) => await action(); menu.Items.Add(item); }
        Item(Tr("開く"), "open", () => OpenLink(link));
        if (Uri.TryCreate(link.Href, UriKind.Absolute, out var address) && address.Scheme == "https") Item(_model.Preferences.OpeningMode == LinkOpeningMode.External ? Tr("今回だけアプリ内で開く") : Tr("今回だけ既定のブラウザで開く"), "globe", () => OpenLink(link, true));
        Item(favorite ? Tr("お気に入りを解除") : Tr("お気に入りに追加"), "star", async () =>
        { await _model.SavePreferencesAsync(current => { var ids = current.FavoriteIds.ToHashSet(); if (favorite) ids.Remove(link.Id); else ids.Add(link.Id); return current with { FavoriteIds = ids }; }); });
        Item(Tr("色を変更"), "palette", async () =>
        {
            var choice = new ComboBox { Header = Tr("リンクの色") };
            foreach (var entry in LinkPalette) choice.Items.Add(new ComboBoxItem { Content = entry.Label, Tag = entry.Id });
            choice.SelectedItem = choice.Items.Cast<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == color);
            if (await Dialog(Tr("色を変更"), choice, Tr("保存"), Tr("キャンセル")) == ContentDialogResult.Primary && choice.SelectedItem is ComboBoxItem { Tag: string value })
                await _model.SavePreferencesAsync(current => current with { LinkColors = new Dictionary<string, string>(current.LinkColors) { [link.Id] = value } });
        });
        if (_model.Preferences.LinkColors.ContainsKey(link.Id)) Item(Tr("既定色に戻す"), "palette", async () =>
        { await _model.SavePreferencesAsync(current => { var map = new Dictionary<string, string>(current.LinkColors); map.Remove(link.Id); return current with { LinkColors = map }; }); });
        Item(Tr("非表示"), "dismiss", async () => { await _model.SavePreferencesAsync(current => { var hidden = current.HiddenIds.ToHashSet(); hidden.Add(link.Id); return current with { HiddenIds = hidden }; }); });
        button.ContextFlyout = menu;
        // Keyboard users can open the same context menu with the application key or Shift+F10.
        var more = Button(Trf($"{link.Label}の編集"), () => Task.CompletedTask, "link-menu-" + link.Id);
        more.Content = FluentIcon("more"); more.Flyout = menu; more.MinHeight = more.MinWidth = 40;
        more.Padding = new Thickness(10); more.BorderThickness = new Thickness(0);
        more.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        more.VerticalAlignment = VerticalAlignment.Center;
        ToolTipService.SetToolTip(more, Tr("お気に入り・色・表示を変更"));
        var container = new Grid { ColumnSpacing = 8 };
        container.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        container.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        container.Children.Add(button); Grid.SetColumn(more, 1); container.Children.Add(more);
        RegisterPopupTree(container);
        return container;
    }
    private static (string Id, string Label)[] LinkPalette =>
    [
        ("sky", Tr("スカイ")), ("blue", Tr("ブルー")), ("emerald", Tr("エメラルド")), ("green", Tr("グリーン")),
        ("amber", Tr("アンバー")), ("yellow", Tr("イエロー")), ("orange", Tr("オレンジ")), ("rose", Tr("ローズ")),
        ("red", Tr("レッド")), ("indigo", Tr("インディゴ")), ("purple", Tr("パープル")), ("pink", Tr("ピンク")),
        ("teal", Tr("ティール")), ("slate", Tr("スレート")), ("gray", Tr("グレー"))
    ];
    private Windows.UI.Color LinkColor(string color, bool? darkTheme = null)
    {
        var dark = darkTheme ?? RootGrid.ActualTheme == ElementTheme.Dark;
        var rgb = color switch
        {
            "sky" => 0x14A6E8u, "emerald" => 0x05A36Eu, "amber" => 0xD98008u,
            "rose" => 0xE04061u, "slate" => 0x61708Au,
            "blue" => dark ? 0x0A84FFu : 0x007AFFu, "green" => dark ? 0x30D158u : 0x34C759u,
            "yellow" => dark ? 0xFFD60Au : 0xFFCC00u, "orange" => dark ? 0xFF9F0Au : 0xFF9500u,
            "red" => dark ? 0xFF453Au : 0xFF3B30u, "indigo" => dark ? 0x5E5CE6u : 0x5856D6u,
            "purple" => dark ? 0xBF5AF2u : 0xAF52DEu, "pink" => dark ? 0xFF375Fu : 0xFF2D55u,
            "teal" => dark ? 0x40C8E0u : 0x30B0C7u, _ => 0x8E8E93u
        };
        return Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }
    private async Task RestoreHiddenLinks()
    {
        var original = _model.Preferences.HiddenIds.ToHashSet(); var hidden = original.ToHashSet(); var panel = Panel(SettingsSectionTitle(Tr("再表示")));
        foreach (var link in _model.Links?.Items.Where(i => i.Visible && hidden.Contains(i.Id)) ?? [])
        {
            var label = Text(link.Label); label.IsTextSelectionEnabled = false;
            var checkbox = new CheckBox { Content = label, IsChecked = false };
            AutomationProperties.SetName(checkbox, link.Label);
            checkbox.Checked += (_, _) => hidden.Remove(link.Id);
            checkbox.Unchecked += (_, _) => hidden.Add(link.Id);
            panel.Children.Add(checkbox);
        }
        if (panel.Children.Count == 1) { await Message(Tr("非表示のリンク"), Tr("非表示のリンクはありません。")); return; }
        if (await Dialog(Tr("非表示のリンク"), panel, Tr("保存"), Tr("キャンセル")) == ContentDialogResult.Primary)
            await _model.SavePreferencesAsync(current => { var next = current.HiddenIds.ToHashSet(); next.ExceptWith(original.Except(hidden)); return current with { HiddenIds = next }; });
    }
    private async Task OpenLink(LinkItem link, bool opposite = false)
    {
        if (!LinksPayload.ValidUrl(link.Href)) { await Message(Tr("リンクを開けません"), Tr("リンクの形式を確認できませんでした。")); return; }
        var uri = new Uri(SyllabusLookup.LinkAddress(link, _model.Preferences.SyllabusDepartment, _model.Today.Year));
        var external = _model.Preferences.OpeningMode == LinkOpeningMode.External;
        if (opposite) external = !external;
        if (uri.Scheme != "https" || external)
        { if (!await Launcher.LaunchUriAsync(uri)) await Message(Tr("リンクを開けません"), Tr("このリンクに対応するWindowsアプリが見つかりませんでした。")); }
        else await OpenBrowser(uri, link.Label);
    }
}
