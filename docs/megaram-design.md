# MEGARAM で ROM を起動する (設計メモ・未実装)

2026-12-06 作成。まだ何も実装していない。カートリッジ (SD Mapper/Megaram 512KB) も手元にない前提。

## 背景

README の「ROM の起動」は、次の 2 つの理由で対応をやめている。

- ESERAMair の ROM モードは DIP スイッチでしか切り替えられない
- スナッチャーの SCC カートリッジ (SCC-I) の RAM に読み込む方法 (SCCROM.BIN) は、AirDeck 用のカートリッジに書き込むことになるので外した (コミット `f13ee8c`)

MEGARAM を ROM 専用の RAM として使えば、両方とも解消できる。

## 想定する構成 (HB-F1XV)

| スロット | カートリッジ |
|---|---|
| 1 | ESERAMair (Nextor、WiFi、SRAM 1MB / ディスク 896KB) |
| 2 | SD Mapper/Megaram 512KB (Nextor、SD 2 枚、512KB RAM) |

- SCC カートリッジは抜くことになる。3 枚とも使う場合は拡張スロットに入れる。SD Mapper はマッパーを有効にすると内部でスロットを拡張するので、**拡張されていない基本スロットに直接挿す**。ESERAMair と SCC カートを拡張スロット側に入れる。
- Nextor が 2 つになる。ドライブ文字はスロット順に割り当てられる (スロット 1 が A:、スロット 2 が B: 以降、本体 FDD がその後ろ)。カーネルが複数あるときのクラッシュが Nextor 2.1 beta 2 で直っているので、両方とも 2.1 以降にする。
- 起動時に Q (スロット 1) または A (スロット 2) を押すと、そのスロットの Nextor を止められる。

## 流れ

```
PC (ERALauncher.exe)              ESERAMair                 MSX (ファイラー)
 1. ROM を選ぶ
 2. 種類を判定 ──────────────→ ROM ファイルを置く
    (ASCII8/16・Konami・プレーン)
                                                    3. RET →「MEGARAM ﾃﾞ ｷﾄﾞｳ」
                                  AIRFS.STS ←──────    RUN を依頼
                                  "MROM <種類> <名前>"
                                                    4. MEGALOAD.BIN が
                                                       ESERAMair から 8KB ずつ読み
                                                       MEGARAM に書き込む
                                                    5. バンクを初期位置に戻し
                                                       ROM モードにしてリセット
                                                    6. BIOS がスロット 2 の ROM を起動
```

### PC 側 (ERALauncher.exe)

- ROM の種類を判定する。サイズ、ヘッダ、バンク切り替え命令の書き込み先のパターンを手がかりにする (openMSX と同じ考え方)。判定が外れたときのために手で指定する欄も用意する。
- **Konami SCC タイプは断る。** MEGARAM が対応するのは ASCII・Konami・プレーン ROM だけで、SCC は鳴らない。メニューには「SCC ﾀｲﾌﾟ ﾊ ﾑﾘ」と出す。
- 設定に `megaram=slot2` のような行を足す。**スロットは書き込みで探さず、設定で決める。** SCC カートを書き込みで調べていたせいで AirDeck が SCC カートを見つけられなくなったことがあるため。
- 送ったファイルは、今あるキャッシュ (`AIRFS.CAC`、使っていない順に消す) にそのまま乗せる。512KB の ROM はディスク (896KB) の半分以上を使う。
- 受け渡しの案: `AIRFS.STS` に `MROM <種類> <ファイル名>` を足す。

### MSX 側: MEGALOAD.BIN (新規)

- 外した `src/sccrom.asm` (`f13ee8c` より前の履歴にある) の作りをほぼそのまま使う。
  - 8KB ずつ読み込むバッファ、ページ 3 に置く専用スタック、BDOS の `_RDBLK` で読む部分、0000h へのソフトリセットで起動する部分
- 違いは書き込み方だけ。昔ながらの MEGARAM は **I/O ポート 8Eh で書き込みモードと ROM モードを切り替える** (8Eh に OUT すると書き込み、IN するとバンク切り替え/ROM)。ただし SD Mapper がこの方式かどうかは資料に書かれていない (要実機確認)。
- ファイラーのメニューに「MEGARAM ﾃﾞ ｷﾄﾞｳ」を足す (ROM のとき、設定に megaram があるときだけ出す)。

### 起動後と、ランチャーへの戻り方

- MEGARAM の中身は電源を入れている間は残るので、リセットボタンを押すと同じ ROM がまた起動する (SCC 方式と同じ)。
- ランチャーに戻るには電源を切り直す。SD Mapper の RAM 無効スイッチで戻れるかもしれない (要実機確認)。

## 気をつけること

1. **マッパーと MEGARAM は片方しか使えない。** ハードウェアのスイッチで切り替える。
   - マッパー側: Nextor が DOS2 モードになる (F1XV は本体 RAM 64KB なので、今は DOS1 モード)。DSK のマウントもできそう。
   - MEGARAM 側: 今と同じ DOS1 モードのまま。
   - ランチャーで今のモードを調べ、合わなければ「ｽｲｯﾁ ｦ MEGARAM ﾆ ｼﾃ ｻｲｷﾄﾞｳ」と出す。
2. **SCC カートには何も書き込まない**方針はそのまま。
3. DOS2 モードのとき、ESERAMair にアップロードするとカレントディレクトリが ¥ に戻る (ESERAMair の既知の挙動)。
4. ドライブ文字の決め打ちがないか確認する (AirDeck / AirFrame / ERA Launcher)。

## 発展: SD に置く

よく遊ぶ ROM は、ESERAMair 経由で SD Mapper の SD カードに写しておく。そうすれば、次からは WiFi を通さずに SD から直接 MEGARAM へ読み込める。ESERAMair は受け渡し場所、SD は保管庫という役割分担。

## 進める順番

1. **実機調査ツール MRTEST.BIN** (SCCRAM.BIN のときと同じやり方)
   - MEGARAM がどのサブスロットにいるか (SD Mapper は記憶装置がサブスロット 0、RAM がサブスロット 1 という記述がある)
   - 8Eh でのモードの切り替わり方、バンクレジスタの位置 (ASCII8 / ASCII16 / Konami)
   - ESERAMair の Nextor と一緒に起動できるか、ドライブ文字の並び
2. PC 側: ROM の種類の判定と `MROM` の受け渡し (カートリッジがなくても作れる)
3. MSX 側: MEGALOAD.BIN とファイラーのメニュー
4. 余裕があれば SD に置く方法

## 実機で試した結果 (2026-12-06)

SD Mapper/Megaram 512KB をスロット 2 (スイッチは両方右)、ESERAMair をスロット 1 にして HB-F1XV で試した。

- 電源 ON のときのメモリの上限が D811h や E474h に下がる (SCC カートのときは DE6Fh)。ランチャーは D690h あれば動くようにした
  (ページ 3 の作業領域をページ 2 へ移し、BASIC との受け渡しを BFF0h-BFF3h へ移した)。
- ESERAMair の Nextor から SD Mapper のドライバを `_GDRVR` で問い合わせると MSX がリセット・停止する。
  ランチャー、AIRFD.BIN、FDDLINK.BIN は `_GDLI` だけでドライブを調べるようにした (デバイス番号 0 = MSX-DOS のドライバ = FDD)。
- SD Mapper のドライブ (B:) は現れなかった (`FILES"B:"` は Bad drive name)。
- **MSX の BASIC 自体が不安定になる。** ランチャーを使わない試験用の AUTOEXEC.BAS
  (`SCREEN 0:WIDTH 40:COLOR 15,4,4:KEY OFF:DEFINT A-Z:CLS`、ファイルの読み書き、CLS) でも、
  1 行目で Illegal function call になり、そのあと止まる。同じ試験は SCC カートなら最後まで通る。
  ランチャーの ESC や「FDD にコピー」でのリセットも、これが原因 (CLS の途中で落ちる) だった。

このため、この組み合わせでの MEGARAM 起動はここで止める。

### SD Mapper の資料 (https://github.com/fbelavenuto/msxsdmapper の README、2026-12-06 に読んだ)

- スイッチは 2 つ: 1 つは「Mapper / Megaram の切り替え」、もう 1 つは「Mapper/Megaram の機能を切る」。
  **SD (Nextor) を切るスイッチではない** (README にはどちらの位置がどちらかは書いていない)。
- Mapper/Megaram を有効にすると、カートリッジの中のスロット拡張が有効になる (スロット 2 が拡張スロットに見えるのはこのため)。
  切ると拡張も消え、SD だけのカートリッジになる。
- ROM の中身は Nextor 2.1.2 のカーネル + SD カード用のドライバ。Nextor の ROM は ASCII16 の MegaROM、SPI は 4000h-48FFh。
  つまり **ESERAMair とあわせて Nextor のカーネルが 2 つ** 動いている。
- 128KB 以上のマッパーがあると Nextor は MSX-DOS2 の動き方になる (64KB だと DOS1)。
- フラッシュはポート 5Fh で書き換えられ、MSX 上の sdmupd.com で更新できる。このリポジトリは開発終了で、後継は msxsdmapperv2。
- ドライバがデバイス単位かドライブ単位か、起動キー、Megaram のバンクレジスタは README に書いていない。

### ファームウェアと Nextor の版 (2026-12-06 に調べた)

- **後継 v2 のファームウェアは使えない。** v2 の README に、古い SD Mapper V1 (とその互換品) に新しい ROM を書くと、
  ハードウェアが違うので壊れる、とはっきり書いてある。
- v1 のリポジトリの最新は **ドライバ 1.0.7 + Nextor 2.1.2** (Nextor/VERSION、driver/VERSION.INC)。
  このカートリッジの起動画面はドライバ **1.0.4** なので、それより古い版 (2014 年ごろの Nextor 2.0.x の可能性) が入っている。
- Nextor の更新履歴に、今回の組み合わせに当てはまる修正がある:
  - 2.1.0 beta 2: 「Nextor のカーネルが 2 つ以上あると、拡張 BIOS のフックが呼ばれたとたんに落ちる」を修正。
  - 2.1.1: 「Nextor のカーネル 2 つ + RAM マッパーがあり、スロット/サブスロットがある組み合わせのとき、
    EXTBIO の処理のスロット管理の誤りで COMMAND2.COM が落ちる (#103)」を修正。
- 実機のメモリの写しでは、拡張 BIOS のフック (FFCAh) は `F7 01 4B 40` (スロット 1 = ESERAMair の Nextor)。
  ここから SD Mapper 側の Nextor にもつながっているはず。古いカーネルが混ざると上の不具合に当たる可能性がある
  (日本語の MSX2+ では画面まわりの処理が拡張 BIOS を呼ぶことがあるので、CLS で落ちることとも合う。これは推測)。
- v1 の更新ツールは SDMUPD.COM (`sdmupd DRIVER.ROM`、128KB のファイルだけ、フラッシュ全体を消して書く)。
  失敗したときに戻す方法は書いていない。互換品で使えるかは、フラッシュの品番が対応表にあるかによる。
- ESERAMair に入っている Nextor の版は README に書いていない。以前の調査 (SD Mapper なし) では 2.1.3 だった。
- **起動画面の録画 (2026-12-06 16:06)**: SD Mapper の画面は「Nextor Driver Version 1.0.4、Copyright (c) 2014、Assembled by Fractal、
  Mapper enabled、Slot 1: SDV2 - (2) Toshiba、Slot 2: Empty」。続く BASIC の画面は「**Nextor BASIC version 2.10**」、
  起動時の画面には「Main RAM:576Kbytes」(512KB + 本体 64KB)。ESERAMair の Nextor は 2.1.3 なので、2.10 と出ているのは
  SD Mapper 側のカーネルと考えられる。**2.1.0 は、カーネル 2 つ + マッパーの不具合 (#103) を直した 2.1.1 より前。**

再開するときに試す順: (1) 「1」キーで DOS1 の動き方にして試験用の AUTOEXEC.BAS、(2) A キーでスロット 2 の Nextor を止める、(3) SD カードを抜く。

## 参考

- ESERAMair: https://github.com/t-bucchi/ESERAMair
- Fractal2000 SD Mapper/Megaram 512KB: https://www.msx.org/wiki/Fractal2000_SD_Mapper/Megaram_512KB
- msxsdmapperv2: https://github.com/fbelavenuto/msxsdmapperv2
- Nextor 2.1 User Manual: https://github.com/Konamiman/Nextor/blob/v2.1/docs/Nextor%202.1%20User%20Manual.md
