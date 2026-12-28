using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Takupoke.Core;
using Windows.System;

namespace Takupoke.Win;

public sealed partial class MainWindow
{
    /// <summary>The syllabus part of a lesson's details. The details stay open behind the browser window.</summary>
    private void AddSyllabus(StackPanel details, string subject, string className, DateOnly day)
    {
        var panel = Panel(SettingsSectionTitle(Tr("シラバス"))); panel.Spacing = 8; details.Children.Add(panel);
        var failure = Text(Tr("シラバスを開けませんでした。")); failure.Foreground = WarningBrush; failure.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(failure, AutomationLiveSetting.Polite);
        Button? openButton = null;
        async Task Open(Uri url)
        {
            failure.Visibility = Visibility.Collapsed;
            var opened = SyllabusLookup.Allowed(url.OriginalString);
            if (_model.OfflineTest)
            {
                if (opened && openButton is not null) AutomationProperties.SetHelpText(openButton, url.Query);
                return;
            }
            if (opened && _model.Preferences.OpeningMode == LinkOpeningMode.External) opened = await Launcher.LaunchUriAsync(url);
            else if (opened) await OpenBrowser(url, Tr("シラバス"));
            if (!opened) failure.Visibility = Visibility.Visible;
        }
        Button OpenButton(string label, Func<Task> action) { var button = WrappingIconButton(label, "document", action, "syllabus-open"); panel.Children.Add(button); openButton = button; return button; }
        void Note(string text, string id) { var note = SettingsDescription(text); AutomationProperties.SetAutomationId(note, id); panel.Children.Add(note); }
        Func<Task> Leave(string page) => () => { _activeDialog?.Hide(); return OpenPage(page); };
        switch (SyllabusLookup.Destination(subject, className, _model.Preferences.SyllabusDepartment, day.SchoolYear(), _model.SyllabusRecord?.Data))
        {
            case SyllabusDestination.NeedsDepartment:
                Note(Tr("設定の「時間割・学習」で「シラバスの学科」を選ぶと、この授業のシラバスを開けます。"), "syllabus-needs-department");
                panel.Children.Add(WrappingIconButton(Tr("設定を開く"), "settings", Leave("settings"), "syllabus-settings")); break;
            case SyllabusDestination.Subject found: OpenButton(Tr("シラバスを開く"), () => Open(found.Url)); break;
            case SyllabusDestination.Candidates choices:
                var menu = new MenuFlyout();
                menu.Items.Add(Identified(new MenuFlyoutItem { Text = Tr("開く科目を選択"), IsEnabled = false }, "syllabus-choices"));
                var counts = choices.Items.CountBy(choice => choice.Name).ToDictionary();
                foreach (var choice in choices.Items)
                {
                    var title = counts[choice.Name] == 1 ? choice.Name : choice.Label;
                    var item = new MenuFlyoutItem { Text = title };
                    AutomationProperties.SetName(item, title);
                    if (choice.Label != title) ToolTipService.SetToolTip(item, choice.Label);
                    item.Click += async (_, _) => await Open(choice.Url);
                    menu.Items.Add(item);
                }
                var trigger = OpenButton(Tr("シラバスを開く"), () => Task.CompletedTask);
                trigger.Flyout = menu;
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
            case SyllabusDestination.NeedsData missing:
                Note(_model.DamagedData.Contains(Infrastructure.Api.DataSet.Syllabus) ? Tr("保存したシラバスの科目データを読み込めません。取得し直すと、この授業のシラバスを開けます。")
                    : Tr("シラバスの科目データが未取得です。取得すると、この授業のシラバスを開けます。"), "syllabus-needs-data");
                panel.Children.Add(WrappingIconButton(Tr("シラバスの科目データを取得"), "download", Leave("account"), "syllabus-account"));
                OpenButton(Tr("科目一覧を開く"), () => Open(missing.List)); break;
            case SyllabusDestination.SubjectList list:
                OpenButton(Tr("科目一覧を開く"), () => Open(list.Url));
                Note(Tr("この授業に当てはまる科目が見つからないため、学科の科目一覧を開きます。"), "syllabus-subject-list"); break;
        }
        panel.Children.Add(failure);
    }
}
