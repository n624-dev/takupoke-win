# テスト一覧

変更する前に、対応するテストを探すための一覧です。ソースから自動で作るため、手で編集しません。

```bash
python3 scripts/test_catalog.py search 曜日                   # ファイル名・機能・テスト名で探す
python3 scripts/test_catalog.py write                         # 一覧を作り直す
python3 scripts/test_catalog.py check --base <元のコミット>  # 変更に対応するテストを確かめる
```

ファイルやテストを追加・改名したら、`tests/test-catalog.json` に登録して作り直します。登録漏れや古い一覧があると、CIが失敗します。

宣言数はテストの宣言の数です。1つの宣言が複数の入力を持つことや、複数の分類に入ることがあるため、実行件数とは一致しません。

| 対象 | 宣言数 | 検証する環境 |
|---|---:|---|
| [時間割変更・曜日・行除外・原文保持](test-catalog/xlsx.md) | 74 | Linux／Windows .NET（WinUI操作はWindows限定） |
| [原本取得・更新・保存・監視](test-catalog/material.md) | 107 | Linux／Windows .NET（WinUI操作はWindows限定） |
| [暗号化DB・原子保存・設定・年度期限](test-catalog/storage.md) | 104 | Linux／Windows .NET（WinUI操作はWindows限定） |
| [API・年度別行事・更新失敗](test-catalog/api.md) | 72 | Linux／Windows .NET（WinUI操作はWindows限定） |
| [OIDC・実認証・取消](test-catalog/auth.md) | 7 | Linux／Windows .NET（WinUI操作はWindows限定） |
| [リンク・検索・名称対応](test-catalog/links.md) | 29 | Linux／Windows .NET（WinUI操作はWindows限定） |
| [シラバス・学科・科目の照合](test-catalog/syllabus.md) | 34 | Linux／Windows .NET（WinUI操作はWindows限定） |
| [個人予定・カレンダーの読み取り・重ね表示](test-catalog/personal-events.md) | 63 | Linux／Windows .NET（WinUI操作はWindows限定） |
| [通知の件名と本文・差分・実配信](test-catalog/notifications.md) | 96 | Linux／Windows .NET（WinUI操作はWindows限定） |
| [カウントダウン・起点日・通知予約](test-catalog/countdown.md) | 29 | Linux／Windows .NET（WinUI操作はWindows限定） |
| [状況画面・更新の一括確認・サービス稼働状況](test-catalog/status.md) | 28 | Linux／Windows .NET（WinUI操作はWindows限定） |
| [日本語・英語の表示・日時の表記・訳の不足](test-catalog/localization.md) | 16 | Linux／Windows .NET・Python（画面の表示はWindows限定） |
| [時間割・授業名・時刻・日付](test-catalog/timetable.md) | 63 | Linux／Windows .NET（WinUI操作はWindows限定） |
| [Strict PDF・文字・罫線・試験・返却](test-catalog/pdf.md) | 114 | Linux／Windows .NET（WinUI操作はWindows限定） |
| [PDFの復旧・原文検証・採用](test-catalog/pdf-recovery.md) | 66 | Linux／Windows .NET（WinUI操作はWindows限定） |
| [固定iOS参照・独立期待値](test-catalog/parity.md) | 49 | Linux／Windows .NET（WinUI操作はWindows限定） |
| [WinUIの表示と操作・リンクの列とTab順・設定とステータス・使い方とアプリ情報・ファイルとPDFの復旧・時間割の右ペインと変更のプレビュー・行選択・再起動](test-catalog/app-ui.md) | 81 | Windows WinUI x64。Linuxクロスビルドは操作成功に数えない |
| [配布パッケージ・ライセンス・公開情報](test-catalog/release.md) | 22 | Linux Python／Windows包装・導入検証 |
| [テスト一覧・対象検索・宣言整合性・CI接続](test-catalog/test-catalog.md) | 14 | Linux Python（隔離Gitリポジトリ） |
