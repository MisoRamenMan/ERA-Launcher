# ERA Launcher V1.3 — ESERAMair のランチャー

ESERAMair で MSX アプリを開発・利用するときに、`AUTOEXEC.BAS` を書き換えずにアプリを切り替えるための仕組みです。
開発用のランチャーとして、できるだけ身軽にしています（ESERAMair のファームウェアが新しくなっても移りやすいように）。

- `AUTOEXEC.BAS` はランチャーを開くだけのものにして、二度と書き換えません。
- アプリは PC からランチャーに登録します。登録し直せば、いつでも最新のビルドになります。
- 電源 ON でいつもランチャーが開きます（自動起動は V1.2 でやめました。開発中はランチャーから選ぶほうが早いため）。
- アプリを ESC などで BASIC に戻すと、自動でランチャーに戻ります。
- SD Mapper を挿していれば、PC から Wi-Fi で SD カードを読み書きし、アプリを SD カードに置いて起動できます（V1.2。下の「SD カード」）。

## Windows アプリ（build\ERALauncher.exe）

`.\build.ps1` でできる `build\ERALauncher.exe` を起動すると、下のコマンドと同じことを画面から操作できます。

- **ランチャー**タブ: 登録したアプリの一覧、「▶ MSX で起動」（PC から MSX のアプリを起動）、「■ アプリを終わらせる」、アプリ定義（.ini）のドラッグ＆ドロップで登録、ダブルクリックか「選んだアプリを更新」で PC にある最新のファイルを書き直す、「タイトルを変える…」（F2。MSX に出る名前を、MSX で表示できる字（英数字・記号・カナ・ひらがな）で変える）、ランチャーから外す、並び順を変える（行のドラッグ、「▲ 上へ」「▼ 下へ」、Alt + ↑ / ↓。約 1 秒後に自動で保存し、MSX の一覧も同じ順になる）、「SD カードへ移す…」「ESERAMair へ戻す…」「SD 作業フォルダ…」（下の「SD カード」）、「MSX をセットアップ…」（はじめてのときと、ERA Launcher を新しくしたとき。ランチャーを入れます）
- **ESERAMair**タブ: ESERAMair の使用量、ランチャー・アプリのファイルの一覧と、アプリのファイルの削除
- **SD カード**タブ: SD Mapper の SD カードの一覧、書き込み（ドラッグ＆ドロップ）、削除（フォルダは中身ごと）、フォルダ作り、デフラグ、ランチャーへの登録（下の「SD カード」）

DSK イメージと FDD の読み書き・フォーマットは DiskPort に任せています（ERA Launcher は FDD に触りません）。

PC からの起動は、MSX がランチャーのメニュー画面にいるときに使えます（ランチャーが約 1.5 秒ごとに `AIRDESK.REQ` を見ています）。PC から終わらせられるアプリ（下の「アプリ側の対応」）が動いているときは、終わらせてから起動します。「■ アプリを終わらせる」でも終わらせられます。対応していないアプリが動いているときは、MSX で ESC などを押してランチャーに戻してください。

ESERAMair の今の IP アドレスは、ツールバーの「接続確認」の右に出ます（クリックでコピー）。MSX のランチャー画面でも右下に出ます（ESERAMair のファームウェア v1.4 以降の TCP/IP UNAPI で調べます）。

ランチャー（AIRDESK.BAS と AIRDESK.BIN）は ERALauncher.exe に入っているので、exe だけでもランチャーを入れられます。設定（ESERAMair のアドレスなど）は `%APPDATA%\ERALauncher\settings.txt` に保存します。

## SD カード（SD Mapper、V1.2）

ESERAMair のディスクは 720KB ほどしかないので、大きなアプリやデータ、作り終えたアプリは SD Mapper の SD カードに置けるようにしました。PC から SD カードへは、ESERAMair の Wi-Fi（TCP/IP UNAPI）を通って MSX が書き込みます（SD リンク。SD カードを抜き差ししなくてよい）。

- **使うもの**: SD Mapper（Nextor。SD カードが `B:` などに見える）、ESERAMair のファームウェア v1.4 以降（TCP/IP UNAPI）。SD Mapper を挿すと Nextor は MSX-DOS2 で動きます。
- **SD リンク**: 「SD カード」タブの「▶ SD リンクを始める」で、MSX がランチャー画面なら SD リンク（`SDLINK.BIN`）を起動してつなぎます。「■ 終わる」で MSX はランチャーに戻ります。速さは 30KB/秒くらいです（720KB で 25 秒ほど）。
- **SD カードのファイルを起動する**: 「ランチャーに登録…」で、SD カードの BAS / BIN / COM / DSK をランチャーの一覧に出します。ESERAMair には小さな起動ファイル（`<ID>.APP`）だけを置きます。
  - BAS / BIN: そのフォルダに移ってから `RUN` / `BLOAD` します。COM: そのフォルダで MSX-DOS を起動して動かします。
  - DSK: `CALL MAPDRV` で A: に重ねて、中の `AUTOEXEC.BAS` を動かします（1 枚だけ。ブートセクタから起動するディスクは動きません）。DSK は SD カードの中でひと続きに置かれている必要があります。とびとびなら「デフラグ…」で MSX の中で並べ直せます。
- **アプリを SD カードへ移す**: ランチャータブの「SD カードへ移す…」で、登録したアプリのファイルを SD カードのフォルダ（既定は `APPS\<ID>`。移す先は選べます）に移し、ESERAMair には起動ファイルだけを残します。「ESERAMair へ戻す…」で元に戻せます。
- **SD 作業フォルダ**: アプリは ESERAMair に置いたまま、SD カードのフォルダで動かします（一時ファイルやテストデータを SD カードに置く開発用）。アプリ自身のファイルは `A:` を付けて読みます（起動の行には自動で付けます）。
- **MSX の画面**: SD カードのアプリは緑（DSK は黄）で、SD カードの印と `SD` / `DSK` が付きます。選ぶと右下に場所が出ます。6 行目にアプリの数（ESERAMair / SD カード）と、SD カードの空き・全体（最後に SD リンクを使ったときのもの）が出ます。
- SD Mapper に SD カードを 2 枚挿すと 2 枚目は `C:` などに見えますが、SD リンクが使うのは 1 枚目だけです。

## 丸ごとバックアップと復元（V1.3）

ERALauncher.exe の「ESERAMair」タブで、ESERAMair の中身をフォルダも含めて全部 PC に保存し、あとで戻せます。MSX 側のランチャーを入れ直す必要はありません。

- **丸ごとバックアップ…**: SRAM 1MB をそのまま保存します（約 30 秒）。MSX はランチャー画面か BASIC の `Ok` で止めておきます。保存先は `ドキュメント\ERA Launcher\バックアップ`（変えられます）で、`ESERAMair-<日時>.bin` と、メモなどの `.txt` の 2 つで 1 組です。
- **バックアップから戻す…**: 今のディスクの中身を、選んだバックアップですべて置き換えます。戻す前に、今の中身も自動で保存します（省けます）。書いたところは読み戻して確かめます。
  - MSX は BASIC の `Ok` で止めておきます（ランチャー画面なら ESC）。ランチャーが動いているときは戻しません。
  - 終わったら **MSX の電源を入れ直してください**（リセットでは足りません）。MSX や ESERAMair が覚えている古いディスクの情報で、戻した中身を壊さないためです。
  - 戻すのはディスクの 896KB だけです。Nextor と ESERAMair のファームウェアは今の版のままです。
- ESERAMair の Web 画面で保存した 1MB（ROM Image）や 896KB（FAT Image）の `.bin` も、保存先のフォルダに置けば戻せます。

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
.\airdesk.ps1 list
```

ランチャーの中身を表示します。`remove <ID>` でランチャーから外せます（アプリのファイルは残ります）。

ESERAMair のアドレスは既定で `eseram.local` です。違うときは `-HostName 192.168.1.23` を付けるか、環境変数 `AIRDESK_HOST` に設定します。

## MSX 側の操作

| キー | 動作 |
|---|---|
| ↑↓（ジョイスティック可） | アプリを選ぶ |
| RET / スペース / A ボタン | 起動 |
| ESC | BASIC に戻る（`RUN"AIRDESK.BAS"` でランチャーに戻れます） |
| D | MSX-DOS を起動する（`NEXTOR.SYS` のあるドライブから。`AUTOEXEC.BAT` は動かさず、プロンプトで止まります） |
| DEL | 選んでいるアプリをランチャーから外す（Y で外す、ほかのキーでやめる。PC の「ランチャーから外す」と同じで、アプリのファイルは残ります） |

## 使い方の前提（2026-12 に決めたこと）

- **開発用のランチャー**として使います。ESERAMair のアプリを選んで起動するだけにしています。
- **PC フォルダ（ファイラー）はやめました。** 使う機会が少なく、ESERAMair の公式ファームウェアで対応される予定なので、そちらに合わせます。前の版で入れた PCﾌｫﾙﾀﾞ は、「MSX をセットアップ…」（`install`）をし直すとランチャーから外れ、そのファイル（`AIRPC.*`、`AIRRUN.BAS`、`AIRFD.BIN`、`AIRFS.*`）も消えます。PC フォルダから送って ESERAMair に残した写しは、利用者のファイルかもしれないので消しません（ESERAMair タブで消せます）。
- **FDD リンク（DSK と FDD の読み書き）もやめました。** DiskPort で足ります。前の版の `FDDLINK.*`、`DCPY.*` も、セットアップをし直すと消えます。
- **SCC カートリッジは AirDeck 用に差しっぱなし**にします。ERA Launcher は SCC カートリッジに何も書き込みません（ランチャーのスロット表示も読むだけで調べるので、SCC カートリッジは「?」と出ます）。
- **SD Mapper の SD カードは V1.2 から扱います**（上の「SD カード」。2026-12-14 に方針を変えました。ESERAMair のディスクだけでは 720KB 近いアプリや、いくつものアプリの開発が窮屈なため）。Megaram は扱いません。
- **電源 ON の自動起動は V1.2 でやめました。** 開発中はランチャーから選ぶほうが早く、使っていなかったためです。`AIRDESK.CAT` の 2・3 行目（前の版の自動起動の ID と待ち秒数）は読み飛ばします。
- ROM をランチャーから起動することはしません（ESERAMair の ROM モードは DIP スイッチでしか切り替えられないため）。DSK は ESERAMair ではひと続きに置かれないので起動できず、SD カードのものだけ起動できます（試したときの道具は `tests\nxtest.asm`、`tests\airboot.asm`）。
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

- `AUTOEXEC.BAS`: 電源 ON のときにランチャーを開く
- `AIRDESK.BAS` / `AIRDESK.BIN`: ランチャーのメニュー（入口の BASIC と、本体のマシン語）
- `AIRDESK.CAT`: ランチャーの中身（1 行目 `AIRDESK1`、2・3 行目 前の版の自動起動の設定（今は使わない。空と `0`）、4 行目から `ID,タイトル` か `ID,タイトル,場所`）
- `AIRDESK.REQ` / `AIRDESK.STS`: PC からランチャーやアプリへの依頼（`AIRDESK <番号> RUN <ID>`、`QUIT` など）と、その返事
- `AIRDESK.MEM`: 電源 ON のときのメモリの上限（`AUTOEXEC.BAS` が書く）。アプリから戻るとき、`<ID>.APP` がこの値に戻してからランチャーを開く
- `AIRDESK.SDC`: SD カードのドライブと空き・全体（MB）。SD リンクが終わるときに書き、ランチャーの 6 行目に出す（ランチャーで数えると数秒かかるため）
- `<ID>.APP`: 各アプリの起動用 BASIC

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
