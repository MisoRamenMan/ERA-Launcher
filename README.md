# ERA Launcher V1.0 — ESERAMair のランチャーと PC フォルダ

ESERAMair で MSX アプリを開発・利用するときに、`AUTOEXEC.BAS` を書き換えずにアプリを切り替えるための仕組みです。
MSX のランチャーの「PCﾌｫﾙﾀﾞ」から、PC のフォルダにある BAS / BIN の起動、FDD へのコピー、DSK の FDD への書き込みもできます。

- `AUTOEXEC.BAS` はランチャーを開くだけのものにして、二度と書き換えません。
- アプリは PC からランチャーに登録します。登録し直せば、いつでも最新のビルドになります。
- 電源 ON で自動起動するアプリを選べます（カウントダウン中に何かキーを押すとランチャーに入ります）。
- アプリを ESC などで BASIC に戻すと、自動でランチャーに戻ります。

## Windows アプリ（build\ERALauncher.exe）

`.\build.ps1` でできる `build\ERALauncher.exe` を起動すると、下のコマンドと同じことを画面から操作できます。

- **ランチャー**タブ: 登録したアプリの一覧、「▶ MSX で起動」（PC から MSX のアプリを起動）、「■ アプリを終わらせる」、アプリ定義（.ini）のドラッグ＆ドロップで登録、ダブルクリックか「選んだアプリを更新」で PC にある最新のファイルを書き直す、「タイトルを変える…」（F2。MSX に出る名前を、MSX で表示できる字（英数字・記号・カナ・ひらがな）で変える）、ランチャーから外す、自動起動と待ち時間、「MSX をセットアップ…」（はじめてのときと、ERA Launcher を新しくしたとき。ランチャー・PCﾌｫﾙﾀﾞ・FDD リンクを入れます）
- **PC フォルダ**タブ: PC のフォルダを共有して、MSX のランチャーの「PCﾌｫﾙﾀﾞ」から BAS / BIN の起動、FDD へのコピー、DSK の FDD への書き込み。MSX に送ったファイルの写し（ESERAMair に残しているもの）の一覧と削除
- **ESERAMair**タブ: ESERAMair の使用量、ランチャー・アプリのファイルの一覧と、アプリのファイルの削除

DSK イメージと FDD の読み書き・フォーマットは DiskPort に任せ、この画面からは外しました（下のコマンド `fdd-read` / `fdd-write` / `fdd-format` は残っています）。

PC からの起動は、MSX がランチャーのメニュー画面にいるときに使えます（ランチャーが約 1.5 秒ごとに `AIRDESK.REQ` を見ています）。FDD リンクや、PC から終わらせられるアプリ（下の「アプリ側の対応」）が動いているときは、終わらせてから起動します。「■ アプリを終わらせる」でも終わらせられます。対応していないアプリが動いているときは、MSX で ESC などを押してランチャーに戻してください。

ランチャーの BASIC と FDDLINK.BIN は ERALauncher.exe に入っているので、exe だけでもランチャーと FDD リンクを入れられます。設定（ESERAMair のアドレスなど）は `%APPDATA%\ERALauncher\settings.txt` に保存します。

## 使い方（PC 側のコマンド、このフォルダで）

MSX はランチャーのメニュー画面か、BASIC の `Ok` で止めておいてください（ディスクを読んでいる最中に書き込むと ESERAMair が止まることがあります）。

```powershell
.\airdesk.ps1 install
```

最初に一度だけ実行します。今の `AUTOEXEC.BAS` は `AUTOEXEC.BAK` として残ります。

```powershell
.\airdesk.ps1 add apps\*.ini
```

アプリを登録して、ファイルを書き込みます。ビルドし直したあとに同じコマンドを実行すると、最新版になります（`push` でも同じです）。

```powershell
.\airdesk.ps1 auto AIRFRAME -Wait 3
```

電源 ON の 3 秒後に AirFrame を自動起動します。`auto off` で自動起動しなくなります。

```powershell
.\airdesk.ps1 list
```

ランチャーの中身を表示します。`remove <ID>` でランチャーから外せます（アプリのファイルは残ります）。

ESERAMair のアドレスは既定で `eseram.local` です。違うときは `-HostName 192.168.1.23` を付けるか、環境変数 `AIRDESK_HOST` に設定します。

## DSK イメージと実 FDD（FDD リンク）

MSX でランチャーの「FDD ﾘﾝｸ」を起動しておき（Windows アプリなら PC から起動できます）、PC で次を実行します。FDD は自動で見つけます（Nextor ではないディスクドライバのドライブ。ドライブ文字は使いません）。

```powershell
.\airdesk.ps1 fdd-read backup.dsk
```

実 FDD を DSK イメージに吸い出します（720KB / 360KB）。

```powershell
.\airdesk.ps1 fdd-write game.dsk
```

DSK イメージを実 FDD に書き込みます。MSX の画面で確認（RET）してから書き込みます。FDD はあらかじめ DSK と同じ形式（720KB の DSK なら 2DD）でフォーマットしておいてください（違うときは止まります）。

```powershell
.\airdesk.ps1 fdd-format
```

実 FDD をフォーマットします。MSX のディスク ROM が持っているフォーマットの種類を表示して、2DD（両面）を選びます。ほかの種類にするときは `-Choice 1` のように番号を指定します。MSX の画面で確認（RET）してからフォーマットします（1 分ほどかかります）。

ESERAMair の空きに 720KB を丸ごと置かなくて済むよう、`DCPY.DAT`（144KB）でやり取りしながら少しずつ進めます。

## MSX 側の操作

| キー | 動作 |
|---|---|
| ↑↓（ジョイスティック可） | アプリを選ぶ |
| RET / スペース / A ボタン | 起動 |
| A | 選んだアプリを自動起動にする / やめる |
| ←→ | 自動起動までの待ち時間（0〜30 秒） |
| ESC | BASIC に戻る（`RUN"AIRDESK.BAS"` でランチャーに戻れます） |

## PC のフォルダを MSX から見る（ファイラー）

ERALauncher.exe の「PC フォルダ」タブでフォルダを選び、「▶ 共有を始める」を押すと、MSX のランチャーの「PCﾌｫﾙﾀﾞ」からそのフォルダを見られます（NAS のような使い方）。共有している間は ERALauncher.exe を開いておいてください。次に ERALauncher.exe を開いたときも、自動で共有を始めます。

- MSX 側（PCﾌｫﾙﾀﾞ の画面は `AIRDESK.BIN`、入口は `AIRPC.BAS`）は「MSX をセットアップ…」で一緒に入ります。
- ファイルで RET を押すと、何をするかを聞くメニューが出ます（SOFARUN のように）。BAS / BIN は「ｷﾄﾞｳ ｽﾙ」「FDD ﾆ ｺﾋﾟｰ ｽﾙ」、DSK は「FDD ﾆ ｶｷｺﾑ (ﾃﾞｨｽｸ ｲﾒｰｼﾞ)」、ROM とそのほかは「FDD ﾆ ｺﾋﾟｰ ｽﾙ」。ESC / BS で取り消し。
- MSX に送ったファイルの写し（ESERAMair に残しているもの）は、「PC フォルダ」タブの「写しを見る・消す…」で見られます。
- **BAS / BIN**: 選んだときだけ ESERAMair に送って起動します。送っている間、MSX はディスクに触らずに待ちます（読み込みと重なると ESERAMair が止まることがあるため）。
  - 一度送ったファイルは ESERAMair に残し（キャッシュ）、PC のファイルが変わっていなければ送らずにすぐ起動します。空きが足りなくなったら、使っていない順にキャッシュのファイルだけを消します（キャッシュの一覧は `AIRFS.CAC`。ほかのファイルは消しません）。
  - 名前は、MSX の 8.3 で使えてほかのファイルとぶつからなければ元のまま（BASIC のゲームが同じフォルダのファイルを読むことがあるため）、だめなら `AFxxxxxx.拡張子` にします。
  - BIN は BLOAD 形式のヘッダを見て、メモリの上限を下げてから `BLOAD"…",R` します。&H8800 より下に読み込むものと、電源 ON のときのメモリの上限を超えるものは断ります。終わって BASIC に戻ると、ファイラーに戻ります。
- **DSK**: FDD リンクを起動して FDD に書き込みます（MSX の画面で RET を押して確かめてから始まります）。書き終わるとファイラーに戻ります。
- **DSK の起動**: 対応しません (FDD への書き込みはできます)。DSK は Nextor のディスクエミュレーション (SOFARUN と同じ仕組み) で試しましたが、ESERAMair は新しいファイルを空いている隙間から詰めて書くため、DSK がひと続きに置かれず起動できませんでした。HB-F1XV (RAM 64KB) では Nextor が DOS1 モードになるので、DSK のマウントも使えません。試したときの道具は `tests\nxtest.asm` (マウントの確認) と `tests\airboot.asm` (ディスクエミュレーションで起動)。
- **ROM の起動**: 対応しません (FDD へのコピーはできます)。ESERAMair の ROM モードは DIP スイッチでしか切り替えられないため、スナッチャー / SD スナッチャーの SCC カートリッジ（SCC-I、RAM 64KB）に読み込んで起動する方法（`SCCROM.BIN`）を実験しました。実機で起動はできましたが、使い勝手がよくないのでメニューからは外しています（プログラムは残しています）。
  - 実験で起動できたのは AB ヘッダがあり 64KB 以下の ROM: 16KB / 32KB の普通の ROM と、コナミ SCC 方式の MegaROM。8000h から起動する 16KB の ROM は 8000h に置きます。ほかの方式の MegaROM や 64KB を超える ROM は PC が断ります（MEGARAM などを使ってください）。
  - `SCCROM.BIN` は SCC カートリッジのスロットを探し（ROM のあるスロット・本体 RAM には触らない）、ROM を 8KB ずつ書き込みます。RET でソフトリセットしてカートリッジとして起動、ESC で取り消してファイラーに戻ります。
  - **SCC カートリッジの RAM は電源を短く切っても残ります**。ROM が残っていると、電源を入れ直してもリセットしても同じ ROM が起動します。戻すには電源を切って 1〜2 分待つか、電源を切って SCC カートリッジを抜きます（抜き差しは必ず電源を切って）。
  - 確かめ用: `tests\sccram.asm`（SCC カートリッジの RAM 確認。HB-F1XV + スナッチャー SCC でブロック 0-7 = 64KB）、`tests\sct16.asm` / `tests\sct64.asm`（テスト用 ROM。16KB と 64KB SCC MegaROM。8 バンクの切り替えと SCC の音を確認。ESC で SCC の RAM の ROM を消して ERA Launcher に戻る）。実機で両方とも起動を確認済み。
- **FDD にコピー**: ファイルを ESERAMair に送り、MSX がそれを FDD に写します（`AIRRUN.BAS`。FDD のドライブ文字は `AIRFD.BIN` が FDD リンクと同じ方法で調べる）。MSX-DOS 1 の Disk BASIC には COPY がないので、ランダムファイルで 128 バイトずつ写します。FDD に同じ名前があれば上書きするか聞きます。FDD での名前は 8.3 に縮めます。

| キー（ファイラー） | 動作 |
|---|---|
| ↑↓（ジョイスティック可） | 選ぶ（端でページが変わる） |
| ←→ | 前 / 次のページ |
| RET / スペース / A ボタン | フォルダに入る / ファイルのメニュー（起動・FDD にコピーなど） |
| BS / B ボタン | 上のフォルダ |
| ESC | ランチャーに戻る |

MSX と PC は ESERAMair のファイルでやりとりします。

- `AIRFS.REQ`（MSX → PC）: `AIRFS <番号> LIST <ページ|-1>` / `OPEN <一覧の番号>`（フォルダに入る） / `RUN <番号>` / `COPY <番号>`（FDD にコピー） / `FDD <番号>`（DSK を FDD に書く） / `UP`
- `AIRFS.STS`（PC → MSX）: `AIRFS <番号> LIST`（`AIRFS.LST` を書いた） / `WAIT <秒>`（その秒数ディスクに触らずに待つ。そのあとまた返事を読む） / `RUN`（`AIRRUN.BAS` を実行） / `FDD`（`AIRRUN.BAS` で FDD リンクを起動。書き終わると PC が FDD リンクを終わらせ、ファイラーに戻る） / `ERR <メッセージ>`
- `AIRFS.LST`: 1 行目 `AIRFS1`、2 行目 今のフォルダ、3 行目 `ページ,ページ数,項目数`、4 行目から `<種類><名前>`（種類: `U` 上へ、`D` フォルダ、`B` BAS、`N` BIN、`K` DSK、`R` ROM、`-` そのほか。1 ページ 16 項目）

## アプリの登録（apps\*.ini）

```ini
id=AIRFRAME                  ; 半角英数字 8 文字まで。起動ファイルは AIRFRAME.APP になる
title=AirFrame  ｲﾗｽﾄ ﾋﾞｭｰﾜ   ; 半角英数・半角カナ。空白 2 つの前が名前 (24 文字)、後ろが説明 (34 文字)
dir=..\..\msx-airframe       ; この .ini から見たアプリのフォルダ
files=build\AIRFRAME.BIN     ; ESERAMair に書き込むファイル (カンマ区切り)
boot=CLEAR 200,&HA000:BLOAD"AIRFRAME.BIN":DEFUSR=&HA000:A=USR(0)
```

`boot` は BASIC の 1 行です。これに「終わったら `RUN"AIRDESK.BAS"`」を足した `ID.APP` が作られます。

### PC から終わらせられるようにする（アプリ側の対応）

ERALauncher.exe の「■ アプリを終わらせる」と、「▶ MSX で起動」でほかのアプリが動いているときは、`AIRDESK.REQ` に `AIRDESK <番号> QUIT` を書きます。アプリがこれに答えれば、MSX で ESC を押さなくても PC から終わらせられます（対応していないアプリは、今までどおり MSX で ESC などを押して戻します）。

- キー待ちの合間に、約 1.5 秒ごとに `AIRDESK.REQ` を読む（1 行目: `AIRDESK <番号> <コマンド> [引数]`）
- 起動したときに読んだ番号を覚えておき、それと同じ番号の依頼は無視する（前に残っていた依頼で、すぐ終わってしまわないように）
- 新しい番号の依頼には `AIRDESK.STS` に `AIRDESK <番号> <返事>` と書いて答える
  - `QUIT` → `OK` と答えてから、ESC と同じように終わる（BASIC に戻れば `ID.APP` がランチャーに戻す）
  - `HOLD <秒>` → `HOLD` と答え、その秒数だけ `AIRDESK.REQ` を読まない（PC が大きなファイルを書き込む間。読み込みと重なると ESERAMair が止まることがあるため）
  - そのほか（`RUN` など） → `BUSY`（PC はアプリが動いているとわかり、`QUIT` を送る）
- ファイルがない・読めないときは、何もしないで続ける

ランチャー自身は `QUIT` に `MENU` と答えます。

アセンブラで書いたアプリは、`src\airdeskq.inc` を include すればこの動きをそのまま使えます（起動したら `call aq_init`、1 フレームに 1 回 `call aq_tick` を呼び、Cy=1 なら終わる）。`DRIVES.BIN` がこの使い方の例です。

## ESERAMair に置かれるファイル

- `AUTOEXEC.BAS`: 起動時に自動起動の確認をして、アプリかランチャーを開く
- `AIRDESK.BAS`: ランチャーのメニュー
- `AIRDESK.CAT`: ランチャーの中身（1 行目 `AIRDESK1`、2 行目 自動起動する ID、3 行目 待ち秒数、4 行目から `ID,タイトル`）
- `AIRDESK.REQ` / `AIRDESK.STS`: PC からランチャーやアプリへの依頼（`AIRDESK <番号> RUN <ID>`、`QUIT` など）と、その返事
- `AIRDESK.MEM`: 電源 ON のときのメモリの上限（`AUTOEXEC.BAS` が書く）。アプリから戻るとき、`<ID>.APP` がこの値に戻してからランチャーを開く
- `<ID>.APP`: 各アプリの起動用 BASIC
- `AIRPC.BAS` / `AIRPC.APP`: ファイラー（PC のフォルダを見る）
- `AIRFS.REQ` / `AIRFS.STS` / `AIRFS.LST` / `AIRFS.CAC` / `AIRRUN.BAS`: ファイラーと PC のやりとり、キャッシュの一覧、起動用 BASIC
- `AIRFD.BIN`: FDD のドライブ文字を調べる小さな BIN（FDD にコピーするとき）
- `FDDLINK.BIN` / `FDDLINK.APP`: FDD リンク。PC から起動するので、ランチャーの一覧には出しません（アプリ定義の `hidden=1`）

## 注意

MSX AirDeck (v1.2 以降) と MSX AirFrame (v1.3.0 以降) の「MSX側を準備…」は、ESERAMair に `AIRDESK.CAT` があればランチャーに自分を登録し、`AUTOEXEC.BAS` は書き換えません。
それより前の版や、ほかのアプリのセットアップは `AUTOEXEC.BAS` を書き換えることがあります。ERALauncher.exe（または `.\airdesk.ps1 list`）で書き換えに気づけるので、「MSX をセットアップ…」（`install`）し直してください。

## テスト

```powershell
.\tests\run-tests.ps1
```

BASIC の簡易チェックと、モックの ESERAMair を相手にした動作確認をします。

## 配布用の zip

```powershell
.\tools\make-dist.ps1
```

ビルドとテストをしてから `dist\ERA-Launcher-<版>.zip` を作ります（`ERALauncher.exe`、`はじめにお読みください.txt`（`docs\user-guide.txt`）、`LICENSE.md`）。

## ライセンス

PolyForm Noncommercial License 1.0.0（`LICENSE.md`）。個人での利用・改造・再配布は自由、販売など商用での利用はできません。同梱の sjasmplus は元のライセンスです（`THIRD-PARTY-NOTICES.md`）。
Copyright (c) 2026 MisoRamenMan
