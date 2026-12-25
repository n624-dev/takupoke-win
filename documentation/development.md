# 開発の手引き

C#・.NET 10・WinUI 3で作っています。

## 構成

```text
src/
  Takupoke.Core/              時間割・名称・日付・通知の規則
  Takupoke.Infrastructure/    資料の解析・通信・認証・保存
  Takupoke.Win/               画面・Windowsとの連携
tests/
  Takupoke.Core.Tests/
  Takupoke.Integration.Tests/
  Takupoke.Platform.Tests/    通知などのWindowsとの連携
  Takupoke.Win.UITests/       画面の操作（Windowsだけ）
  reference/                  iOS版との照合
packaging/                    インストーラー・利用規約・プライバシーポリシー
```

## 準備

.NET 10 SDKを使います。CoreとIntegrationのテストはLinuxでも動きます。アプリのビルドと起動にはWindowsが必要です。

このGitHubアカウントで開発する場合は、clone後に設定します。CIは、noreply以外のコミット作者を拒否します。

```sh
git config --local user.name "n624-dev"
git config --local user.email "91827902+n624-dev@users.noreply.github.com"
git config --local user.useConfigOnly true
```

## ビルドとテスト

```sh
dotnet test tests/Takupoke.Core.Tests --configuration Release
dotnet test tests/Takupoke.Integration.Tests --configuration Release
dotnet build src/Takupoke.Win/Takupoke.Win.csproj --configuration Release -p:Platform=x64
```

画面のC#は、Linuxでも `dotnet build scripts/ui-typecheck` で型検査できます。XAMLと画面の動作は確かめられません。

コミット前に次の検査を通します。

```sh
python3 -B scripts/test_catalog.py write
python3 -B scripts/test_catalog.py check --base origin/main
python3 -B scripts/check-localization.py
python3 -B scripts/check-public-tree.py
```

## テストの決まり

- 変更する前に、[テスト一覧](test-catalog.md)から対応するテストを探す。
- 新しい仕様と、既存のテストで見つけられない不具合には、テストを加える。既存のテストで十分なら変えない。
- 期待値を実装の結果に合わせて変えない。検査の条件を緩めない。
- 画面のテストは実際のコントロールを操作する。固定座標、結果の注入、押し直しによる救済は使わない。
- 失敗した検査を、再実行だけで済ませない。原因を調べる。
- 確認した内容と結果は、PRに書く。文書には記録を残さない。

## 公開してはいけないもの

このリポジトリは公開されています。学校の資料、実在の教員名や科目名、個人情報、認証情報、署名鍵を、コード・テスト・PR・CIに含めません。テストには「架空教員A」のような架空のデータを使い、学校や本番のサーバーへ通信しません。

## CI

`ci.yml` は、mainへのpush、PR、手動実行で動きます。

- 公開してはいけないファイル、コミット作者、訳の不足、テスト一覧の検査
- LinuxとWindowsでのテスト、iOS版との照合
- x64のDebug・Release、ARM64のReleaseのビルド
- 架空データを使った、x64版の画面操作
- PRでは、MSIXの作成と、インストール後の画面操作

保存用のartifactとキャッシュは作りません。

## 公開

1. `scripts/publish-development-release.ps1` の「新しくなったこと」を書き直し、mainに入れる。
2. mainで `development-package.yml` を手動実行し、版（`0.1.0-dev.<番号>`）を指定する。`publish` をオフにすると、公開せずに確認だけを行う。
3. 全テストのあと、x64のインストーラーで新規導入・移動・更新・削除を確かめ、通常のReleaseをLatestとして公開する。
4. 公開後に、Latestの版、ビルド元のコミット、添付ファイルのハッシュを確かめる。

ARM64版は、ビルドと形式だけを確認します。Storeへの配布は[Microsoft Storeへの配布](microsoft-store.md)を見てください。

## 文書の決まり

文書には、いまの仕様と手順だけを書きます。変更があれば、追記せずに該当する箇所を書き直します。作業の経過、CIの結果、版ごとの履歴は、PRとReleaseに残します。
