using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Takupoke.Win;

public sealed partial class MainWindow
{
    private sealed record WeekDetail(string Id, string Identity, string Title, Func<StackPanel> Build);
    private WeekDetail? _selectedDetail;
    private ContentDialog? _weekDialog;
    private bool _transferDialog;
    private bool _wideWeek;
    private string? _weekFocus;
    private double _listOffset;
    private double PaneWidth => Math.Clamp(PageColumns.ActualWidth * 0.34, 352, 560);
    private bool CanShowPane => PageColumns.ActualWidth >= 530 + PaneWidth + 120 * (Math.Max(1, _uiSettings.TextScaleFactor) - 1);

    private void ResizeWeekPane()
    {
        if (_page != "timetable") return;
        if (_wideWeek && Math.Abs(WeekPane.Width - PaneWidth) > 0.5) WeekPane.Width = PaneWidth;
        if (_wideWeek == CanShowPane) return;
        if (_weekDialog is { } dialog)
        {
            _weekFocus = "timetable-side-pane-close";
            _transferDialog = true;
            dialog.Hide();
        }
        else DispatcherQueue.TryEnqueue(() => { if (_page == "timetable" && _wideWeek != CanShowPane) Render(); });
    }

    // Rebind only to a matching row of the current snapshot. Never keep a detached view alive.
    private WeekDetail? _reboundDetail;
    private void ResetWeekPane(bool pageChanged)
    {
        if (pageChanged || _model.Locked)
        {
            _selectedDetail = null; _weekFocus = null; _listOffset = 0;
        }
        _reboundDetail = null;
        _wideWeek = _page == "timetable" && CanShowPane;
        WeekPane.Content = null;
        WeekPane.Visibility = _wideWeek ? Visibility.Visible : Visibility.Collapsed;
        if (_wideWeek) WeekPane.Width = PaneWidth;
    }

    private Button WeekDetailButton(string label, WeekDetail detail)
    {
        var button = Button(label, () =>
        {
            if (_wideWeek && _selectedDetail is null) _listOffset = WeekPane.VerticalOffset;
            _selectedDetail = detail;
            _weekFocus = "timetable-side-pane-close";
            Render();
            return Task.CompletedTask;
        }, detail.Id);
        if (_selectedDetail is { } selected && selected.Id == detail.Id && selected.Identity == detail.Identity)
            _reboundDetail = detail;
        return button;
    }

    private void ShowWeekPane(Expander list)
    {
        _selectedDetail = _reboundDetail;
        var detail = _selectedDetail;
        if (!_wideWeek)
        {
            Add(list);
            if (detail is not null)
                DispatcherQueue.TryEnqueue(async () =>
                {
                    if (_wideWeek || !ReferenceEquals(detail, _selectedDetail) || _dialogOpen) return;
                    _transferDialog = false;
                    await Dialog(detail.Title, detail.Build(), configure: dialog =>
                    {
                        _weekDialog = dialog;
                        dialog.Closed += (_, _) =>
                        {
                            _weekDialog = null;
                            if (!_transferDialog) { _weekFocus = detail.Id; _selectedDetail = null; }
                        };
                    });
                });
            return;
        }
        UIElement body = list;
        if (detail is not null)
        {
            var close = Button(Tr("閉じる"), () =>
            {
                _weekFocus = detail.Id; _selectedDetail = null; Render();
                return Task.CompletedTask;
            }, "timetable-side-pane-close");
            var source = FindById(PageContent, detail.Id);
            AutomationProperties.SetHelpText(close, source is null ? detail.Title : AutomationProperties.GetName(source));
            var heading = SettingsSectionTitle(detail.Title);
            AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
            AutomationProperties.SetLiveSetting(heading, AutomationLiveSetting.Polite);
            body = Panel(TimetableControlRow(heading, close), detail.Build());
        }
        RegisterPopupTree(body);
        var offset = _weekFocus is null ? WeekPane.VerticalOffset : detail is null ? _listOffset : 0;
        WeekPane.Content = body;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (ReferenceEquals(WeekPane.Content, body)) WeekPane.ChangeView(null, offset, null, true);
        });
    }
}
