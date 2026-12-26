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

個人予定を表示しているとき、終日休みの日がある週の時間割を開くと、アプリが終了することがある問題を直しました。

学校の資料の読み取り

- 時間割と試験返却のPDFで、最初のクラスの一番上に書かれた内容が抜けることがある問題を直しました。試験返却で、どのクラスの内容か決められない場合は、推測せずに読み取りエラーにします。
- 時間割変更で、修正したクラス・日付・時限を取り消したり直したりしても、前の内容が残ることがある問題を直しました。
- 時間割変更で、見出しが空欄のとき、同じ見出しが複数あるとき、見出しが特定の日付形式のときに、正しく読み取れないことがある問題を直しました。
- 変更の修正画面で、入力した内容が消えたり、意図しない行に適用されたりすることがある問題を直しました。保存中は、二重に操作できないようにしました。

表示と通知

- 続きの授業をまとめて表示しているとき、時限ごとに記載が違えば、詳細にそれぞれの内容を表示します。
- 空き時間に重なる個人予定の位置が、ずれることがある問題を直しました。
- 4月と10月の切り替わりで、表示できる週が更新されないことがある問題を直しました。
- 資料が以前と同じ内容に戻ったときなど、新しい更新の通知が表示されないことがある問題を直しました。試験・返却の通知を開くと、表示できる最初の授業の週へ移ります。
- シラバスに同じ名前の科目が並ぶとき、学年などで見分けられるようにしました。
- PDFのページの文字を、読み上げソフトで読めるようにしました。

動作

- 保存や削除の途中で別の画面に移ると、完了したときに元の画面へ戻されることがある問題を直しました。
- 自動確認を自分で中止した場合は、ロック解除やスリープからの復帰だけで再開しないようにしました。一時的な問題で止まった場合は、自動で再開します。
- 個人予定をオフにすると、保存した予定の削除を待たずに、すぐ表示から消えるようにしました。
- 学校のデータを消したとき、リンクの検索語や結果などが画面に残ることがある問題を直しました。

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
