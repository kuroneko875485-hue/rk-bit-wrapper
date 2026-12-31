# rk-bit-wrapper

> **フォーク版の変更点（2026-12-24）**
> 2026年12月19日頃の ListenRadio 配信URL変更（旧 `http://mtist.as.smartstream.ne.jp` → 新 `https://lrst.smartstream.ne.jp`）に対応しました。
> RadiKool が渡す旧URLをラッパー側で新URLへ自動書き換えし、Origin に加えて Referer ヘッダーも付与します。
> あわせて radiko の alliance 配信をエリアフリー用（`type=c`）に変更しています。
> 変更したのは `ffmpeg_origin_wrapper.cs` のみです。バイナリは配布していないので、`build.bat` でビルドしてください。
>
> **2026-12-31 追記**: 以前置いてあった `ffmpeg.wrapper.exe` は、ListenRadio 新URL対応が入っていない古いバイナリだったため削除しました。
> その後置いた通常版 `ffmpeg.wrapper.exe.b`（radiko `type=b`）とエリアフリー版 `ffmpeg.wrapper.exe.c`（radiko `type=c`）も、環境によってうまくいかない人がいたため削除しました。
> バイナリは配布していません。エリアフリーの有無に合わせてソースを変更し、自分でビルドしてください（下記「エリアフリーについて」参照）。

**RadiKool で LR 系・radiko 系の放送局を「録音」も「再生」もできるようにするラッパー**です。

LR 経由のコミュニティFMが `403 Forbidden` で失敗する問題の解決、および radiko の一部ストリーム（`f-radiko.smartstream.ne.jp`）を alliance 配信のプレイリスト URL に自動変換する機能を、RadiKool 本体を改変せずに提供します。

リスラジの予約録音なら拙作アプリ [LR-REC](https://github.com/ishiinorifumi/lr-rec/)  もご検討ください。

## 仕組み

このツールは RadiKool が呼ぶ `ffmpeg.exe`（録音）と `ffplay.exe`（再生）の両方になりすます
小さな中継プログラムです。以下の処理を行い、本物（`*.origin.exe`）へそのまま渡します。

1. **LR の旧URL書き換え＋自動ヘッダー挿入**：
   入力URLが LR の旧ホスト（`mtist.as.smartstream.ne.jp`）のとき、新ホスト
   （`lrst.smartstream.ne.jp` / https）へ書き換え、`-headers` で
   `Origin: https://listenradio.jp` と `Referer: https://listenradio.jp/` を挿入します。
2. **radiko（`f-radiko.smartstream.ne.jp`）の自動 URL 変換**：
   入力URLが radiko の特定ストリームのとき、alliance 配信の m3u8 プレイリスト URL に自動的に書き換えます。

```
RadiKool ─録音─▶ ffmpeg.exe（ラッパー）─┐ 入力URLに応じて書き換え / ヘッダー挿入
RadiKool ─再生─▶ ffplay.exe（ラッパー）─┤
                                          ▼
                          ffmpeg.origin.exe / ffplay.origin.exe（本物・リネーム済み）
```

## 動作環境

- Windows / .NET Framework 4.x（RadiKool が要求するため通常は導入済み）
- RadiKool 本体

## 導入

1. エリアフリーの有無に合わせて [`ffmpeg_origin_wrapper.cs`](ffmpeg_origin_wrapper.cs) を変更し（下記「エリアフリーについて」参照）、`build.bat` を実行して `ffmpeg.wrapper.exe` を生成します。
   （ビルド済みバイナリは配布していません。以前置いてあったものは削除済みです。）
2. 生成した `ffmpeg.wrapper.exe` と、`wrap_n_rename_ffmpeg.bat` / `unwrap.bat` を、
   **RadiKool の `libs` フォルダ**にコピーします。
   （`libs` は本物の `ffmpeg.exe` / `ffplay.exe` が入っているフォルダです。例: `…\radikool\libs`）
3. **RadiKool を終了**（再生・録音も停止）してから `wrap_n_rename_ffmpeg.bat` を実行します。

> RadiKool・再生(ffplay)・録音(ffmpeg) のいずれかが動いていると、実行ファイルがロックされて
> 入れ替えできません。その場合 bat は処理を中断してメッセージを表示します（ファイルは壊しません）。

書き込みに失敗する場合は、bat を右クリック →「管理者として実行」してください。

`wrap_n_rename_ffmpeg.bat` は、自分が置かれたフォルダで次の入れ替えを行います。

| before | after | 意味 |
|---|---|---|
| `ffmpeg.exe`（本物） | `ffmpeg.origin.exe` | 本物を退避（録音用） |
| `ffplay.exe`（本物） | `ffplay.origin.exe` | 本物を退避（再生用） |
| `ffmpeg.wrapper.exe` | → `ffmpeg.exe` にコピー | 録音ラッパー有効化 |
| `ffmpeg.wrapper.exe` | → `ffplay.exe` にコピー | 再生ラッパー有効化 |

導入後、RadiKool で LR 局の **再生・録音** がそのまま行えます。

## 取り外し（元に戻す）

`unwrap.bat` を実行すると、`*.origin.exe` を本物の `ffmpeg.exe` / `ffplay.exe` に戻します
（**RadiKool を終了し、再生・録音も停止してから**実行してください。動作中だと戻せません）。

## ソースからビルドする

バイナリは配布していないので、ソースからビルドしてください。
`build.bat` を実行すると、`.NET Framework` の `csc.exe` で
[`ffmpeg_origin_wrapper.cs`](ffmpeg_origin_wrapper.cs) をコンパイルし、`ffmpeg.wrapper.exe` を生成します。

## エリアフリーについて

エリアフリーの有無で、ソースの変更が必要です。ビルド前に確認してください。

このフォーク版のソースは、radiko の alliance 配信URLのパラメータがエリアフリー用の
`type=c` になっています（`ffmpeg_origin_wrapper.cs` の131行目）。

- **エリアフリーを使う場合**: そのまま `build.bat` でビルドします。
- **エリアフリーを使わない場合**: 131行目の `type=c` を `type=b` に変更してからビルドします。
  （132〜133行目のコメントに `type=b` の行が書いてあるので、そちらに差し替えても同じです。）

## ファイル一覧

| ファイル | 役割 |
|---|---|
| `ffmpeg_origin_wrapper.cs` | ラッパー本体のソース（C#・ffmpeg/ffplay 兼用） |
| ~~`ffmpeg.wrapper.exe.b` / `ffmpeg.wrapper.exe.c`~~ | ビルド済みバイナリ。環境によってうまくいかない人がいたため 2026-12-31 に削除（ソースからビルドしてください） |
| ~~`ffmpeg.wrapper.exe`~~ | 古いバイナリ（ListenRadio 新URL未対応）のため 2026-12-31 に削除 |
| `wrap_n_rename_ffmpeg.bat` | 導入（本物退避＋ラッパー有効化） |
| `unwrap.bat` | 取り外し（本物へ復元） |
| `build.bat` | ソースからビルド |
| ~~`rk-bit-wrapper.zip`~~ | 古い exe・ソース同梱のため 2026-12-31 に削除 |

## カスタマイズ

別の Origin やホストに対応させたい場合は、ソース冒頭の定数を変更して `build.bat` で再ビルドします。

- `OldHost` / `NewHost` … LR の旧／新ホスト（既定 `mtist.as.smartstream.ne.jp` → `lrst.smartstream.ne.jp`）
- `OriginHeaderValue` … 挿入するヘッダー（既定 `Origin: https://listenradio.jp` と `Referer: https://listenradio.jp/`）

（本物の実行ファイル名は固定の定数ではなく、ラッパー自身のファイル名から自動導出します。）

## 注意事項

- 中学生がAIで作っています。（フォーク元の作者のコメントです）
- 私的利用の範囲でご利用ください。
- 配信側の仕様変更により、将来動作しなくなる可能性があります。
- `ffmpeg` / `ffplay` 本体は同梱していません（RadiKool 同梱のものを利用します）。
- 自分でビルドした `ffmpeg.wrapper.exe` は署名されていないため、初回実行時に Windows SmartScreen や
  ウイルス対策ソフトが警告を出す場合があります。
- 本プログラムは「現状のまま（As-Is）」提供されます。制作者は、本プログラムの動作保証、バグの修正、または特定の目的への適合性について一切保証いたしません。本プログラムの使用に関連して生じた直接的、間接的、付随的、派生的な損害について、制作者は一切の責任を負わないものとします。

## License

[MIT](LICENSE) © 2026 ISHII Norifumi
