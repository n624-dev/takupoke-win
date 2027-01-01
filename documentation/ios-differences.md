# iOS版との違い

比較対象は takupoke-ios の `b958e006` です。コードは共有せず、仕様と架空データの期待値を合わせています。画面の並び順もiOS版に合わせ、Windowsだけの項目は近い項目の後ろに置きます。

## Windows版にない機能

| 機能 | 理由 |
| --- | --- |
| 画像だけのPDFの文字認識と、AIによる復旧 | 読み取りの安全を確かめるための、1文字ごとの確信度を得られない |
| 復旧結果を手で直す画面、元のPDFと並べる表示 | 未実装。元のPDFは別に開いて確認する |
| ウィジェット、通知を選んだウインドウで開く動作、アイコンのダークの背景 | Windows版には当てはまらない |

## 動作の違い

| 機能 | iOS版 | Windows版 |
| --- | --- | --- |
| 個人予定 | 端末のカレンダーと、共有URLや.icsファイルから登録した予定を読む | 共有URLか.icsファイルを読み、オフライン用に内容を保存する |
| 表示言語 | 端末の設定で選ぶ | アプリの設定で選ぶ |
| 変更の対象クラスだけが増減し、自分のクラスの表示は同じ | 変更として扱う | 通知しない |
| 同じ科目名・科目コード・年度でもページが違う | 候補が同じ表示になる | 学年と、必要なら番号で区別する |
| シラバスの保存データが壊れている | 未取得と同じ扱い | 学習タブと授業では未取得と同じ扱い。データの詳細では未取得と区別し、更新を案内する |

## 照合の方法

`scripts/check-ios-parity.py` が、固定したiOSのソースのハッシュを検証してからコンパイルし、架空の入力に対する結果を`tests/Takupoke.Core.Tests/fixtures/ios-parity.json` と比べます。期待値をWindows版の結果から作ってはいけません。取得時のHTTP 429・5xx、接続の切断、時間切れだけ、2、5、15、30秒の間隔で再試行します。ハッシュが一致しなければその場で中止します。

```sh
python3 scripts/check-ios-parity.py                             # 照合
python3 scripts/check-ios-parity.py --ios-root ../takupoke-ios  # 手元のクローンを使う（通信しない）
python3 scripts/check-ios-parity.py --write                     # 期待値を作り直す
```

iCalendarの繰り返しだけは、別の実装で作った `calendar-recurrence.json` と比べます。作り直すときは `tests/reference/export-calendar-recurrence.py` を使います。

### 新しいiOS版に合わせる

1. 前回の比較対象からの変更を調べ、Windows版に当てはまるものを実装する。
2. 比較対象のコミットを、`tests/reference/ios-source.json`、`tests/reference/ExportParity.swift`、`tests/Takupoke.Core.Tests/IosParityTests.cs`、この文書で更新する。
3. `--write` で期待値を作り直し、差分を確かめる。
4. CIを手動で実行し、`apple_reference` を選んでmacOSでも照合する。
5. この文書と[仕様](specification.md)を、いまの内容に書き直す。
