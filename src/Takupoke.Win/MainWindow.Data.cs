using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Takupoke.Core;
using Takupoke.Infrastructure.Api;
using Takupoke.Infrastructure.Authentication;
using Takupoke.Infrastructure.Materials;
using Takupoke.Infrastructure.Parsing;
using Takupoke.Win.ViewModels;

namespace Takupoke.Win;

public sealed partial class MainWindow
{
    private Task OpenPage(string page)
    {
        // These detail/help/setup views belong to Settings, including entry from Home.
        Navigation.SelectedItem = Navigation.MenuItems[3];
        _page = page; Render(); return Task.CompletedTask;
    }
    private void BackToSettings() => Add(IconButton(Tr("設定に戻る"), "back", () => OpenPage("settings"), "back-settings"));
    private static StackPanel DataField(string label, string value)
    {
        var field = Panel(SettingsDescription(label), Text(value.Length == 0 ? Tr("記載なし") : value)); field.Spacing = 4; return field;
    }
    private static Expander TechnicalDetails(params UIElement[] content) => new()
    {
        Header = Tr("データの識別情報"), HorizontalAlignment = HorizontalAlignment.Stretch, Content = Panel(content)
    };
    private void BuildMaterialDetails(MaterialKind kind)
    {
        TitleText(AppViewModel.MaterialLabel(kind), "page-material-" + kind);
        Add(IconButton(Tr("時間割ファイルに戻る"), "back", () => OpenPage("materials"), "back-materials"));
        var snapshot = _model.Materials.GetValueOrDefault(kind); var source = snapshot?.Source; var analysis = snapshot?.Analysis;
        var attempts = Panel(SettingsSectionTitle(Tr("取得と解析の状況"))); var actions = Panel(SettingsSectionTitle(Tr("操作")));
        if (snapshot?.AcquisitionAttempt is { } acquisition)
            attempts.Children.Add(DataField(Tr("直近の確認"), Trf($"{DisplayDateTime(acquisition.At)}・{(acquisition.Failure is { } reason ? Trf($"失敗しました。{Tr(reason)}") : Tr("確認しました"))}")));
        if (snapshot?.ParseAttempt is { } attempt)
        {
            attempts.Children.Add(DataField(Trf($"最終解析の試行 · {DisplayDateTime(attempt.At)}"), attempt.Failure is { } failure
                ? failure.StartsWith('P') ? Tr(new PdfParseException(failure, attempt.Page, attempt.Cell).Message) : Tr(failure) : Tr("解析済み")));
        }
        if (_model.ReadingFile(kind)) attempts.Children.Add(SettingsDescription(Trf($"{FileCheckRun.Title(kind)}を取得中")));
        if (source is null) attempts.Children.Add(SettingsDescription(Tr("未選択")));
        Add(Card(attempts));
        if (kind != MaterialKind.Changes && source is not null) AddPdfRecoveryEntry(kind, snapshot?.ParseAttempt?.Failure);
        if (source is not null)
            Add(Card(Panel(SettingsSectionTitle(Tr("ファイル情報")), DataField(Tr("ファイル名"), source.OriginalName), DataField(Tr("サイズ"), Trf($"{source.ByteCount:N0}バイト")),
                DataField(Tr("最終取得"), DisplayDateTime(source.AcquiredAt)), DataField(Tr("最終確認成功"), DisplayDateTime(source.LastCheckedAt)),
                DataField(Tr("元ファイルの更新"), source.SourceModifiedAt is { } modified ? DisplayDateTime(modified) : Tr("未確認")))));
        if (source is not null)
        {
            actions.Children.Add(MaterialButton(Tr("このファイルの更新を確認"), () => _model.CheckFileAsync(kind), "check-file-" + kind));
            if (_model.SingleFileCheck(kind) is { } check) AddFileCheck(actions, check, "single-file-check");
            if (kind == MaterialKind.Changes) actions.Children.Add(MaterialButton(Tr("内容を確認・修正"), EditChanges, "edit-changes"));
            actions.Children.Add(MaterialButton(Tr("保存した原本を再解析"), () => _model.ReparseAsync(kind), "reparse-" + kind));
            if (kind != MaterialKind.Changes) actions.Children.Add(Button(Tr("保存済みのPDFを見る"), () => ShowPdf(kind, false), "view-pdf-" + kind));
        }
        actions.Children.Add(MaterialButton(source is null ? Tr("資料を選択") : Tr("資料を選び直す"), () => SelectMaterial(kind), "select-material-" + kind));
        if ((kind is MaterialKind.Exam or MaterialKind.ExamReturn) && (source is not null || snapshot?.Damaged == true))
            actions.Children.Add(MaterialButton(Tr("選択を解除"), () => RemoveMaterial(kind), "remove-material-" + kind));
        Add(Card(actions));
        var results = Panel(SettingsSectionTitle(Tr("保存済みの解析結果")));
        if (analysis is null)
        {
            results.Children.Add(SettingsDescription(Tr("未解析"))); Add(Card(results)); return;
        }
        if (!_model.HasCurrentAnalysis(kind))
            results.Children.Add(SettingsDescription(Tr("前回の正常な解析結果を表示しています。選択中の原本と異なる場合があります。")));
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
            if (excluded.Length > 0) Count(Trf($"{excluded.Length}行を除外中（{ChangeIssueGroup.DescribeRanges(excluded)}）"), "change-skipped-count");
            if (corrections.Entries.Count > excluded.Length) Count(Trf($"{corrections.Entries.Count - excluded.Length}行に個人修正を反映中"), "change-corrected-count");
        }
        if (analysis.Timetable is { } timetable) results.Children.Add(DataField(Tr("学期"), Tr(timetable.Term ?? "未確認")));
        if (analysis.Special is { } special)
        {
            results.Children.Add(DataField(Tr("対象日"), string.Join(Tr("・"), special.CoveredDates)));
            results.Children.Add(DataField(Tr("対象クラス"), string.Join(Tr("・"), special.CoveredClasses.Select(ClassSelection.Display))));
        }
        results.Children.Add(Button(Tr("解析結果を確認"), () => ShowAnalysis(kind), "analysis-" + kind));
        if (kind != MaterialKind.Changes && source?.Id != analysis.OriginalId) results.Children.Add(Button(Tr("正常結果に対応する保存PDFを見る"), () => ShowPdf(kind, true)));
        results.Children.Add(TechnicalDetails(DataField(Tr("解析版"), analysis.ParserVersion.ToString())));
        Add(Card(results));
    }
    private readonly HashSet<DataSet> _selectedData = [.. Enum.GetValues<DataSet>()];
    private void BuildAccountData()
    {
        TitleText(Tr("リンク・名称・授業時刻"), "page-account"); BackToSettings();
        AddSharedSelection("update-account");
        AddSharedRows();
    }
    private void AddSharedSelection(string actionId)
    {
        if (_model.PlatformMessage is { } platformMessage) Add(Card(Panel(SettingsSectionTitle(Tr("認証の準備を確認してください")), Text(platformMessage))));
        var note = SettingsDescription("");
        var update = OperationButton(Enum.GetValues<DataSet>().All(_model.HasData) ? Tr("更新を確認") : Tr("学校アカウントで取得"), () => _model.UpdateSharedAsync(_selectedData.ToArray()), actionId);
        var caption = Text(AutomationProperties.GetName(update)); caption.IsTextSelectionEnabled = false;
        update.Content = caption;
        void Selected()
        {
            update.IsEnabled = !_model.Busy && _model.PreferencesReady && _selectedData.Count > 0;
            note.Visibility = _selectedData.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            note.Text = OidcClient.PermitsSchoolNetwork(_selectedData) ? Tr("リンク一覧・シラバスだけ取得します。学内ネットワークではMicrosoft認証を省略できます。")
                : Tr("名称データ・授業時刻には学校アカウントでの認証が必要です。選択したデータを1回の認証で取得します。");
        }
        var choice = Panel(SettingsSectionTitle(Tr("取得するデータ")));
        foreach (var kind in Enum.GetValues<DataSet>())
        {
            var check = OperationControl(new CheckBox { Content = AppViewModel.DataSetTitle(kind), IsChecked = _selectedData.Contains(kind) });
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(check, "select-data-" + kind);
            check.Checked += (_, _) => { _selectedData.Add(kind); Selected(); }; check.Unchecked += (_, _) => { _selectedData.Remove(kind); Selected(); };
            choice.Children.Add(check);
        }
        Selected(); choice.Children.Add(note); choice.Children.Add(update); Add(Card(choice));
    }

    private string? SharedFailure(DataSet kind)
    {
        var failure = _model.SharedUpdateResults.FirstOrDefault(result => result.Kind == kind)?.Failure
            ?? (_model.RevisionFailures.TryGetValue(kind, out var revisionFailure) ? revisionFailure : (ApiFailure?)null);
        return failure is { } value ? Tr(new ApiException(value).Message)
            : kind == DataSet.Links ? _model.LinksRequestFailure : null;
    }

    private void AddSharedRows()
    {
        Add(SettingsSectionTitle(Tr("データ")));
        var errors = Panel();
        foreach (var kind in Enum.GetValues<DataSet>())
        {
            var title = AppViewModel.DataSetTitle(kind);
            var state = _model.SharedStatus(kind);
            var row = SettingsRow(title, () => SharedDetails(kind), "shared-details-" + kind, state.Title,
                icon: state.NeedsAttention ? "warning" : ToneIcon(state.Tone), tone: ToneBrush(state.Tone), valueId: "shared-status-" + kind);
            AutomationProperties.SetHelpText(row, Tr("詳細を見る"));
            Add(SettingsGroup(row));
            if (_model.DamagedData.Contains(kind) && state.Detail is { } damaged) errors.Children.Add(DataField(title, damaged));
            if (SharedFailure(kind) is { } failure && failure != _model.SharedUpdateMessage) errors.Children.Add(DataField(title, failure));
        }
        if (_model.SharedUpdateMessage is { } message) errors.Children.Add(Identified(ScheduleWarning(message), "account-update-error"));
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
        var state = _model.SharedStatus(kind);
        var title = Text(state.Title); title.Foreground = ToneBrush(state.Tone);
        var status = Panel(SettingsSectionTitle(Tr("状態")), Identified(title, "shared-detail-status"));
        if (_model.RevisionCheckedAt(kind) is { } confirmed) status.Children.Add(DataField(Tr("最終確認成功"), DisplayDateTime(confirmed)));
        if (state.Detail is { } detail && state.NeedsAttention) status.Children.Add(SettingsDescription(detail));
        if (SharedFailure(kind) is { } error) status.Children.Add(ScheduleWarning(error));
        var retry = _model.DamagedData.Contains(kind) || _model.ScheduleReadFailed;
        var content = Panel(Card(status));
        void Information(DateTimeOffset fetched, int count, string? version = null)
        {
            var info = Panel(SettingsSectionTitle(Tr("取得情報")));
            if (version is not null) info.Children.Add(DataField(Tr("バージョン"), version));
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
        else if (kind == DataSet.Links && _model.LinksRecord is { } links)
            Information(links.CheckedAt, links.Payload.Items.Count());
        else if (kind == DataSet.Mapping && _model.MappingRecord is { } mapping)
            Information(mapping.FetchedAt, mapping.Rules.Subjects.Count + mapping.Rules.Teachers.Count + mapping.Rules.Rooms.Count
                + (mapping.Rules.TeacherContexts?.Count ?? 0), mapping.Version);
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
        AddEventChecks(info, year, record, includeReceived: true);
        var content = Panel(Card(info));
        foreach (var item in items)
            content.Children.Add(Card(Panel(Text(item.Title, 16), SettingsDescription(DateText.Period(item.Date, item.EndDate ?? item.Date)), SettingsDescription(Tr(item.Tag)))));
        return Dialog(Trf($"{year}年度の学校行事"), content);
    }

    private void AddEventChecks(StackPanel panel, int year, SavedEvents saved, bool includeReceived)
    {
        // The Windows cache refreshes FetchedAt even on HTTP 304. It records the
        // successful check, not a separate time of the last content change.
        panel.Children.Add(DataField(Tr("行事データの更新確認"), DisplayDateTime(saved.FetchedAt)));
        var source = _model.EventsSource(year);
        panel.Children.Add(SettingsDescription(source?.Message ?? Tr("元PDFの更新状況は未確認です。")));
        if (source?.LastSuccessAt is { } at) panel.Children.Add(DataField(Tr("元資料の最終確認"), DisplayDateTime(at)));
        if (includeReceived && source?.ReceivedAt is { } received) panel.Children.Add(DataField(Tr("状態の取得"), DisplayDateTime(received)));
    }
    private int _setupStep;
    private void BuildSetup()
    {
        TitleText(Tr("初期設定"), "page-setup"); Add(SettingsDescription(Trf($"手順 {_setupStep + 1} / 3")));
        if (_setupStep == 0)
        {
            AddSharedSelection("setup-account");
            AddSharedRows();
        }
        else if (_setupStep == 1)
        {
            Add(SettingsSectionTitle(Tr("時間割ファイルと学校行事")));
            Add(Text(Tr("通常時間割のPDFと時間割変更のExcelファイルを選びます。選択後、自動で解析します。試験・返却PDFは任意です。")));
            Add(Button(Tr("OneDriveの準備"), () => Message(Tr("OneDriveの準備"), GettingStarted()), "setup-onedrive"));
            foreach (var kind in Enum.GetValues<MaterialKind>()) Add(MaterialCard(kind));
            Add(OperationButton(Tr("今年度の学校行事を取得"), () => _model.FetchEventsAsync(_model.Today.SchoolYear()), "setup-events"));
        }
        else
        {
            Add(Card(Panel(SettingsSectionTitle(Tr("クラスを選択")), Text(Tr("1年生は追加クラスも選べます。")), Button(Tr("クラスを選択"), ChooseClasses, "setup-class"), SettingsDescription(_model.Preferences.SelectedClasses.Length == 0 ? Tr("クラスはまだ選択していません。") : string.Join(Tr("・"), _model.Preferences.SelectedClasses.Select(ClassSelection.Display))))));
        }
        if (_setupStep > 0) Add(Button(Tr("戻る"), () => { _setupStep--; Render(); return Task.CompletedTask; }, "setup-back"));
        Add(AccentButton(_setupStep == 2 ? Tr("はじめる") : Tr("次へ"), async () =>
        {
            if (_setupStep < 2) { _setupStep++; Render(); return; }
            var visit = _pageVersion;
            if (!_model.Preferences.NotificationsSetupCompleted)
            {
                var allow = await Dialog(Tr("更新の通知"), Text(Tr("時間割変更や試験時間割の更新を通知します。通知の種類は設定で変更できます。")), Tr("通知を有効にする"), Tr("今は有効にしない"));
                await _model.SavePreferencesAsync(current => current with { NotificationsSetupCompleted = true, NotifyChanges = allow == ContentDialogResult.Primary, NotifySpecials = allow == ContentDialogResult.Primary });
            }
            await FinishSetup(visit);
        }, "setup-next"));
        Add(Button(Tr("あとで設定"), () => FinishSetup(_pageVersion), "setup-later"));
    }
    private async Task FinishSetup(long visit)
    {
        await _model.SavePreferencesAsync(current => current with { SetupCompleted = true });
        if (visit != _pageVersion || _page != "setup") return;
        _page = "home"; Navigation.SelectedItem = Navigation.MenuItems[0]; Render();
    }
    private static string GettingStarted() => Tr("1. OneDriveの同期フォルダーで資料を開けることを確認します。「このデバイス上で常に保持する」でオフラインでも原本を利用できます。\n2. 設定から学校アカウントでリンク・名称・授業時刻・シラバスを取得します。\n3. 通常時間割PDFと時間割変更XLSXを選びます。試験・返却PDFは必要なときに選びます。\n4. 学校行事の年度を確認して取得します。\n5. クラスを選びます。");
    private void BuildHelp()
    {
        TitleText(Tr("使い方"), "page-help"); BackToSettings();
        var topics = new (string Title, string Body)[]
        {
            (Tr("はじめに"), GettingStarted()),
            (Tr("時間割を見る"), Tr("ホームには今日の授業と行事を表示します。「時間割を見る」で今日を含む週へ移動します。ホームは常に変更込みです。\n時間割は前週・翌週・カレンダーで移動できます。授業を選ぶと詳細が開きます。連続授業はまとめ、重なる授業は並べます。\n変更一覧は今日以降・この週・全件で絞り込めます。一覧専用のクラスを選ぶこともできます。")),
            (Tr("カウントダウン"), Trf($"設定の「カウントダウン」で、学校行事または自分で入力した予定までの日数をホームに表示できます。「試験の自動表示」では、次の試験期間または選択クラスの次の試験日を自動で選びます。\n進捗の起点日と通知の日時は予定ごとに設定できます。\n{CountdownPowerNote}\n学校行事の通知は、配信元と元PDFの一致を24時間以内に確認できている間だけ予約します。")),
            (Tr("個人予定を重ねる"), Trf($"1. 設定の「個人予定」で「カレンダーを表示」をオンにします。\n2. GoogleカレンダーやOutlookの共有URL（iCal形式）か、このPCの.icsファイルを追加します。\n時刻のある予定は、始まりから終わりまでの位置に授業の上へ重ねます。授業の始まりと終わりにちょうど合う予定は、授業を隠さないように枠で囲みます。終日の予定は日付の下に出ます。予定を選ぶと、その日の予定をすべて確認できます。\n時間割の「表示設定」で重ね表示を切り替えられます。ホームにも出すときは「ホームの『今日の予定』」をオンにします。\n{PersonalNote}")),
            (Tr("リンクを使う"), Tr("一覧の検索はかな・ローマ字にも対応します。\n各リンクの「…」から、お気に入り・アイコンの色・非表示・今回だけ別の開き方を選べます。右クリックやShift+F10でも同じメニューを開けます。お気に入りはホームに表示します。\n非表示のリンクを管理する画面から再表示できます。設定でアプリ内・外部ブラウザを選べます。")),
            (Tr("シラバスを開く"), Tr("1. 設定の「シラバスの学科」で、入学年度に合う学科を選びます。\n2. 設定の「リンク・名称・授業時刻」で、学校アカウントからデータを取得します。\n3. 通常授業の詳細で「シラバスを開く」を押します。選択科目がまとめて書かれている授業では、開く科目を選びます。当てはまる科目がない場合は、学科の科目一覧を開きます。\n一覧の「高専Webシラバス」も、選んだ学科の今年のページを直接開きます。学科を選んでいない場合は元のリンクを開きます。")),
            (Tr("更新と通知"), Tr("資料は起動・復帰・ファイル変更・手動確認で読み直し、内容が変わると解析します。保存済み年度の学校行事も確認します。\n設定の「ステータス」にある「更新状況を確認」で、ファイル・配布データ・学校行事・サービスの稼働状況をまとめて確認できます。サインインや初回の取得は始めません。\nホームの更新案内からデータの取得画面を開けます。認証は取得操作のときだけ開始します。\n通知は今日以降・選択中クラスの変更と、解析成功した試験・返却PDFの更新が対象です。初回は通知しません。\n通知領域での常駐を有効にすると、閉じた後も15分ごとに確認します。完全終了・電源断・スリープ中は確認しません。\n4月1日・10月1日の切替後は資料を選び直し、学校データを再取得してください。個人設定とOneDriveの原本は保持します。")),
            (Tr("PDFを復旧する"), Tr("通常の解析で読み取れなかったPDFを、このPC内だけで読み直します。\n1. 設定の「PDFの復旧を使用する」をオンにします。\n2. 資料の詳細で「端末内で復旧する」を開き、復旧を始めます。\n3. 元のPDFと読み取り結果を見比べ、「この資料全体の結果を使用」を押します。\n採用するまで時間割は変わりません。画像だけのPDFには対応していません。")),
            (Tr("困ったとき"), Tr("更新されない場合はOneDriveの同期状況を確認し、エクスプローラーで資料を開いてから再確認します。サービス側の障害かどうかは、設定の「ステータス」で確認できます。移動・削除・アクセス不能では資料を選び直してください。\n解析失敗は資料の詳細で確認します。再解析に失敗しても保存期間内の前回正常結果を保持します。\n年のない変更日には学校年度を使い、1〜3月は翌年の日付になります。年度を変えたら再解析してください。\n半期切替でファイル選択が消えた場合は再選択が必要です。設定から初期設定を再度開くこともできます。"))
        };
        Add(SettingsGroup(topics.Select(topic => SettingsRow(topic.Title, () => Message(topic.Title, topic.Body), topic.Title, icon: "help")).Cast<UIElement>().ToArray()));
    }
    private void BuildLicenses()
    {
        TitleText(Tr("依存ライブラリのライセンス"), "page-licenses"); Add(IconButton(Tr("このアプリについてに戻る"), "back", () => OpenPage("about"), "back-about"));
        var directory = Path.Combine(AppContext.BaseDirectory, "Licenses");
        if (Directory.Exists(directory))
            foreach (var file in Directory.EnumerateFiles(directory, "*.txt", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
                Add(Card(SettingsRow(Path.GetFileNameWithoutExtension(file), async () => await Message(Path.GetFileNameWithoutExtension(file), await File.ReadAllTextAsync(file)), Path.GetFileNameWithoutExtension(file), icon: "document")));
        else Add(Text(Tr("配布パッケージにライブラリ別のライセンス全文を同梱します。")));
        var iconLicense = Path.Combine(AppContext.BaseDirectory, "Assets", "FluentIcons", "LICENSE.txt");
        if (File.Exists(iconLicense)) Add(Card(SettingsRow("Microsoft Fluent System Icons", () => ShowProductDocument("Microsoft Fluent System Icons", Path.Combine("Assets", "FluentIcons", "LICENSE.txt")), "license-fluent-icons", icon: "palette")));
        Add(Button(Tr("同梱部品の一覧"), () => ShowProductDocument(Tr("同梱部品の一覧"), "THIRD-PARTY-NOTICES.txt")));
    }
}
