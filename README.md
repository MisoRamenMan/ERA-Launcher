# AirDesk（仮）— ESERAMair のランチャーと自動起動

ESERAMair で MSX アプリを開発・利用するときに、`AUTOEXEC.BAS` を書き換えずにアプリを切り替えるための仕組みです。
将来のファイラー（DSK/ROM・FDD 操作）の第一歩です。

- `AUTOEXEC.BAS` はランチャーを開くだけのものにして、二度と書き換えません。
- アプリは PC からランチャーに登録します。登録し直せば、いつでも最新のビルドになります。
- 電源 ON で自動起動するアプリを選べます（カウントダウン中に何かキーを押すとランチャーに入ります）。
- アプリを ESC などで BASIC に戻すと、自動でランチャーに戻ります。

## Windows アプリ（build\AirDesk.exe）

`.\build.ps1` でできる `build\AirDesk.exe` を起動すると、下のコマンドと同じことを画面から操作できます。

- **ランチャー**タブ: 登録したアプリの一覧、「▶ MSX で起動」（PC から MSX のアプリを起動）、アプリ定義（.ini）のドラッグ＆ドロップで登録、ダブルクリックで最新版を書き込む、ランチャーから外す、自動起動と待ち時間、「ランチャーを入れる…」（最初の 1 回。FDD リンクもランチャーに入ります）
- **FDD**タブ: DSK → FDD の書き込み（DSK のドラッグ＆ドロップも可）、FDD → DSK の吸い出し、FDD のフォーマット（種類を選ぶ画面が出ます）。MSX がランチャーのメニュー画面にいれば、「FDD ﾘﾝｸ」は PC から起動します

PC からの起動は、MSX がランチャーのメニュー画面にいるときに使えます（ランチャーが約 1.5 秒ごとに `AIRDESK.REQ` を見ています）。FDD リンクが動いているときは、終わらせてから起動します。ほかのアプリが動いているときは、MSX で ESC などを押してランチャーに戻してください。

ランチャーの BASIC と FDDLINK.BIN は AirDesk.exe に入っているので、exe だけでもランチャーと FDD リンクを入れられます。設定（ESERAMair のアドレスなど）は `%APPDATA%\AirDesk\settings.txt` に保存します。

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

## アプリの登録（apps\*.ini）

```ini
id=AIRFRAME                  ; 半角英数字 8 文字まで。起動ファイルは AIRFRAME.APP になる
title=AirFrame  ｲﾗｽﾄ ﾋﾞｭｰﾜ   ; 半角英数・半角カナ。31 文字まで表示
dir=..\..\msx-airframe       ; この .ini から見たアプリのフォルダ
files=build\AIRFRAME.BIN     ; ESERAMair に書き込むファイル (カンマ区切り)
boot=CLEAR 200,&HA000:BLOAD"AIRFRAME.BIN":DEFUSR=&HA000:A=USR(0)
```

`boot` は BASIC の 1 行です。これに「終わったら `RUN"AIRDESK.BAS"`」を足した `ID.APP` が作られます。

## ESERAMair に置かれるファイル

- `AUTOEXEC.BAS`: 起動時に自動起動の確認をして、アプリかランチャーを開く
- `AIRDESK.BAS`: ランチャーのメニュー
- `AIRDESK.CAT`: ランチャーの中身（1 行目 `AIRDESK1`、2 行目 自動起動する ID、3 行目 待ち秒数、4 行目から `ID,タイトル`）
- `AIRDESK.REQ` / `AIRDESK.STS`: PC からランチャーへの依頼（`AIRDESK <番号> RUN <ID>` など）と、その返事
- `AIRDESK.MEM`: 電源 ON のときのメモリの上限（`AUTOEXEC.BAS` が書く）。アプリから戻るとき、`<ID>.APP` がこの値に戻してからランチャーを開く
- `<ID>.APP`: 各アプリの起動用 BASIC

## 注意

AirDeck のアプリの「MSX側を準備…」など、ほかのアプリのセットアップは今も `AUTOEXEC.BAS` を書き換えます。
`.\airdesk.ps1 list` で書き換えに気づけるので、`install` し直してください。

## テスト

```powershell
.\tests\run-tests.ps1
```

BASIC の簡易チェックと、モックの ESERAMair を相手にした動作確認をします。
