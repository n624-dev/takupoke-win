using Microsoft.UI.Xaml.Controls;

namespace Takupoke.Win;

public sealed partial class MainWindow
{
    /// <summary>Offers a reset only for a damaged file, and says what it replaces and what it keeps.</summary>
    private void AddStorageRecovery()
    {
        if (_model.StorageRecoveryNeeded && !_model.RetentionRecoveryNeeded)
            PageContent.Children.Insert(0, Card(Panel(Text(Tr("保存した学校データが破損しているため、利用できません。元のファイルは変更していません。")),
                Button(Tr("学校データを復旧"), async () =>
                {
                    if (await Dialog(Tr("学校データを初期化して復旧しますか？"),
                        Text(Tr("破損した学校データを隔離し、空の状態から始めます。選んだ資料・解析結果・学校アカウントで取得したデータは、選び直しと再取得が必要です。隔離したデータは、保存期間の終わりに削除します。個人設定・公開行事・カウントダウン・OneDriveなどの元ファイルは保持します。")),
                        Tr("初期化して復旧"), Tr("キャンセル")) == ContentDialogResult.Primary)
                        await _model.RecoverStorageAsync();
                }, "recover-storage"))));
        if (_model.PreferencesMessage is not { } message) return;
        var preferences = Panel(Text(message), Button(Tr("もう一度読み込む"), _model.RetryPreferencesAsync, "retry-preferences"));
        if (_model.PreferencesDamaged)
            preferences.Children.Add(Button(Tr("個人設定を初期化"), async () =>
            {
                if (await Dialog(Tr("個人設定を初期化しますか？"),
                    Text(Tr("読み込めない個人設定のファイルを別名で残し、設定を初期状態に戻します。クラス・お気に入り・リンクの色・通知などは設定し直してください。学校データ・公開行事・カウントダウン・個人予定は保持します。")),
                    Tr("初期化"), Tr("キャンセル")) == ContentDialogResult.Primary)
                    await _model.ResetPreferencesAsync();
            }, "reset-preferences"));
        PageContent.Children.Insert(0, Card(preferences));
    }
}
