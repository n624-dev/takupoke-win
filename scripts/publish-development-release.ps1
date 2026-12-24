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

- カウントダウンを追加しました。予定までの日数を表示し、通知もできます。
- 個人予定を時間割とホームに表示できます。カレンダーの共有URLか.icsファイルを登録します。
- 授業の詳細からシラバスを開けます。
- 時間割変更の表示を見直し、読み取った内容をアプリで修正できるようにしました。
- 読み取れなかった試験・返却PDFを復旧できる場合があります。結果を確認してから使えます。
- サービスとデータの状況を確認する画面を追加し、取得するデータを選べるようにしました。
- 英語表示に対応しました。
- ホーム・時間割・設定などの並び順をiOS版に合わせました。

## 入れ方・更新のしかた

1. 下のAssetsから、お使いのPCに合うファイルをダウンロードします。
   - 通常のPC（Intel・AMD）：takupoke-$Version-x64-Setup.exe
   - Windows on Arm：takupoke-$Version-arm64-Setup.exe
2. すでに使っている場合は、アプリを「完全に終了」します。
3. ダウンロードしたファイルを実行し、スタートメニューの「たくポケ」から起動します。

自動では更新されません。新しい版が出たら、同じ手順で更新してください。

## 使う前に

- 署名をしていないため、Windowsの警告が出たり、学校や会社のPCでは起動できなかったりする場合があります。
- 次の動作は、実際の環境での確認が終わっていません：学校アカウントでのログイン、学校の資料の読み取りと復旧、Google・Outlookなどの個人予定、OneDriveとの同期、通知、ロックからの復帰、読み上げなどの補助機能。
- Windows on Arm版は、実機での起動を確認していません。
- 重要な予定は、学校の公式案内や元の資料で確認してください。
- プライバシーポリシーを更新しました。設定の「このアプリについて」から確認できます。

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
