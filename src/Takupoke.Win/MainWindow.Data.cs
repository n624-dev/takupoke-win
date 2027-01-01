using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Materials;
using Takupoke.Win.ViewModels;

namespace Takupoke.Win;

public sealed partial class MainWindow
{
    private Task OpenPage(string page)
    {
        // These detail/help/setup views belong to Settings, including entry from Home.
        Navigation.SelectedItem = Navigation.MenuItems[3];
        if (page == "notifications") _model.TryRegisterNotifications(userRequested: true);
        _page = page; Render();
        if (page is "account" or "setup") _ = _model.CheckLinkRevisionAsync(includeSyllabus: true);
        return Task.CompletedTask;
    }
    private void BackToSettings() => Add(IconButton(Tr("設定に戻る"), "back", () => OpenPage("settings"), "back-settings"));
    private static StackPanel DataField(string label, string value)
    {
        var field = Panel(SettingsDescription(label), Text(value.Length == 0 ? Tr("記載なし") : value)); field.Spacing = 4; return field;
    }
    private static string FileSize(long bytes) => bytes switch
    {
        < 1_000 => Trf($"{bytes:N0}バイト"),
        < 1_000_000 => $"{bytes / 1_000d:0.#} KB",
        < 1_000_000_000 => $"{bytes / 1_000_000d:0.#} MB",
        _ => $"{bytes / 1_000_000_000d:0.#} GB"
    };

    private async Task OpenSavedPdf(MaterialKind kind, bool accepted)
    {
        var epoch = _model.PrivateEpoch;
        try { await ShowPdf(kind, accepted); }
        catch
        {
            if (!_dialogOpen && !_model.Locked && epoch == _model.PrivateEpoch)
                await Message(Tr("保存したPDFを開けませんでした"), Trf($"{FileCheckRun.Title(kind)}を再取得するか、選び直してください。"));
        }
    }
    private TextBlock? AnalysisWarning(MaterialKind kind, int version)
    {
        if (kind == MaterialKind.Timetable && version < 17)
            return ScheduleWarning(Tr("旧版の解析結果には文字順の誤りが含まれる場合があります。保存済みPDFを再解析してください。"));
        return _model.HasCurrentAnalysis(kind) ? null : ScheduleWarning(Tr("前回の解析結果です。現在のファイルを解析してください。"));
    }
    private void BuildMaterialDetails(MaterialKind kind)
    {
        TitleText(AppViewModel.MaterialLabel(kind), "page-material-" + kind);
        Add(IconButton(Tr("時間割ファイルに戻る"), "back", () => OpenPage("materials"), "back-materials"));
        var snapshot = _model.Materials.GetValueOrDefault(kind); var source = snapshot?.Source; var analysis = snapshot?.Analysis;
        if (kind == MaterialKind.Changes) AddChangeYear();
        var separate = analysis is not null && source?.Id != analysis.OriginalId;
        var attempts = Panel(SettingsSectionTitle(Tr("状態")));
        var info = Panel(SettingsSectionTitle(Tr("ファイル情報")));
        var actions = Panel(SettingsSectionTitle(Tr("操作")));
        if (source is not null) attempts.Children.Add(DataField(Tr("ファイル名"), source.OriginalName));
        var state = _model.MaterialState(kind);
        attempts.Children.Add(StatusLabel(state, "material-state-" + kind));
        if (snapshot?.AcquisitionAttempt is { } acquisition)
            info.Children.Add(DataField(Tr("直近の確認"), Trf($"{DisplayDateTime(acquisition.At)}・{(acquisition.Failure is { } reason ? Trf($"失敗しました。{Tr(reason)}") : Tr("確認しました"))}")));
        if (snapshot?.ParseAttempt is { Failure: { } failure } attempt)
        {
            attempts.Children.Add(ScheduleWarning(MaterialSnapshot.ParseReason(failure)));
            if (analysis is not null && kind != MaterialKind.Changes) attempts.Children.Add(SettingsDescription(Tr("保存済みの解析結果は保持しています。")));
            if (kind != MaterialKind.Changes && (failure.StartsWith('P') || failure == "limit"))
                attempts.Children.Add(Identified(DataField(Tr("エラーコード"), attempt.Page is { } page ? Trf($"{failure}（{page}ページ目）") : failure), "pdf-failure-code"));
            info.Children.Add(DataField(Tr("最終解析の試行"), DisplayDateTime(attempt.At)));
        }
        if (source is not null) attempts.Children.Add(MaterialButton(Tr("解析する"), () => _model.ReparseAsync(kind), "reparse-" + kind));
        Add(Card(attempts));
        if (kind != MaterialKind.Changes && source is not null) AddPdfRecoveryEntry(kind, snapshot?.ParseAttempt?.Failure);
        if (source is not null)
        {
            info.Children.Add(DataField(Tr("サイズ"), FileSize(source.ByteCount)));
            info.Children.Add(DataField(Tr("最終取得"), DisplayDateTime(source.AcquiredAt)));
            info.Children.Add(DataField(Tr("最終確認成功"), DisplayDateTime(source.LastCheckedAt)));
            if (source.SourceModifiedAt is { } modified) info.Children.Add(DataField(Tr("元ファイルの更新"), DisplayDateTime(modified)));
        }
        if (info.Children.Count > 1) Add(Card(info));
        if (source is not null)
        {
            actions.Children.Add(MaterialButton(Tr("このファイルの更新を確認"), () => _model.CheckFileAsync(kind), "check-file-" + kind));
            if (_model.SingleFileCheck(kind) is { } check) AddFileCheck(actions, check, "single-file-check");
            if (kind == MaterialKind.Changes) actions.Children.Add(MaterialButton(Tr("内容を確認・修正"), EditChanges, "edit-changes"));
            if (kind != MaterialKind.Changes) actions.Children.Add(WrappingButton(separate ? Tr("選択中のPDFを見る") : Tr("保存済みのPDFを見る"), () => OpenSavedPdf(kind, false), "view-pdf-" + kind));
        }
        actions.Children.Add(MaterialButton(source is null ? Tr("ファイルを選ぶ") : Tr("ファイルを選び直す"), () => SelectMaterial(kind), "select-material-" + kind));
        if ((kind is MaterialKind.Exam or MaterialKind.ExamReturn) && (source is not null || snapshot?.Damaged == true))
            actions.Children.Add(MaterialButton(Tr("選択を解除"), () => RemoveMaterial(kind), "remove-material-" + kind));
        Add(Card(actions));
        var results = Panel(SettingsSectionTitle(Tr("保存済みの解析結果")));
        if (analysis is null)
        {
            results.Children.Add(SettingsDescription(NoAnalysis(kind))); Add(Card(results)); return;
        }
        if (AnalysisWarning(kind, analysis.ParserVersion) is { } warning) results.Children.Add(warning);
        if (_model.UsesRecoveredPdf(kind)) results.Children.Add(Text(Tr("端末内の復旧結果を確認して採用しました。")));
        var count = analysis.Timetable?.Lessons.Count ?? (analysis.Changes is { } changes ? ScheduleChange.SourceRowGroups(changes).Count : null as int?) ?? analysis.Special?.Lessons.Count ?? 0;
        results.Children.Add(DataField(analysis.IsPartial ? Tr("部分解析日時") : Tr("最終解析成功"), DisplayDateTime(analysis.ParsedAt)));
        results.Children.Add(DataField(Tr("解析した資料"), analysis.SourceName));
        results.Children.Add(DataField(Tr("学校年度"), Trf($"{analysis.SchoolYear}年度")));
        if (!analysis.IsPartial || count > 0) results.Children.Add(DataField(analysis.IsPartial ? Tr("確定済みの件数") : Tr("件数"), Trf($"{count}件")));
        if (analysis.UnresolvedChanges is { Count: > 0 } unresolved)
        {
            results.Children.Add(DataField(Tr("確認が残る行"), Trf($"{unresolved.Count}行")));
            results.Children.Add(PendingWarning(unresolved, "material-pending-targets"));
        }
        if (source?.PersonalChanges is { Rows: { } corrections } personal && personal.Year == analysis.SchoolYear && corrections.Digest == source.Digest
            && MaterialCoordinator.AnalysisMatches(analysis, source, kind, analysis.SchoolYear))
        {
            var excluded = corrections.Entries.Where(entry => entry.Edit.Excluded).Select(entry => entry.Row).ToArray();
            void Count(string text, string id) { var label = Text(text); AutomationProperties.SetAutomationId(label, id); results.Children.Add(label); }
            if (corrections.Entries.Any(entry => entry.Edit.DeriveWeekday && !entry.Edit.Excluded))
                results.Children.Add(Text(Tr("曜日は日付から計算しています。")));
            if (corrections.Entries.Any(entry => entry.Edit.DeriveWeekday || entry.Edit.Excluded))
                results.Children.Add(SettingsDescription(Tr("更新後も元の行が同じで、対応を確認できる場合に引き継ぎます。")));
            if (excluded.Length > 0) Count(Trf($"{excluded.Length}行を除外中（{ChangeIssueGroup.DescribeRanges(excluded)}）"), "change-skipped-count");
            if (corrections.Entries.Count > excluded.Length) Count(Trf($"{corrections.Entries.Count - excluded.Length}行に個人修正を反映中"), "change-corrected-count");
        }
        if (analysis.Timetable is { } timetable) results.Children.Add(DataField(Tr("学期"), Tr(timetable.Term ?? "未確認")));
        results.Children.Add(Button(Tr("解析結果を確認"), () => ShowAnalysis(kind), "analysis-" + kind));
        if (kind != MaterialKind.Changes && separate)
            results.Children.Add(WrappingButton(Tr("この解析結果の元PDFを見る"), () => OpenSavedPdf(kind, true), "view-analysis-pdf-" + kind));
        Add(Card(results));
    }
    private void BuildAccountData()
    {
        TitleText(Tr("リンク・シラバス・授業時刻"), "page-account"); BackToSettings();
        AddSharedRows("update-account");
    }

    private string? SharedFailure(DataSet kind)
    {
        var failure = _model.SharedUpdateResults.FirstOrDefault(result => result.Kind == kind)?.Failure
            ?? (_model.RevisionFailures.TryGetValue(kind, out var revisionFailure) ? revisionFailure : (ApiFailure?)null);
        if (failure is not { } value) return null;
        if (kind == DataSet.Syllabus) return Tr("シラバスの科目データを取得できませんでした。");
        if (kind is not (DataSet.Links or DataSet.Campus)) return Tr(new ApiException(value).Message);
        var message = kind == DataSet.Campus ? Tr("学内限定のリンクを取得できませんでした。") : Tr("一覧を取得できませんでした。通信状態を確認して再試行してください。");
        return _model.HasData(kind) ? Trf($"{message} 保存済みの一覧を表示しています。") : message;
    }

    private void AddSharedRows(string actionId)
    {
        void Row(DataSet kind)
        {
            var title = AppViewModel.DataSetTitle(kind);
            var state = kind == DataSet.Links ? _model.LinksStatus : _model.SharedStatus(kind);
            var row = SettingsRow(title, () => SharedDetails(kind), "shared-details-" + kind, state.Title,
                icon: state.NeedsAttention ? "warning" : ToneIcon(state.Tone), tone: ToneBrush(state.Tone), valueId: "shared-status-" + kind);
            AutomationProperties.SetHelpText(row, Tr("詳細を見る"));
            Add(SettingsGroup(row));
        }
        void Heading(string title)
        {
            var heading = SettingsSectionTitle(title);
            AutomationProperties.SetName(heading, title);
            AutomationProperties.SetAccessibilityView(heading, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Control);
            Add(heading);
        }
        Heading(Tr("自動で取得するデータ"));
        Row(DataSet.Links);
        Row(DataSet.Syllabus);
        Add(SettingsDescription(Tr("学内限定のデータは、学内ネットワークに接続しているときに取得します。")));
        Heading(Tr("学校アカウントで取得するデータ"));
        Row(DataSet.Times);
        if (_model.PlatformMessage is { } platformMessage) Add(Card(Panel(SettingsSectionTitle(Tr("認証の準備を確認してください")), Text(platformMessage))));
        Add(OperationButton(_model.TimesRecord is null ? Tr("学校アカウントで取得") : Tr("更新を確認"), _model.UpdateTimesAsync, actionId));
        Add(SettingsDescription(Tr("授業時刻の取得には、学校アカウントでの認証が必要です。")));
        var errors = Panel();
        foreach (var kind in new[] { DataSet.Links, DataSet.Campus, DataSet.Syllabus, DataSet.Times })
        {
            var title = AppViewModel.DataSetTitle(kind);
            if (_model.DamagedData.Contains(kind) && _model.SharedStatus(kind).Detail is { } damaged) errors.Children.Add(DataField(title, damaged));
            if (SharedFailure(kind) is { } failure && failure != _model.SharedUpdateMessage) errors.Children.Add(DataField(title, failure));
        }
        if (_model.SharedUpdateMessage is { } message) errors.Children.Add(Identified(SharedWarning(message), "account-update-error"));
        if (errors.Children.Count > 0) { Add(SettingsSectionTitle(Tr("取得・確認のエラー"))); Add(Card(errors)); }
    }

    private static Grid FieldColumns(TextBlock label, TextBlock value)
    {
        var pair = new Grid { ColumnSpacing = 12 };
        pair.ColumnDefinitions.Add(new() { Width = new GridLength(2, GridUnitType.Star) });
        pair.ColumnDefinitions.Add(new() { Width = new GridLength(3, GridUnitType.Star) });
        value.TextAlignment = TextAlignment.Right;
        pair.Children.Add(label); Grid.SetColumn(value, 1); pair.Children.Add(value);
        return pair;
    }

    private async Task SharedDetails(DataSet kind)
    {
        var state = kind == DataSet.Links ? _model.LinksStatus : _model.SharedStatus(kind);
        var title = Text(state.Title); title.Foreground = ToneBrush(state.Tone);
        var status = Panel(SettingsSectionTitle(Tr("状態")), Identified(title, "shared-detail-status"));
        if (kind != DataSet.Links && _model.RevisionCheckedAt(kind) is { } confirmed) status.Children.Add(DataField(Tr("最終確認成功"), DisplayDateTime(confirmed)));
        if (state.Detail is { } detail && state.NeedsAttention) status.Children.Add(SettingsDescription(detail));
        if (kind != DataSet.Links && SharedFailure(kind) is { } error) status.Children.Add(ScheduleWarning(error));
        var retry = _model.DamagedData.Contains(kind) || _model.ScheduleReadFailed;
        var content = Panel(Card(status));
        if (kind is DataSet.Links or DataSet.Syllabus)
            status.Children.Add(OperationButton(Tr("更新を確認"), () =>
            {
                _activeDialog?.Hide();
                return kind == DataSet.Links ? _model.CheckLinkRevisionAsync(force: true) : _model.RefreshSyllabusAsync();
            }, "refresh-" + kind));
        void Information(DateTimeOffset fetched, int count)
        {
            var info = Panel(SettingsSectionTitle(Tr("取得情報")));
            info.Children.Add(DataField(Tr("最終取得"), DisplayDateTime(fetched)));
            info.Children.Add(DataField(Tr("件数"), Trf($"{count}件")));
            content.Children.Add(Card(info));
        }
        if (kind == DataSet.Times && _model.TimesRecord is { } savedTimes)
        {
            Information(savedTimes.FetchedAt, savedTimes.Data.Days.Sum(day => day.Periods.Count));
            foreach (var day in savedTimes.Data.Days)
            {
                var periods = Panel(SettingsSectionTitle(DateText.Full(day.Date)));
                foreach (var period in day.Periods)
                    periods.Children.Add(FieldColumns(Text(Trf($"{period.Period}限")), Text(DateText.Times(period.Start, period.End))));
                content.Children.Add(Card(periods));
            }
        }
        else if (kind == DataSet.Links)
        {
            void Feed(DataSet feed, string name, SavedLinks? saved)
            {
                var info = Panel(SettingsSectionTitle(name), StatusLabel(_model.SharedStatus(feed)));
                if (saved is not null)
                {
                    info.Children.Add(DataField(Tr("最終取得"), DisplayDateTime(saved.CheckedAt)));
                    info.Children.Add(DataField(Tr("件数"), Trf($"{saved.Payload.Items.Count()}件")));
                }
                if (_model.RevisionCheckedAt(feed) is { } at) info.Children.Add(DataField(Tr("最終確認成功"), DisplayDateTime(at)));
                if (SharedFailure(feed) is { } failure) info.Children.Add(ScheduleWarning(failure));
                if (feed == DataSet.Campus && _model.OutsideSchool) info.Children.Add(SettingsDescription(Tr(new ApiException(ApiFailure.OutsideSchool).Message)));
                content.Children.Add(Card(info));
            }
            Feed(DataSet.Links, Tr("公開リンク"), _model.LinksRecord);
            Feed(DataSet.Campus, Tr("学内限定のリンク"), _model.CampusRecord);
        }
        else if (kind == DataSet.Syllabus && _model.SyllabusRecord is { } syllabus)
        {
            Information(syllabus.FetchedAt, syllabus.Data.Departments.Sum(department => department.Subjects.Count));
            var departments = Panel(SettingsSectionTitle(Tr("学科")));
            foreach (var department in syllabus.Data.Departments)
                departments.Children.Add(FieldColumns(Text(SyllabusLookup.DepartmentName(department.DepartmentId)), Text(Trf($"{department.Subjects.Count}件"))));
            content.Children.Add(Card(departments));
        }
        if (await Dialog(AppViewModel.DataSetTitle(kind), content, retry ? Tr("保存情報を再読み込み") : Tr("閉じる"),
            retry ? Tr("閉じる") : null, dialog => dialog.IsPrimaryButtonEnabled = !retry || !_model.Busy) == ContentDialogResult.Primary && retry)
            await _model.RetryScheduleReadAsync();
    }
    private async Task RemoveMaterial(MaterialKind kind)
    {
        if (await Dialog(Trf($"{AppViewModel.MaterialLabel(kind)}の選択を解除しますか？"),
            Text(Tr("このPCに保存したこの資料のPDF、解析結果、関連する通知を削除します。OneDriveなどの元ファイルは残ります。")), Tr("選択を解除"), Tr("キャンセル")) == ContentDialogResult.Primary)
            await _model.RemoveMaterialAsync(kind);
    }
    private Task EventDetails(int year)
    {
        if (!_model.EventRecords.TryGetValue(year, out var record)) return Message(Tr("学校行事"), Tr("この年度の行事データをまだ取得していません。"));
        var items = record.Payload.Project();
        var period = DateText.Period(new DateOnly(year, 4, 1), new DateOnly(year + 1, 3, 31));
        var info = Panel(DataField(Tr("学校年度"), Trf($"{year}年度")),
            Identified(DataField(Tr("年度の期間"), period), "events-school-year-range"),
            DataField(Tr("件数"), Trf($"{record.Payload.IdentifiedEvents?.Count ?? items.Count}件")));
        if (_model.EventsUpdateFor(year) is { } failure) info.Children.Add(ScheduleWarning(failure));
        AddEventChecks(info, year, record, includeReceived: true);
        var content = Panel(Card(info));
        foreach (var item in items)
            content.Children.Add(Card(Panel(Text(item.Title, 16), SettingsDescription(DateText.Period(item.Date, item.EndDate ?? item.Date)), SettingsDescription(Tr(item.Tag)))));
        return Dialog(Trf($"{year}年度の学校行事"), content);
    }

    private void AddEventTimes(StackPanel panel, SavedEvents saved)
    {
        if (saved.UpdatedAt is { } updated)
            panel.Children.Add(DataField(Tr("行事データの最終更新"), DisplayDateTime(updated)));
        panel.Children.Add(DataField(Tr("行事データの更新確認"), DisplayDateTime(saved.FetchedAt)));
    }

    private void AddEventChecks(StackPanel panel, int year, SavedEvents saved, bool includeReceived)
    {
        AddEventTimes(panel, saved);
        var source = _model.EventsSource(year);
        panel.Children.Add(SettingsDescription(source?.Message ?? Tr("元PDFの更新状況は未確認です。")));
        if (source?.LastSuccessAt is { } at) panel.Children.Add(DataField(Tr("元資料の最終確認"), DisplayDateTime(at)));
        if (includeReceived && source?.ReceivedAt is { } received) panel.Children.Add(DataField(Tr("状態の取得"), DisplayDateTime(received)));
    }
    private bool _savingSetup;
    private void BuildSetup()
    {
        var step = Math.Max(0, _model.Preferences.SetupIndex());
        var visit = _pageVersion;
        TitleText(Tr("初期設定"), "page-setup");
        Add(SettingsDescription(Trf($"手順 {step + 1} / 6")));
        switch (step)
        {
            case 0:
                Add(SettingsSectionTitle(Tr("データの取得")));
                AddSharedRows("setup-account");
                break;
            case 1:
                BuildOneDrive();
                break;
            case 2:
                Add(SettingsSectionTitle(Tr("時間割ファイル")));
                Add(Text(FileInstructions()));
                foreach (var kind in Enum.GetValues<MaterialKind>()) Add(MaterialCard(kind));
                break;
            case 3:
                Add(Card(Panel(SettingsSectionTitle(Tr("クラスを選択")), Text(Tr("1年生は追加クラスも選べます。")),
                    Button(Tr("クラスを選択"), ChooseClasses, "setup-class"),
                    SettingsDescription(_model.Preferences.SelectedClasses.Length == 0 ? Tr("クラスはまだ選択していません。")
                        : string.Join(Tr("・"), _model.Preferences.SelectedClasses.Select(ClassSelection.Display))))));
                break;
            case 4:
                Add(Identified(SettingsSectionTitle(Tr("通知")), "setup-notifications"));
                if (_model.Preferences.NotificationsSetupCompleted) AddNotificationOptions();
                else
                {
                    Add(Text(Tr("時間割変更や試験時間割の更新を通知します。通知の種類は設定で変更できます。")));
                    Add(WrappingButton(Tr("通知をオンにする"), () => _model.SavePreferencesAsync(current => current with
                        { NotificationsSetupCompleted = true, NotifyChanges = true, NotifySpecials = true }), "setup-enable"));
                    Add(SettingsDescription(Tr("通知を使わない場合は、そのまま「次へ」を押してください。")));
                }
                break;
            case 5:
                BuildEventsSettings(setup: true);
                break;
        }
        if (step > 0) Add(Button(Tr("戻る"), () => Move(step - 1), "setup-back"));
        Add(AccentButton(step == 5 ? Tr("はじめる") : Tr("次へ"), () => Move(step + 1), "setup-next"));
        Add(WrappingButton(Tr("あとで設定"), () => Move(6), "setup-later"));

        async Task Move(int target)
        {
            if (_savingSetup || visit != _pageVersion || step != _model.Preferences.SetupIndex()) return;
            _savingSetup = true;
            try
            {
                if (!await _model.SavePreferencesWithResultAsync(p => target == 6 ? p.FinishSetup() : p.AtSetupStep(target))
                    || visit != _pageVersion) return;
                if (target == 6)
                {
                    _page = "home"; Navigation.SelectedItem = Navigation.MenuItems[0]; Render();
                }
                else if (target == 1) _ = _model.CheckLinkRevisionAsync();
            }
            finally { _savingSetup = false; }
        }
    }

    private static string FileInstructions() => Tr("通常時間割のPDFと時間割変更のExcelファイルを選びます。選択後、自動で解析します。試験・返却PDFは任意です。");
    private static string ShortcutInstructions() => Tr("「ドキュメント」のツールバーで「OneDrive へのショートカットの追加」を選びます。見当たらないときは右側の「…」を開きます。");
    private static string DestinationInstructions() => Tr("追加先を聞かれたら「ショートカット」か「マイ ファイル」を選びます。");
    private static string SyncInstructions() => Tr("WindowsのOneDriveに同じ学校アカウントでサインインします。エクスプローラーでOneDriveを開き、追加したフォルダーを右クリックして「このデバイス上で常に保持する」を選び、同期が終わるまで待ちます。");

    private void BuildOneDrive()
    {
        Add(Identified(SettingsSectionTitle(Tr("OneDriveの準備")), "setup-onedrive"));
        var opening = Panel(Text(Tr("1. 学校のファイル一覧を開き、学校アカウントでサインインします。")));
        if (_model.LinksRecord?.Payload.SchoolFileList() is { } link)
            opening.Children.Add(WrappingButton(Tr("学校のファイル一覧を開く"), () => OpenLink(link), "setup-file-list"));
        else if (_model.FetchingLinks) opening.Children.Add(SettingsDescription(Tr("一覧を取得中⋯")));
        else
        {
            opening.Children.Add(ScheduleWarning(Tr("ファイル一覧のリンクを取得できませんでした。")));
            opening.Children.Add(Button(Tr("再試行"), () => _model.CheckLinkRevisionAsync(force: true), "setup-retry"));
        }
        Add(Card(opening));
        Add(Card(Panel(Text(Trf($"2. {ShortcutInstructions()}")),
            SetupFigure((Tr("ドキュメント"), "more", false), (Tr("OneDrive へのショートカットの追加"), "open", true)))));
        Add(Card(Panel(Text(Trf($"3. {DestinationInstructions()}")),
            SetupFigure((Tr("ショートカット"), "open", true), (Tr("マイ ファイル"), "folder", true)))));
        Add(Card(Panel(Text(Trf($"4. {SyncInstructions()}")),
            SetupFigure((Tr("OneDrive"), "folder", false), (Tr("このデバイス上で常に保持する"), "download-circle", true)))));
    }

    // Only the instruction above the picture belongs in the reading order.
    private Border SetupFigure(params (string Label, string Icon, bool Highlight)[] items)
    {
        var rows = Panel();
        rows.Spacing = 4;
        foreach (var (label, icon, highlight) in items)
        {
            var row = new Grid { ColumnSpacing = 10 };
            var more = icon == "more";
            row.ColumnDefinitions.Add(new() { Width = more ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            row.ColumnDefinitions.Add(new() { Width = more ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
            var text = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAccessibilityView(text, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            var glyph = FluentIcon(icon);
            Grid.SetColumn(glyph, more ? 1 : 0);
            Grid.SetColumn(text, more ? 0 : 1);
            row.Children.Add(glyph);
            row.Children.Add(text);
            rows.Children.Add(new Border { Child = row, BorderBrush = ActionBrush, BorderThickness = new Thickness(highlight ? 2 : 0),
                Padding = new Thickness(10, 6, 10, 6), CornerRadius = new CornerRadius(6) });
        }
        return new Border { Child = rows, MaxWidth = 400, HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false };
    }

    private void BuildHelp()
    {
        TitleText(Tr("使い方"), "page-help"); BackToSettings();
        Button Topic(string title, string icon, params (string Heading, string Body)[] sections) =>
            SettingsRow(title, () =>
            {
                var body = Panel();
                foreach (var (heading, text) in sections)
                    body.Children.Add(Card(Panel(Identified(SettingsSectionTitle(heading), heading), Text(text))));
                return Dialog(title, body);
            }, title, icon: icon);

        Add(SettingsGroup(
            Topic(Tr("はじめに"), "numbered",
                (Tr("初期設定"), Tr("「設定」→「初期設定」で次の6つを順に進められます。途中でアプリを終了しても続きから開きます。「あとで設定」で終了できます。")),
                (Tr("1. データを取得する"), Tr("リンク一覧とシラバスは自動で取得します。学内限定のリンクは接続元のIPアドレスで学内と判定されたときに取得し、保存後は学外でも表示します。授業時刻だけは「設定」→「リンク・シラバス・授業時刻」で学校アカウントを使って取得します。科目・教員・教室の正式名称は時間割とシラバスからこのPCで調べます。")),
                (Tr("2. OneDriveを準備する"), string.Join("\n", Tr("学習の「リンク」で「デンパポータル ファイル一覧」を開き、学校アカウントでサインインします。"), ShortcutInstructions(), DestinationInstructions(), SyncInstructions())),
                (Tr("3. 時間割ファイルを選ぶ"), FileInstructions()),
                (Tr("4. クラスを選ぶ"), Tr("「設定」→「クラス」で選びます。1年生は追加クラスと、芸術の選択科目も選べます。留学生向けの授業を見る場合は「留学生向けの授業も表示」をオンにします。")),
                (Tr("5. 通知をオンにする"), Tr("「設定」→「通知・バックグラウンド」で時間割変更や試験・返却の通知をオンにできます。")),
                (Tr("6. 学校行事を取得する"), Tr("「設定」→「学校行事」で年度を確認して取得します。空欄なら現在の学校年度を使います。"))),
            Topic(Tr("時間割を見る"), "calendar",
                (Tr("今日の予定"), Tr("ホームには変更を反映した授業と行事が出ます。「時間割を見る」で今日を含む週を開きます。終了した授業も表示されます。")),
                (Tr("週の時間割"), Tr("前週・翌週やカレンダーで移動できます。授業を選ぶと詳細が開きます。「変更」をオンにすると時間割変更を反映します。変更一覧は「今日以降」「この週」「全件」で絞り込めます。")),
                (Tr("個人予定を重ねる"), Tr("「設定」→「個人予定」で「カレンダーを表示」をオンにし、共有URLか.icsファイルを追加します。場所は日付を開いて確認できます。")),
                (Tr("カウントダウン"), Trf($"「設定」→「カウントダウン」で行事や予定までの日数をホームに表示できます。「試験の自動表示」で次の試験も選べます。\n{CountdownPowerNote}"))),
            Topic(Tr("シラバスを見る"), "book",
                (Tr("学科と学年の科目"), Tr("学習の「シラバス」で、クラスの学科と学年の科目を確認できます。ほかの学年は上の切り替えで選びます。")),
                (Tr("授業から開く"), Tr("時間割やホームの授業を選び、「シラバスを開く」を押すと、その科目を開きます。")),
                (Tr("学科の決まり方"), Tr("学科はクラスから決まります。「設定」→「シラバスの学科」で選んだ学科があれば、そちらを優先します。1年生は追加クラスで学科を選べます。"))),
            Topic(Tr("リンクを使う"), "link",
                (Tr("リンクを開く"), Tr("学習の「リンク」を開き、リンクを押します。検索欄から名前を探せます。")),
                (Tr("リンクの開き方"), Tr("「設定」でアプリ内か既定のブラウザを選びます。リンクの「…」から今回だけ逆の開き方も選べます。アプリ内で開けるのはHTTPSのリンクです。")),
                (Tr("高専Webシラバス"), Tr("「設定」→「シラバスの学科」で入学年度に合う学科を選ぶと、高専Webシラバスをその学科・当年で開きます。選択しなければ元のリンクを開きます。"))),
            Topic(Tr("更新と通知"), "bell",
                (Tr("更新状況を確認"), Tr("「設定」→「ステータス」で資料・配信データ・学校行事・サービスをまとめて確認します。リンク一覧とシラバスは自動で取得します。")),
                (Tr("通知・バックグラウンド"), Tr("今日以降の選択クラスの変更と試験・返却PDFの更新を通知します。初回は通知しません。通知領域に常駐すると閉じた後も15分ごとに確認します。完全終了・電源断・スリープ中は確認しません。")),
                (Tr("4月・10月の切り替え"), Tr("4月1日・10月1日に、このPCの学校ファイル・解析結果・リンク一覧・授業時刻・シラバスを削除します。ファイルを選び直し、授業時刻を再取得してください。個人設定とOneDriveの原本は残ります。"))),
            Topic(Tr("困ったとき"), "question",
                (Tr("ファイルが更新されない"), Tr("OneDriveの同期を確認し、エクスプローラーで資料を開きます。読み取れないときは「時間割ファイル」で選び直してください。")),
                (Tr("解析に失敗する"), Tr("「詳細を見る」でエラーと原本を確認し、「解析する」を押します。前回の正常な結果があれば保持します。")),
                (Tr("時間割変更の日付がおかしい"), Tr("「時間割変更」の詳細で補完年度を確認します。空欄は現在の年度、1〜3月は翌年です。変更したら年度を保存して再解析してください。")),
                (Tr("PDFを復旧する"), Tr("「設定」で「PDFの復旧を使用する」をオンにし、資料の詳細から復旧を始めます。元のPDFと照合し、資料全体の結果を採用するまで時間割は変わりません。")))));
    }
    private void BuildLicenses()
    {
        TitleText(Tr("依存ライブラリのライセンス"), "page-licenses"); Add(IconButton(Tr("このアプリについてに戻る"), "back", () => OpenPage("about"), "back-about"));
        var directory = Path.Combine(AppContext.BaseDirectory, "Licenses");
        string[] files;
        try { files = Directory.GetFiles(directory, "*.txt", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { files = []; }
        if (files.Length == 0) Add(ScheduleWarning(Tr("ライセンス情報を読み取れません。")));
        foreach (var file in files)
        {
            var title = Path.GetFileNameWithoutExtension(file);
            Add(Card(SettingsRow(title, () => ShowProductDocument(title, file, license: true), title, icon: "document")));
        }
        var iconLicense = Path.Combine(AppContext.BaseDirectory, "Assets", "FluentIcons", "LICENSE.txt");
        Add(Card(SettingsRow("Microsoft Fluent System Icons", () => ShowProductDocument("Microsoft Fluent System Icons", iconLicense, license: true), "license-fluent-icons", icon: "palette")));
        Add(Button(Tr("同梱部品の一覧"), () => ShowProductDocument(Tr("同梱部品の一覧"), "THIRD-PARTY-NOTICES.txt", license: true)));
    }
}
