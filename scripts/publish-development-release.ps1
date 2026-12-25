param([Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($Version -notmatch '^\d+\.\d+\.\d+-dev\.\d+$') { throw 'Only a development release can be published by this workflow.' }
$repo = $env:GITHUB_REPOSITORY
if ($repo -ne 'n624-dev/takupoke-win') { throw 'Unexpected release repository.' }
$tag = "v$Version"
$runUrl = "https://github.com/$repo/actions/runs/$env:GITHUB_RUN_ID"
$notes = Join-Path $env:TAKUPOKE_CI_TEMP 'release-notes.txt'
@"
## 新しくなったこと

- アプリを開いたまま更新したとき、セットアップがアプリを終了できずエラーになる問題を直しました。

ひとつ前の 0.1.0-dev.10463 で直したこと：

- 時間割PDFを「文字と位置の対応を確認できませんでした（P01）」と表示して読み取れないことがある問題を直しました。更新後に資料を更新すると、同じPDFを読み直します。
- 時間割の日付・学校行事・授業のない日の表示を、iOS版と同じ見た目にしました。
- 必要な資料を確認できない時限は「—」ではなく「?」と表示します。
- ステータスなどの小さいアイコンの端が切れる問題を直しました。
- 「時間割変更」などを開いたとき、中身が中央に寄っていたのを左から並ぶようにしました。

## 入れ方・更新のしかた

1. 下のAssetsから、お使いのPCに合うファイルをダウンロードします。
   - 通常のPC（Intel・AMD）：takupoke-$Version-x64-Setup.exe
   - Windows on Arm：takupoke-$Version-arm64-Setup.exe
2. ダウンロードしたファイルを実行し、スタートメニューの「たくポケ」から起動します。

アプリを開いたままでも、セットアップが終了させてから更新します。今までの版を通知領域に置いている場合は、終了まで30秒ほどかかることがあります。

自動では更新されません。新しい版が出たら、同じ手順で更新してください。

## 使う前に

- 署名をしていないため、Windowsの警告が出たり、学校や会社のPCでは起動できなかったりする場合があります。
- 次の動作は、実際の環境での確認が終わっていません：学校アカウントでのログイン、学校の資料の読み取りと復旧、Google・Outlookなどの個人予定、OneDriveとの同期、通知、ロックからの復帰、読み上げなどの補助機能。
- Windows on Arm版は、実機での起動を確認していません。
- 重要な予定は、学校の公式案内や元の資料で確認してください。

## 補足

- WebView2 Runtimeがない場合は、セットアップがMicrosoftの公式インストーラーを実行します（通信が必要です）。ほかに必要なものは同梱しています。
- ZIP版は、すべて展開してから takupoke.exe を起動します。通常はSetup.exeを使ってください。
- 配布ファイルのハッシュ：SHA256SUMS.txt
- ビルド元コミット：$env:GITHUB_SHA
- 自動確認の記録：$runUrl
"@ | Set-Content -LiteralPath $notes -Encoding utf8
$assets = @(Get-ChildItem -LiteralPath (Join-Path $env:TAKUPOKE_CI_TEMP 'release-assets') -File | Select-Object -ExpandProperty FullName)
if ($assets.Count -ne 6) { throw 'Unexpected release asset count.' }
gh release view $tag --repo $repo *> $null
if ($LASTEXITCODE -eq 0) { throw 'This release version already exists; published assets will not be replaced.' }
try {
    gh release create $tag @assets --repo $repo --target $env:GITHUB_SHA --draft --prerelease=false --title "たくポケ $Version" --notes-file $notes
    if ($LASTEXITCODE -ne 0) { throw 'Creating the development release failed.' }
    gh release edit $tag --repo $repo --draft=false --prerelease=false --latest
    if ($LASTEXITCODE -ne 0) { throw 'Publishing the development release failed.' }
    $publishedJson = gh release view $tag --repo $repo --json isDraft,isPrerelease,targetCommitish
    if ($LASTEXITCODE -ne 0) { throw 'Reading the published release failed.' }
    $published = $publishedJson | ConvertFrom-Json
    if ($published.isDraft -or $published.isPrerelease -or $published.targetCommitish -ne $env:GITHUB_SHA) { throw 'The published release does not match the verified source or normal release status.' }
    $latestTag = gh api "repos/$repo/releases/latest" --jq '.tag_name'
    if ($LASTEXITCODE -ne 0 -or $latestTag -ne $tag) { throw 'The published release is not Latest.' }
} catch {
    $releaseJson = gh release view $tag --repo $repo --json isDraft,body 2>$null
    if ($LASTEXITCODE -eq 0) {
        $release = $releaseJson | ConvertFrom-Json
        if ($release.isDraft -and $release.body.Contains($runUrl)) { gh release delete $tag --repo $repo --yes --cleanup-tag }
    }
    throw
}
