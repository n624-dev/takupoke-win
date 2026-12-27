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

### 時間割とホーム

- 画面が広いときは、週の時間割の右に変更一覧が並びます。授業や変更を選ぶと、時間割を見ながら詳細を確認できます。
- 週の時間割の上で、時間割変更を反映するか、連携した個人予定を重ねるかを切り替えられます。
- 資料が足りない日や、変更の対象がまだ分からない日に警告マークが付きます。週の警告を開くと、理由を確認して該当する資料に移れます。
- ホームでは、科目名をできるだけ略さずに表示します。
- 時間割変更を直すとき、プレビューで変更前と変更後の科目・教員・教室を見比べられます。

### 学校の資料

- 時間割のPDFで、合同授業が一部のクラスに表示されなかったり、表の下の集計欄が授業に混ざったりすることがある問題を直しました。
- 試験や試験返却のPDFで、区切り線が点線だったり、一部が途切れていたりしても読み取れる表が増えました。
- 時間割変更のファイルで列や見出しが変わっても、同じ行だと確認できたものだけに以前の修正を引き継ぎます。
- 資料の差し替えを保存前に中止したときは、アプリを開き直しても前のファイルを使います。
- ファイルの確認が5分で終わらないときは、時間切れをお知らせします。遅れて届いた結果は反映しません。
- PDFの復旧に3分以上かかると、続けるか中止するかを選べます。

### 個人予定とリンク

- 繰り返しの個人予定で、取り消した回が残ることがある問題を直しました。終日予定で繰り返しから外した日がずれる問題も直しました。
- カレンダーの更新時にエラーで予定を1件も読み取れなかったときは、前回の予定を残します。
- 個人予定の場所は日付を開いたときだけ表示します。予定名や場所、カレンダー名に登録先と同じサイトのURLがあれば、その部分をサイト名に置き換えます。
- 学校のリンクや検索結果は、画面の幅と文字の大きさに合わせて最大4列で表示します。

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
