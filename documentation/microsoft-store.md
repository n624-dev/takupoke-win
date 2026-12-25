# Microsoft Storeへの配布

正式版をMicrosoft Storeで配布するための手順です。最初の正式版は `1.0.0` です。

| 項目 | 値 |
| --- | --- |
| Store名 | たくポケ |
| Store ID | `9NC5CVVZD59H` |
| MSIXのName | `n624.484124996A09A` |
| Publisher | `CN=680A4AD1-A65A-4F06-A2FA-C6BE82E46F72` |
| PublisherDisplayName | `n624` |

公開リポジトリの標準runner、Entra ID Free、Storeの署名を使うため、有料のサービスや証明書は必要ありません。

## 初回の準備

1. Partner CenterにEntra ID Freeを関連付け、自動提出用のEntraアプリを追加する。このアプリのManagerロールはほかの製品にも及ぶため、権限の範囲を確かめる。
2. GitHub ActionsのSecretsに登録する。個人のMicrosoftアカウントや学校の認証情報は使わない。

   | Secret | 値 |
   | --- | --- |
   | `MICROSOFT_STORE_TENANT_ID` | EntraテナントID |
   | `MICROSOFT_STORE_CLIENT_ID` | 自動提出用アプリのクライアントID |
   | `MICROSOFT_STORE_CLIENT_SECRET` | そのアプリ専用の、期限付きのシークレット |
   | `MICROSOFT_STORE_SELLER_ID` | Partner CenterのSeller ID |

3. mainで `Microsoft Store stable release` を手動実行し、版に `1.0.0` を指定する。CIと導入の検証が通ると、未公開のRelease `v1.0.0` にMSIX bundleとSHA-256が保存される。
4. Partner Centerで説明、プライバシーポリシー、スクリーンショット、年齢区分を設定し、そのMSIXを審査へ提出する。初回の公開はStore CLIではできない。
5. Storeでの公開を確かめ、Release `v1.0.0` を公開する。そのあと、リポジトリ変数 `MICROSOFT_STORE_AUTO_SUBMIT` を `true` にする。

スクリーンショットには、架空データを表示した実際の画面を使います。

## 2回目以降

正式版のReleaseを公開すると、CIとMSIXの検証のあとにStoreへ自動で提出します。`-dev.` が付く版とPre-releaseは対象外です。

- 提出だけが一時的なエラーで失敗したら、「Re-run failed jobs」で提出のジョブを再実行する。
- ファイルを直す場合は、新しい版番号を使う。公開済みのファイルは置き換えない。
- APIで提出したものを、Partner Centerの画面から編集しない。
- 審査の結果と実際の公開は、Actionsの成功とは別に確かめる。

版の各数値は65535以下にします。MSIXの4つ目の数値は、Storeの予約のため常に0です。

## 安全のための決まり

- Storeの認証キーは提出のステップだけで使い、ビルドのジョブに渡さない。
- 提出のジョブはソースをcheckoutせず、検証済みのSHA-256とMSIXを照合する。
- Actionsは、コミットのSHAで固定する。
- 配布用のMSIXはStoreが署名する。リポジトリに秘密鍵を置かない。
- 導入の検証は、使い捨てのGitHubのrunnerだけで行う。1日有効のテスト証明書で専用のコピーに署名し、終わったら信頼設定を消す。開発者のPCでは、証明書を作る前に停止する。

プロトコル、通知、自動起動は、MSIXのマニフェストで宣言します。GitHubのSetup.exeは、これまでどおり自分で登録します。

## 公式資料

- [Store CLIとGitHub Actions](https://learn.microsoft.com/en-us/windows/apps/publish/msstore-dev-cli/github-actions)
- [初回公開とStore CLI](https://learn.microsoft.com/en-us/windows/apps/publish/msstore-dev-cli/overview)
- [提出APIの前提条件](https://learn.microsoft.com/en-us/windows/uwp/monetize/create-and-manage-submissions-using-windows-store-services)
- [アカウントの権限](https://learn.microsoft.com/en-us/windows/apps/publish/partner-center/overview-of-roles-and-permissions-for-account-users)
