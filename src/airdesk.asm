; ===========================================================================
;  AIRDESK.BIN  -  ERA Launcher のメニュー (MSX2 以上 / SCREEN 7 / マシン語)
;
;  入口の AIRDESK.BAS が SCREEN 7 にしてから呼ぶ:
;     CLEAR 200,&H8FFF : BLOAD "AIRDESK.BIN",R
;  終わると 9002h に結果を置いて BASIC に戻る:
;     0 = ESC (BASIC へ)、1 = アプリを起動 (9003h に ID、900Ch にタイトル、どちらも 0 で終わる)、
;     2 = AIRDESK.CAT がない
;     3 = D キー (MSX-DOS を起動する)
;
;  画面: 512x212 ドット・16 色に、6x8 ドットの文字で 85 桁 x 26 行 (FD 風)。
;        文字は MSX の文字 (CGTABL) を RAM に写し、01h-1Fh を罫線・アイコンに置き換えて使う。
;        紺 (4)・桃 (13)・黄 (11) はパレットを変え、終わるときに元に戻す。
;  PC (ERA Launcher) からの依頼 AIRDESK.REQ に答える (約 1.5 秒ごと):
;     RUN <ID> -> OK / NOAPP、RUNX <ID> (一覧にない隠れたアプリの <ID>.APP を起動) -> OK、HOLD <秒> -> HOLD、QUIT -> MENU、TIME HH:MM:SS YY/MM/DD -> OK、LOAD (AIRDESK.CAT を読み直す) -> OK、ほか -> COMMAND
;  時計は MSX2 の RTC (ポート B4h/B5h) を直接読み書きする。電池がない MSX では電源を入れるたびに消えるので、
;  年が 26-79 年でなければ「合っていない」として表示しない (PC が 2 分ごとに送り直す)。
;  コードはページ 2 (9000h-) にあるので、スロットを切り替える処理はページ 3 (C000h-) に写して動かし、
;  スタックも最初から最後までページ 3 の自前のものを使う。
; ===========================================================================

RDSLT       equ 000Ch
CALSLT      equ 001Ch
ENASLT      equ 0024h
WRTVDP      equ 0047h
CHSNS       equ 009Ch
CHGET       equ 009Fh
GTSTCK      equ 00D5h
GTTRIG      equ 00D8h
KILBUF      equ 0156h
CGTABL      equ 0004h
MSXVER      equ 002Dh
RAMAD2      equ 0F343h
RAMAD3      equ 0F344h
HOKVLD      equ 0FB20h              ; ビット 0 = EXTBIO が使える
EXTBIO      equ 0FFCAh
ARG         equ 0F847h              ; UNAPI の名前を置く場所
DRVTBL      equ 0FB21h
JIFFY       equ 0FC9Eh
EXPTBL      equ 0FCC1h
RG9SAV      equ 0FFE8h

_CURDRV     equ 19h
_ALLOC      equ 1Bh
_GDRVR      equ 78h
_GDLI       equ 79h

COLS        equ 85
LTOP        equ 8           ; 一覧の最初の行
LROWS       equ 16          ; 一覧の行数
MAXAPP      equ 60
CATMAX      equ 3000
MAXDRV      equ 8
DRVSZ       equ 16          ; +0 スロット +1 セグメント +2 フラグ +3 名前 (12 文字 + 0)
P3          equ 0C000h      ; ページ 3 に写す処理
STACK       equ 0C200h

; 色 (前景 x 16 + 背景)
BLACK       equ 1
NAVY        equ 4
CYAN        equ 7
YELLOW      equ 11
MAGENTA     equ 13
GREEN       equ 3           ; SD カードのアプリ
GRAY        equ 14
WHITE       equ 15
A_TXT       equ WHITE * 16 + NAVY
A_LBL       equ CYAN * 16 + NAVY
A_CLK       equ YELLOW * 16 + NAVY
A_DIM       equ GRAY * 16 + NAVY
A_KEY       equ BLACK * 16 + YELLOW
A_FN        equ BLACK * 16 + CYAN

; 自前の文字
G_H         equ 01h         ; ─
G_V         equ 02h         ; │
G_TL        equ 03h         ; ┌
G_TR        equ 04h         ; ┐
G_BL        equ 05h         ; └
G_BR        equ 06h         ; ┘
G_LT        equ 07h         ; ├
G_RT        equ 08h         ; ┤
G_TT        equ 09h         ; ┬
G_BT        equ 0Ah         ; ┴
G_UP        equ 0Bh         ; ▲
G_DN        equ 0Ch         ; ▼
G_STAR      equ 0Dh         ; ★
G_FOLD      equ 0Eh         ; フォルダ
G_NOTE      equ 0Fh         ; 音符
G_PIC       equ 10h         ; 絵
G_KEYB      equ 11h         ; キーボード
G_APP       equ 12h         ; アプリ
G_FULL      equ 13h         ; ■ (使用量の棒)
G_EMPTY     equ 14h         ; ░
G_LEFT      equ 15h         ; ←
G_RIGHT     equ 16h         ; →
G_UPA       equ 17h         ; ↑
G_DNA       equ 18h         ; ↓
G_DOC       equ 19h         ; 書類 (BAS)
G_DISK      equ 1Ah         ; フロッピー (DSK)
G_CHIP      equ 1Bh         ; カートリッジ (ROM)
G_SD        equ 1Ch         ; SD カード
NGLYPH      equ 1Ch
MEMTOP      equ 0BFF0h      ; AIRDESK.BAS が電源 ON のときのメモリの上限を置く (BFF0h-BFF1h)。CLEAR の前に書くので、メモリの上限のすぐ下 (Disk BASIC のファイルバッファ・文字列・スタック) は避け、ページ 2 の作業領域の後ろにする

; 診断版 (SD Mapper を挿すと止まる・リセットする原因を探すため。アプリには入れない):
;  -DDIAG -DDIAGTXT -> AIRDIAG.BIN : SCREEN 0 のまま調べる処理を 1 歩ずつ表示し、最後に SCREEN 7 で描く
;     CLEAR 200,&H8FFF : BLOAD "AIRDIAG.BIN",R
;  -DDIAG           -> AIRDIAG7.BIN: いつもと同じ順 (先に SCREEN 7) で、1 歩ずつ画面の 10 行目から表示する
;     CLEAR 200,&H8FFF : SCREEN 7:BLOAD "AIRDIAG7.BIN",R
CHGMOD      equ 005Fh
DSKIP       equ 0BFF6h      ; 診断版だけ: 止める処理 (1 = メモリ量、2 = スロット、4 = 時計、8 = ドライブ一覧。足して指定)
    IFDEF DIAG
    MACRO DSTEP msg
        call d_puts
        db msg, 0
    ENDM
      IFDEF DIAGTXT
        output "build/AIRDIAG.BIN"
      ELSE
        output "build/AIRDIAG7.BIN"
      ENDIF
    ELSE
    MACRO DSTEP msg
    ENDM
        output "build/AIRDESK.BIN"
    ENDIF
        org 9000h - 7
        db 0FEh
        dw start, last - 1, start

start:  jr main
r_code: db 0                ; 9002h
r_id:   ds 9, 0             ; 9003h
r_title: ds 41, 0           ; 900Ch

main:   ld (spsave),sp
        ld sp,STACK
        push ix
        push iy
        ld hl,l_stk
        ld (stkfn),hl
        ld hl,p3src
        ld de,P3
        ld bc,p3end - p3start
        ldir
        xor a
        ld (r_code),a
        ld (launch),a
        ld (reload),a
        ld (ir),a
        ld (cur),a
        ld (top),a
    IFNDEF DIAGTXT
        call gfx_init
    ENDIF
        DSTEP "ERA Launcher DIAG"
        DSTEP "CAT LOAD"
        call sdc_load
        call cat_load
        jr nc,.ok
        ld a,2
        ld (r_code),a
        jp quit
.ok:    ld hl,0
        ld (rt0),hl
        ld hl,90
        ld (ht),hl
        call sysinfo
        DSTEP "RELEASE"
        call release
        ld a,1
        ld (ir),a
        DSTEP "REQ POLL"
        call req_poll           ; 起動したときに残っていた依頼は覚えるだけ
        xor a
        ld (ir),a
    IFDEF DIAGTXT
        DSTEP "SCREEN 7 + DRAW (BORDER: RED=DRAWING, GREEN=DONE)"
        call d_key
        ld a,7
        call CHGMOD
        call gfx_init
        ld b,8
        call d_border
    ENDIF
        call draw_all
    IFDEF DIAG
        ld b,2
        call d_border
    ENDIF
        call trig_now
        ld (lasttrig),a
        xor a
        ld (laststk),a
        ld a,1
        ld (clkcnt),a

; ---------------------------------------------------------------- メインループ (1 フレームに 1 回)
loop:   ei
        halt
        call req_due
        ld a,(reload)
        or a
        call nz,cat_reload
        ld a,(launch)
        or a
        jp nz,go_app
        ld hl,clkcnt
        dec (hl)
        jr nz,.stk
        ld (hl),30
        call clock
.stk:   call stick
        call trig_now
        ld b,a
        ld a,(lasttrig)
        cpl
        and b
        ld a,b
        ld (lasttrig),a
        jp nz,go_sel
        call CHSNS
        jp z,loop
        call CHGET
        cp 27
        jp z,quit
        ld b,a
        and 0DFh
        cp 'D'                 ; D = MSX-DOS を起動 (AIRDESK.BAS が起動する)
        jp z,go_dos
        ld a,(napps)
        or a
        jp z,loop
        ld a,b
        cp 13
        jp z,go_sel
        cp ' '
        jp z,go_sel
        cp 7Fh                  ; DEL = 選んでいるアプリを一覧から外す
        jp z,go_del
        jp loop

; DEL: 確かめてから、選んでいるアプリを一覧から外す (PC の「外す」と同じ: AIRDESK.CAT の行と <ID>.APP を消す。アプリのファイルは残す)
go_del: ld a,(cur)
        call app_ptrs           ; HL = ID、DE = タイトル
        push de
        ld de,delid
        ld b,8
        call strncpy
        pop de
        call split              ; -> namebuf
        call bar_clear
        ld bc,1 * 256 + 25
        ld a,A_CLK
        call at
        ld hl,namebuf
        call text
        ld hl,s_delq
        call text
        ld hl,delkeys
        call keybar.l
        call KILBUF
.w:     ei
        halt
        call CHSNS
        jr z,.w
        call CHGET
        cp 7Fh                  ; DEL を押したままのくり返しは数えない
        jr z,.w
        and 0DFh
        cp 'Y'
        jr z,.yes
        call bar_clear
        call draw_keys
        call draw_ip
        jp loop
.yes:   call cat_del
        ld a,(napps)            ; 最後のアプリを外したら、カーソルは 1 つ上へ
        dec a
        ld hl,cur
        cp (hl)
        jr nz,.r
        or a
        jr z,.r
        dec (hl)
.r:     call cat_load
        call sdc_load
        ld a,(napps)            ; 一覧が短くなって下が空くなら上へずらす
        sub LROWS
        jr nc,.t
        xor a
.t:     ld hl,top
        cp (hl)
        jr nc,.d
        ld (hl),a
.d:     ld a,(napps)
        or a
        jr nz,.da
        ld (cur),a
.da:    call draw_all
        jp loop

; 25 行目 (キーの説明と右下) を消す
bar_clear:
        ld bc,0 * 256 + 25
        ld de,COLS * 256 + 1
        ld a,NAVY
        jp fillcells

go_dos: ld a,3
        ld (r_code),a
        jp quit

go_sel: ld a,(napps)
        or a
        jp z,loop
go_app: ld a,(launch)
        push af
        xor a
        ld (launch),a
        pop af
        cp 2
        jr nz,.cat
        ld hl,tmpid             ; 隠れたアプリ: ID をタイトルにも使う
        ld de,r_id
        ld b,8
        call strncpy
        ld hl,tmpid
        ld de,r_title
        ld b,8
        call strncpy
        jr .code
.cat:   ld a,(cur)
        call app_ptrs
        push de
        ld de,r_id
        ld b,8
        call strncpy
        pop hl
        ld de,r_title
        ld b,40
        call strncpy
.code:  ld a,1
        ld (r_code),a
quit:   call gfx_exit
        call KILBUF
        pop iy
        pop ix
        ld sp,(spsave)
        ei
        ret

; ボタン 1 / 2 (どちらかが押されていれば A = FFh)
trig_now:
        ld a,1
        call GTTRIG
        push af
        ld a,2
        call GTTRIG
        pop bc
        or b
        ret

; キーを離して 1/3 秒たつまで待つ (アプリを終えた ESC でメニューを閉じないように)
release:
        ld b,20
.l:     ei
        halt
        push bc
        call CHSNS
        jr z,.n
        call CHGET
        pop bc
        ld b,20
        jr .l
.n:     pop bc
        djnz .l
        ret

; ---------------------------------------------------------------- カーソルキー / スティック
stick:  xor a
        call GTSTCK
        or a
        jr nz,.s
        inc a
        call GTSTCK
.s:     ld b,a
        ld a,(laststk)
        cp b
        jr z,.same
        ld a,b
        ld (laststk),a
        or a
        jr z,.rel
        ld a,15
        ld (repcnt),a
        jr .act
.same:  ld a,b
        or a
        ret z
        ld hl,repcnt
        dec (hl)
        ret nz
        ld (hl),4
.act:   ld a,(laststk)
        ld hl,(stkfn)
        jp (hl)
.rel:   ret

; ランチャーの一覧でのスティック (A = 方向)
l_stk:  ld b,a
        ld a,(napps)
        or a
        ret z
        ld a,b
        cp 1
        jp z,cur_up
        cp 5
        jp z,cur_down
        ret

cur_up: ld a,(cur)
        or a
        ret z
        dec a
        jr cur_move
cur_down:
        ld a,(cur)
        inc a
        ld hl,napps
        cp (hl)
        ret nc
cur_move:
        call cur_move0
        jp draw_ip              ; 右下の場所も選んだアプリに合わせる
cur_move0:
        ld b,a
        ld a,(cur)
        ld (oldcur),a
        ld a,b
        ld (cur),a
        ld a,(top)
        ld c,a
        ld a,b
        cp c
        jr nc,.n1
        ld (top),a
        jp draw_list
.n1:    sub c
        cp LROWS
        jr c,.same
        ld a,b
        sub LROWS - 1
        ld (top),a
        jp draw_list
.same:  ld a,(oldcur)
        call draw_row
        ld a,(cur)
        jp draw_row

; ---------------------------------------------------------------- 画面
draw_all:
        call cls_navy
        call frame
        call draw_info
        call draw_status
        call draw_list
        call draw_keys
        call draw_ip
        ld a,0FFh
        ld (clklast),a
        jp clock

cls_navy:
        ld hl,0
        ld (fx),hl
        ld (fy),hl
        ld hl,512
        ld (fw),hl
        ld hl,212
        ld (fh),hl
        ld a,NAVY * 17
        ld (fcol),a
        jp fill

; 枠: 0-5 行目 (情報、右に時計)、5-7 行目 (自動起動など)
frame:  ld a,A_LBL
        ld (tattr),a
        ld c,0
        ld a,G_TL
        ld d,G_TT
        ld e,G_TR
        call hrule
        ld c,5
        ld a,G_LT
        ld d,G_BT
        ld e,G_RT
        call hrule
        ld c,7
        ld a,G_BL
        ld d,G_H
        ld e,G_BR
        call hrule
        ld c,1
.v:     push bc
        ld b,0
        call vbar
        ld b,70
        call vbar
        ld b,84
        call vbar
        pop bc
        inc c
        ld a,c
        cp 5
        jr nz,.v
        ld c,6
        ld b,0
        call vbar
        ld b,84
        call vbar
        ld bc,(COLS - 25) / 2 * 256 + 0     ; ロゴは真ん中 (25 文字)
        ld a,A_TXT
        call at
        ld hl,s_title
        jp text

; C 行目に横線 (左端 A、70 桁目 D、右端 E)
hrule:  push de
        ld hl,linebuf
        ld (hl),a
        inc hl
        ld b,COLS - 2
.l:     ld (hl),G_H
        inc hl
        djnz .l
        pop de
        ld (hl),e
        ld a,d
        ld (linebuf + 70),a
        ld a,COLS
        ld (rn),a
        xor a
        ld (tcol),a
        ld a,c
        ld (trow),a
        jp render

; (B, C) に │
vbar:   push bc
        ld a,b
        ld (tcol),a
        ld a,c
        ld (trow),a
        ld a,G_V
        call chr
        pop bc
        ret

draw_info:
        ; 1 行目: ディスク (今のドライブ) の容量
        ld bc,2 * 256 + 1
        ld a,A_LBL
        call at
        ld hl,s_disk
        call text
        ld bc,9 * 256 + 1
        ld a,A_TXT
        call at
        ld hl,diskname
        ld b,15
        call textn
        ld a,(capok)
        or a
        jp z,.nocap
        ld bc,24 * 256 + 1
        ld a,A_LBL
        call at
        ld hl,s_used
        call text
        ld hl,kbused
        ld bc,27 * 256 + 1
        call kbat
        ld bc,38 * 256 + 1
        ld a,A_LBL
        call at
        ld hl,s_free
        call text
        ld hl,kbfree
        ld bc,40 * 256 + 1
        call kbat
        ld bc,51 * 256 + 1
        ld a,A_LBL
        call at
        ld hl,s_total
        call text
        ld hl,kbtotal
        ld bc,57 * 256 + 1
        call kbat
        ; 2 行目: 使用率の棒
        ld bc,2 * 256 + 2
        ld a,A_LBL
        call at
        ld hl,s_rate
        call text
        ld bc,9 * 256 + 2
        ld a,A_LBL
        call at
        ld a,(barn)
        or a
        jr z,.b0
        ld b,a
        ld a,G_FULL
        call rep
.b0:    ld a,A_DIM
        ld (tattr),a
        ld a,(barn)
        ld b,a
        ld a,40
        sub b
        jr z,.b1
        ld b,a
        ld a,G_EMPTY
        call rep
.b1:    ld a,(pct)
        call num8
        ld hl,numbuf
        call strend
        ld (hl),'%'
        inc hl
        ld (hl),0
        ld bc,50 * 256 + 2
        ld a,A_TXT
        call at
        ld hl,numbuf
        ld b,5
        call textr
        jr .drv
.nocap: ld bc,24 * 256 + 1
        ld a,A_DIM
        call at
        ld hl,s_nocap
        call text
.drv:   ; 3 行目: ドライブ
        ld bc,2 * 256 + 3
        ld a,A_LBL
        call at
        ld hl,s_drive
        call text
        ld bc,9 * 256 + 3
        ld a,A_TXT
        call at
        ld hl,drvstr
        ld b,60
        call textn
        ; 4 行目: スロット
        ld bc,2 * 256 + 4
        ld a,A_LBL
        call at
        ld hl,s_slot
        call text
        ld bc,9 * 256 + 4
        ld a,A_TXT
        call at
        ld hl,slotstr
        ld b,60
        call textn
        ; 時計の枠の 4 行目: 機種と本体のメモリ ("MSX2+ 64KB")
        call wl_init
        ld a,(MSXVER)
        ld hl,s_msx2
        cp 1
        jr z,.m
        ld hl,s_msx2p
        cp 2
        jr z,.m
        ld hl,s_turbor
.m:     call app_str
        ld hl,(memkb)
        call num16
        ld hl,numbuf
        call app_str
        ld hl,s_kb
        call app_str
        ld bc,71 * 256 + 4
        ld a,A_TXT
        call at
        ld hl,wline
        ld b,12
        jp textr

; HL の KB (3 バイト) を (B, C) に右寄せ 10 桁で "123,456KB"
kbat:   ld a,'K'
        ld e,10
        jr unitat
; HL の MB (3 バイト) を (B, C) に右寄せ 8 桁で "3,776MB"
mbat:   ld a,'M'
        ld e,8
unitat: push bc
        push de
        push af
        call ld24
        call fmt24
        ld hl,numbuf
        call strend
        pop af
        ld (hl),a
        inc hl
        ld (hl),'B'
        inc hl
        ld (hl),0
        pop de
        pop bc
        push de
        ld a,A_TXT
        call at
        pop de
        ld hl,numbuf
        ld b,e
        jp textr

; 6 行目: アプリの数 (ESERAMair / SD カード / 全部) と SD カードの空き
;  SD カードの空きは SD リンクが終わるときに書いた AIRDESK.SDC のもの (数えると数秒かかるので、ここでは数えない)
draw_status:
        call count_loc          ; -> B = ESERAMair、C = SD カード
        push bc
        ld bc,2 * 256 + 6
        ld a,A_LBL
        call at
        ld hl,s_eseram
        call text
        ld a,':'
        call chr
        pop bc
        push bc
        ld a,b
        ld bc,12 * 256 + 6
        call cntat
        ld bc,19 * 256 + 6
        ld a,A_LBL
        call at
        ld hl,s_sdc
        call text
        pop bc
        ld a,c
        ld bc,22 * 256 + 6
        call cntat
        ld bc,29 * 256 + 6
        ld a,A_LBL
        call at
        ld hl,s_sdcard
        call text
        ld a,(sdcok)
        or a
        jr nz,.cap
        ld bc,36 * 256 + 6
        ld a,A_DIM
        call at
        ld hl,s_sdnone
        call text
        jr .apps
.cap:   ld bc,36 * 256 + 6
        ld a,A_TXT
        call at
        ld hl,sdcdrv
        call text
        ld bc,39 * 256 + 6
        ld a,A_LBL
        call at
        ld hl,s_free
        call text
        ld hl,sdfree
        ld bc,41 * 256 + 6
        call mbat
        ld bc,50 * 256 + 6
        ld a,A_LBL
        call at
        ld hl,s_total
        call text
        ld hl,sdtot
        ld bc,55 * 256 + 6
        call mbat
.apps:  ld bc,66 * 256 + 6
        ld a,A_LBL
        call at
        ld hl,s_apps
        call text
        ld a,(napps)
        ld bc,72 * 256 + 6
; A 個を (B, C) に右寄せ 3 桁で "  5 ｺ"
cntat:  push bc
        call num8
        pop bc
        ld a,A_TXT
        call at
        ld hl,numbuf
        ld b,3
        call textr
        ld hl,s_ko
        jp text

; アプリの場所を数える -> B = ESERAMair (場所なし・W = 作業フォルダだけ SD)、C = SD カード (S・D)
count_loc:
        ld bc,0
        ld a,(napps)
        or a
        ret z
        ld e,0
.l:     push bc
        push de
        ld a,e
        call loc_of
        pop de
        pop bc
        jr z,.a
        cp 'S'
        jr z,.s
        cp 'D'
        jr z,.s
.a:     inc b
        jr .n
.s:     inc c
.n:     inc e
        ld a,(napps)
        cp e
        jr nz,.l
        ret

; AIRDESK.SDC ("B: <空き MB> <全体 MB>") を読む -> sdcok / sdcdrv / sdfree / sdtot
;  (変数はファイルに入らない場所にあるので、初めの値はここで書く)
sdc_load:
        xor a
        ld (sdcok),a
        ld (sdcdrv + 2),a
        ld (sdfree + 2),a
        ld (sdtot + 2),a
        ld a,':'
        ld (sdcdrv + 1),a
        ld hl,n_sdc
        call f_open
        ret nz
        ld de,sdcbuf
        ld hl,SDCMAX
        call f_read
        push hl
        call f_close
        pop hl
        ld de,sdcbuf
        add hl,de
        ld (hl),0
        ld hl,sdcbuf
        ld a,(hl)
        cp 'A'
        ret c
        cp 'I'
        ret nc
        ld (sdcdrv),a
        inc hl
        ld a,(hl)
        cp ':'
        ret nz
        inc hl
        call .num
        ret c
        ld (sdfree),de
        call .num
        ret c
        ld (sdtot),de
        ld a,1
        ld (sdcok),a
        ret
.num:   ld a,(hl)               ; 空白を飛ばして数字 -> DE (なければ Cy)
        cp ' '
        jr nz,.d
        inc hl
        jr .num
.d:     sub '0'
        ret c
        cp 10
        ccf
        ret c
        call atoi
        or a                    ; atoi は区切りの字で Cy が立つことがあるので消す
        ret

draw_list:
        ld a,(napps)
        or a
        jr nz,.rows
        ld bc,6 * 256 + 11
        ld a,A_TXT
        call at
        ld hl,s_noapp1
        call text
        ld bc,6 * 256 + 13
        ld a,A_DIM
        call at
        ld hl,s_noapp2
        jp text
.rows:  ld c,0
.l:     push bc
        ld a,(top)
        add a,c
        ld hl,napps
        cp (hl)
        jr nc,.blank
        call draw_row
        jr .n
.blank: ld a,c
        add a,LTOP
        ld c,a
        ld b,1
        ld d,82
        ld e,1
        ld a,NAVY
        call fillcells
.n:     pop bc
        inc c
        ld a,c
        cp LROWS
        jr nz,.l
        ; スクロールの印
        ld bc,83 * 256 + LTOP
        ld a,A_CLK
        call at
        ld a,(top)
        or a
        ld a,' '
        jr z,.u
        ld a,G_UP
.u:     call chr
        ld bc,83 * 256 + LTOP + LROWS - 1
        ld a,A_CLK
        call at
        ld a,(top)
        add a,LROWS
        ld hl,napps
        cp (hl)
        ld a,' '
        jr nc,.d
        ld a,G_DN
.d:     jp chr

; A 番のアプリの行 (見えていなければ何もしない)
draw_row:
        ld (rowapp),a
        ld b,a
        ld a,(top)
        ld c,a
        ld a,b
        sub c
        ret c
        cp LROWS
        ret nc
        add a,LTOP
        ld (rowy),a
        ld a,(cur)
        cp b
        ld a,NAVY
        jr nz,.bg
        ld a,MAGENTA
.bg:    ld (rowbg),a
        ld b,1
        ld a,(rowy)
        ld c,a
        ld d,82
        ld e,1
        ld a,(rowbg)
        call fillcells
        ld a,(rowapp)
        call app_ptrs
        push hl
        push de
        ; 場所で色と印を変える (ESERAMair = 今までどおり、SD カード = 緑の「SD」、SD カードの DSK = 黄の「DK」)
        ld a,(rowapp)
        call loc_of
        ld (rowk),a
        call kind_fg
        ld (rowfg),a
        ld a,(rowy)
        ld c,a
        ld b,4
        ld a,(rowk)
        call kind_mark          ; -> A = 印 (なければ Z)
        jr z,.ic
        ld (tmp),a
        ld a,(rowfg)
        call rowat
        ld a,(tmp)
        call chr
        pop de
        pop hl
        push hl
        push de
        jr .nm
.ic:    pop de
        pop hl
        push hl
        push de
        call icon_of
        push af
        ld a,(rowy)
        ld c,a
        ld b,4
        ld a,CYAN * 16
        call rowat
        pop af
        call chr
.nm:    pop de
        call split
        ld a,(rowy)
        ld c,a
        ld b,6
        ld a,(rowfg)
        call rowat
        ld hl,namebuf
        ld b,24
        call textn
        ld a,(rowy)
        ld c,a
        ld b,31
        ld a,(rowfg)
        call rowat
        ld hl,descbuf
        ld b,34
        call textn
        ; 場所 (A: / SD / DSK) と ID
        ld a,(rowk)
        call kind_pre
        push hl
        ld a,(rowy)
        ld c,a
        ld b,66
        call id_fg
        call rowat
        pop hl
        ld b,4
        call textn
        pop hl
        ld a,(rowy)
        ld c,a
        ld b,70
        call id_fg
        call rowat
        ld b,8
        jp textn

; 一覧の ID と場所の色 (ESERAMair のアプリは灰、選んでいれば白。SD カードのものはその色)
id_fg:  ld a,(rowk)
        cp 'S'
        jr z,.k
        cp 'D'
        jr z,.k
        ld a,(rowbg)
        cp MAGENTA
        ld a,GRAY * 16
        ret nz
        ld a,WHITE * 16
        ret
.k:     ld a,(rowfg)
        ret

; 場所の種類 A -> A = 文字の色 (上位 4 ビット)
kind_fg:
        cp 'S'
        ld a,GREEN * 16
        ret z
        ld a,(rowk)
        cp 'D'
        ld a,YELLOW * 16
        ret z
        ld a,WHITE * 16
        ret

; 場所の種類 A -> A = アイコンの欄に出す印 (ESERAMair のもの・作業フォルダは Z = アイコンのまま)
kind_mark:
        cp 'S'
        ld a,G_SD
        jr z,.y
        ld a,(rowk)
        cp 'D'
        ld a,G_DISK
        jr z,.y
        xor a
        ret
.y:     or a                    ; NZ
        ret

; 場所の種類 A -> HL = ID の前に出す文字
kind_pre:
        ld hl,s_p_sd
        cp 'S'
        ret z
        ld hl,s_p_dsk
        cp 'D'
        ret z
        ld hl,s_p_a
        ret

; A 番のアプリの場所 -> HL = 場所の欄 (1 文字目が種類)、A = 種類 (欄がなければ 0 で Z)
loc_of: ld l,a
        ld h,0
        add hl,hl
        ld de,app_loc
        add hl,de
        ld a,(hl)
        inc hl
        ld h,(hl)
        ld l,a
        or h
        ret z
        ld a,(hl)
        or a
        ret

; 行の背景色 (rowbg) と前景 A (上位 4 ビット) で (B, C) に
rowat:  ld e,a
        ld a,(rowbg)
        or e
        jp at

; HL = ID -> A = アイコンの文字 (HL は変えない)
icon_of:
        push hl
        ld de,s_id_deck
        call streq
        ld a,G_NOTE
        jr z,.r
        pop hl
        push hl
        ld de,s_id_frame
        call streq
        ld a,G_PIC
        jr z,.r
        pop hl
        push hl
        ld de,s_id_key
        call streq
        ld a,G_KEYB
        jr z,.r
        ld a,G_APP
.r:     pop hl
        ret

; 25 行目: キーの説明 (FD 風)
draw_keys:
        ld hl,keys
; HL の表 (キー 0 説明 0 ...、0 で終わり)
keybar: push hl
        ld bc,1 * 256 + 25
        ld a,A_KEY
        call at
        pop hl
.l:     ld a,(hl)
        or a
        ret z
        ld a,A_KEY
        ld (tattr),a
        push hl
        call text
        pop hl
        call strskip
        ld a,A_FN
        ld (tattr),a
        push hl
        call text
        pop hl
        call strskip
        ld a,A_TXT
        ld (tattr),a
        push hl
        ld a,' '
        call chr
        pop hl
        jr .l

; 25 行目の右端: 選んでいるアプリが SD カードのものならその場所、ほかは ESERAMair の IP アドレス (わからなければ出さない)
;  キーの説明は 56 桁目までなので、58 桁目から右を使う
draw_ip:
        ld bc,58 * 256 + 25
        ld de,(COLS - 58) * 256 + 1
        ld a,NAVY
        call fillcells
        ld a,(napps)
        or a
        jr z,.ip
        ld a,(cur)
        call loc_of
        jr z,.ip
        ld (rowk),a
        inc hl                  ; パス
        ld (tmpp2),hl
        ld hl,s_c_where
        cp 'W'
        jr nz,.lb
        ld hl,s_c_work
.lb:    ld (tmpp),hl
        call strlen             ; C = 見出しの長さ
        ld a,COLS - 59          ; 58-83 桁の 26 桁に収める
        sub c
        ld d,a                  ; D = パスに使える桁数
        ld hl,(tmpp2)
        call strlen             ; C = パスの長さ (HL は終わりの 0)
        ld a,d
        cp c
        jr nc,.fit
        ld e,d                  ; 長すぎる: 後ろの D 文字だけ出す
        ld d,0
        or a
        sbc hl,de
        ld (tmpp2),hl
.fit:   ld hl,(tmpp)
        call strlen
        ld b,c
        ld hl,(tmpp2)
        call strlen
        ld a,b
        add a,c
        ld b,a
        ld a,COLS - 1
        sub b
        ld b,a
        ld c,25
        ld a,A_LBL
        call at
        ld hl,(tmpp)
        call text
        ld a,(rowk)
        cp 'D'
        ld a,YELLOW * 16 + NAVY
        jr z,.pc
        ld a,GREEN * 16 + NAVY
.pc:    ld (tattr),a
        ld hl,(tmpp2)
        jp text
.ip:    ld hl,ipbuf
        ld a,(hl)
        or a
        ret z
        ld b,0
.n:     ld a,(hl)
        or a
        jr z,.w
        inc hl
        inc b
        jr .n
.w:     ld a,COLS - 4
        sub b                   ; "IP " + アドレス + 右に 1 桁あける
        ld b,a
        ld c,25
        ld a,A_LBL
        call at
        ld hl,s_ip
        call text
        ld a,A_TXT
        ld (tattr),a
        ld hl,ipbuf
        jp text

; ESERAMair の IP アドレスを TCP/IP UNAPI (ESERAMair の Nextor ドライバ、FW v1.4 から) で調べて ipbuf に
;  "192.168.1.9" の形で入れる。UNAPI がない・ROM でない・エラー・0.0.0.0 なら ipbuf は空のまま
ip_get:
        xor a
        ld (ipbuf),a
        ld a,(HOKVLD)
        rrca
        ret nc
        ld hl,s_tcpip
        ld de,ARG
        ld bc,7
        ldir
        xor a
        ld b,a
        ld de,2222h
        call EXTBIO             ; -> B = 見つかった数
        ld a,b
        or a
        ret z
        ld hl,s_tcpip           ; ARG がこわされていてもいいように置き直す
        ld de,ARG
        ld bc,7
        ldir
        ld a,1
        ld de,2222h
        call EXTBIO             ; -> A = スロット、B = セグメント (FFh = ROM)、HL = 入口
        ld (ipent),hl
        ld c,a
        ld a,h
        cp 0C0h
        jr nc,.p3               ; ページ 3 なら直接呼ぶ
        ld a,b
        inc a
        ret nz                  ; マッパーの RAM にあるものは呼ばない
        push hl
        pop ix
        ld h,c
        ld l,0
        push hl
        pop iy
        ld a,2                  ; TCPIP_GET_IPINFO
        ld b,1                  ; 自分の IP アドレス
        call CALSLT
        ei
        jr .got
.p3:    ld a,2
        ld b,1
        call .jp
.got:   or a
        ret nz                  ; エラー
        ld (ipraw),hl           ; L.H.E.D の順
        ld (ipraw + 2),de
        ld a,h
        or l
        or d
        or e
        ret z                   ; まだ決まっていない (0.0.0.0)
        ld hl,ipraw
        ld de,ipbuf
        ld b,4
.o:     push bc
        push hl
        push de
        ld l,(hl)
        ld h,0
        call num16              ; -> numbuf
        pop de
        ld hl,numbuf
.c:     ld a,(hl)
        or a
        jr z,.cd
        ld (de),a
        inc hl
        inc de
        jr .c
.cd:    ld a,'.'
        ld (de),a
        inc de
        pop hl
        inc hl
        pop bc
        djnz .o
        dec de
        xor a
        ld (de),a               ; 最後の "." を消す
        ret
.jp:    ld hl,(ipent)
        jp (hl)

; 時計 (変わったときだけ描く)。clklast を FFh にすると必ず描く
clock:  call rtc_read           ; -> clkbuf "2026-12-05" 0 "22:58" 0 (合っていなければ空白)
        ld hl,clkbuf
        ld de,clklast
        ld b,17
.c:     ld a,(de)
        cp (hl)
        jr nz,.draw
        inc hl
        inc de
        djnz .c
        ret
.draw:  ld hl,clkbuf
        ld de,clklast
        ld bc,17
        ldir
        ld bc,72 * 256 + 1
        ld a,A_CLK
        call at
        ld hl,clkbuf
        ld b,11
        call textn
        ld bc,72 * 256 + 2
        ld a,A_CLK
        call at
        ld hl,clkbuf + 11
        ld b,11
        jp textn

; ---------------------------------------------------------------- 文字の描画
; (B, C) = 桁・行、A = 色 -> 次の描画の位置と色
at:     ld (tattr),a
        ld a,b
        ld (tcol),a
        ld a,c
        ld (trow),a
        ret

; HL の文字列 (0 で終わる) を描く
text:   ld de,linebuf
        ld b,0
.l:     ld a,(hl)
        or a
        jr z,.e
        inc hl
        ld (de),a
        inc de
        inc b
        ld a,b
        cp COLS
        jr c,.l
.e:     ld a,b
        ld (rn),a
        or a
        ret z
        jp render

; HL の文字列を B 桁ちょうどに (足りなければ空白)
textn:  ld de,linebuf
        ld c,b
.l:     ld a,(hl)
        or a
        jr z,.pad
        inc hl
        ld (de),a
        inc de
        djnz .l
        jr .e
.pad:   ld a,' '
.p:     ld (de),a
        inc de
        djnz .p
.e:     ld a,c
        ld (rn),a
        jp render

; HL の文字列を B 桁に右寄せ
textr:  push hl
        call strlen             ; C = 長さ (B はそのまま)
        pop hl
        ld a,b
        sub c
        jp c,textn
        jr z,.s
        push hl
        ld b,a
        ld a,' '
        call rep
        pop hl
.s:     jp text

; 1 文字
chr:    ld (linebuf),a
        ld a,1
        ld (rn),a
        jp render

; 文字 A を B 個
rep:    ld hl,linebuf
        ld c,b
.l:     ld (hl),a
        inc hl
        djnz .l
        ld a,c
        ld (rn),a
        jp render

; linebuf の rn 文字を (tcol, trow) に tattr の色で描き、tcol を進める
;  VRAM の番地 = (行 x 8 + ライン) x 256 + 桁 x 3 (1 文字 = 6 ドット = 3 バイト)
render: call vdp_wait
        ld a,(tattr)
        ld c,a
        and 0Fh
        ld e,a                  ; 背景
        ld a,c
        rrca
        rrca
        rrca
        rrca
        and 0Fh
        ld d,a                  ; 前景
        ld a,e
        rlca
        rlca
        rlca
        rlca
        ld c,a
        or e
        ld (ctab + 0),a         ; 背景 背景
        ld a,c
        or d
        ld (ctab + 1),a         ; 背景 前景
        ld a,d
        rlca
        rlca
        rlca
        rlca
        ld c,a
        or e
        ld (ctab + 2),a         ; 前景 背景
        ld a,c
        or d
        ld (ctab + 3),a         ; 前景 前景
        ld a,(trow)
        add a,a
        add a,a
        add a,a
        ld (rhi),a
        ld a,(tcol)
        ld b,a
        add a,a
        add a,b
        ld (rlo),a
        xor a
        ld (rline),a
.ln:    ld a,(rhi)
        ld hl,rline
        add a,(hl)
        ld h,a
        ld a,(rlo)
        ld l,a
        call vaddr
        ld hl,font
        ld a,(rline)
        ld e,a
        ld d,0
        add hl,de
        ld (rfont),hl
        ld a,(rn)
        ld b,a
        ld de,linebuf
.ch:    ld a,(de)
        inc de
        ld l,a
        ld h,0
        add hl,hl
        add hl,hl
        add hl,hl
        push bc
        ld bc,(rfont)
        add hl,bc
        ld c,(hl)               ; この行のドット
        ld h,high ctab
        ld a,c
        rlca
        rlca
        and 3
        add a,low ctab
        ld l,a
        ld a,(hl)
        out (98h),a
        ld a,c
        rrca
        rrca
        rrca
        rrca
        and 3
        add a,low ctab
        ld l,a
        ld a,(hl)
        out (98h),a
        ld a,c
        rrca
        rrca
        and 3
        add a,low ctab
        ld l,a
        ld a,(hl)
        out (98h),a
        pop bc
        djnz .ch
        ld hl,rline
        inc (hl)
        ld a,(hl)
        cp 8
        jr nz,.ln
        ld a,(tcol)
        ld hl,rn
        add a,(hl)
        ld (tcol),a
        ret

; VRAM の書き込み番地を HL に (64KB 未満)
vaddr:  di
        ld a,h
        rlca
        rlca
        and 3
        out (99h),a
        ld a,80h + 14
        out (99h),a
        ld a,l
        out (99h),a
        ld a,h
        and 3Fh
        or 40h
        out (99h),a
        ei
        ret

; VDP のコマンドが終わるのを待つ (S#2 の CE)
vdp_wait:
        di
        ld a,2
        out (99h),a
        ld a,80h + 15
        out (99h),a
.w:     in a,(99h)
        rrca
        jr c,.w
        xor a
        out (99h),a
        ld a,80h + 15
        out (99h),a
        ei
        ret

; (B, C) から幅 D 桁・高さ E 行を色 A で塗る
fillcells:
        push af
        push de
        ld l,b
        ld h,0
        call x6
        ld (fx),hl
        ld a,c
        add a,a
        add a,a
        add a,a
        ld l,a
        ld h,0
        ld (fy),hl
        pop de
        push de
        ld l,d
        ld h,0
        call x6
        ld (fw),hl
        pop de
        ld a,e
        add a,a
        add a,a
        add a,a
        ld l,a
        ld h,0
        ld (fh),hl
        pop af
        ld b,a
        rlca
        rlca
        rlca
        rlca
        or b
        ld (fcol),a
        ; そのまま fill へ

; HMMV (fx, fy, fw, fh, fcol)
fill:   call vdp_wait
        di
        ld a,36
        out (99h),a
        ld a,80h + 17
        out (99h),a
        ld hl,fx
        ld bc,11 * 256 + 9Bh
        otir
        ei
        ret

x6:     add hl,hl
        ld d,h
        ld e,l
        add hl,hl
        add hl,de
        ret

gfx_init:
        ld hl,(CGTABL)
        ld de,font
        ld bc,2048
        ldir
        ld hl,glyphs
        ld de,font + 8
        ld bc,NGLYPH * 8
        ldir
        ld a,(RG9SAV)           ; 212 ライン
        or 80h
        ld b,a
        ld c,9
        call WRTVDP
        ld hl,pal_ui
        jr set_pal
gfx_exit:
        ld hl,pal_def
; HL = (番号, RB, G) の並び、FFh で終わり
set_pal:
        ld a,(hl)
        cp 0FFh
        ret z
        di
        out (99h),a
        ld a,80h + 16
        out (99h),a
        inc hl
        ld a,(hl)
        out (9Ah),a
        inc hl
        ld a,(hl)
        out (9Ah),a
        ei
        inc hl
        jr set_pal

; ---------------------------------------------------------------- 時計 (RTC)
rtc_rd: ld a,c
        out (0B4h),a
        in a,(0B5h)
        and 0Fh
        ret
rtc_wr: push af
        ld a,c
        out (0B4h),a
        pop af
        out (0B5h),a
        ret

; clkbuf に "2026-12-05",0,"22:58",0 (合っていなければ空白)
rtc_read:
    IFDEF DIAG
        ld a,(DSKIP)
        bit 2,a
        jr nz,.bad
    ENDIF
        ld c,0Dh
        ld a,08h                ; ブロック 0、時計は動かす
        call rtc_wr
        ld c,12
        call rtc_rd
        ld b,a
        add a,a
        add a,a
        add a,b
        add a,a                 ; x10
        ld b,a
        ld c,11
        call rtc_rd
        add a,b                 ; 年 (1980 年から)
        cp 46
        jr c,.bad
        sub 20                  ; 20xx の xx
        ld hl,clkbuf
        ld (hl),'2'
        inc hl
        ld (hl),'0'
        inc hl
        call dig2
        ld (hl),'-'
        inc hl
        ld c,10
        call rtc_dig
        ld c,9
        call rtc_dig
        ld (hl),'-'
        inc hl
        ld c,8
        call rtc_dig
        ld c,7
        call rtc_dig
        ld (hl),0
        inc hl
        ld c,5
        call rtc_dig
        ld c,4
        call rtc_dig
        ld (hl),':'
        inc hl
        ld c,3
        call rtc_dig
        ld c,2
        call rtc_dig
        ld (hl),0
        ret
.bad:   ld hl,clkbuf
        ld b,17
.b:     ld (hl),' '
        inc hl
        djnz .b
        xor a
        ld (clkbuf + 10),a
        ld (clkbuf + 16),a
        ret
rtc_dig:
        call rtc_rd
        add a,'0'
        ld (hl),a
        inc hl
        ret
; A (0-99) を 2 桁で (HL) へ
dig2:   ld b,'0'
.t:     cp 10
        jr c,.o
        sub 10
        inc b
        jr .t
.o:     ld (hl),b
        inc hl
        add a,'0'
        ld (hl),a
        inc hl
        ret

; HL = "HH:MM:SS YY/MM/DD" で RTC を合わせる。形がおかしければ NZ
rtc_set:
        push hl
        ld de,tmask
        ld b,17
.chk:   ld a,(de)
        or a
        jr z,.dg
        cp (hl)
        jr nz,.ng
        jr .nx
.dg:    ld a,(hl)
        sub '0'
        cp 10
        jr nc,.ng
.nx:    inc hl
        inc de
        djnz .chk
        pop hl
        ld c,0Dh
        ld a,01h                ; ブロック 1: 24 時間制、うるう年
        call rtc_wr
        ld c,0Ah
        ld a,1
        call rtc_wr
        push hl
        ld de,9
        add hl,de
        call num2               ; YY
        add a,20
        cp 100
        jr c,.y
        sub 100
.y:     ld (tyear),a
        and 3
        ld c,0Bh
        call rtc_wr
        ld c,0Dh
        xor a                   ; ブロック 0、時計を止めて書く
        call rtc_wr
        pop hl
        ld de,tpos
        ld b,10
.w:     ld a,(de)               ; 文字の位置
        inc de
        push hl
        push de
        ld e,a
        ld d,0
        add hl,de
        ld a,(hl)
        sub '0'
        pop de
        ld c,a
        ld a,(de)               ; レジスタ
        inc de
        push de
        ld d,c
        ld c,a
        ld a,d
        call rtc_wr
        pop de
        pop hl
        djnz .w
        ld a,(tyear)
        ld b,0
.yt:    cp 10
        jr c,.yo
        sub 10
        inc b
        jr .yt
.yo:    ld c,11
        call rtc_wr
        ld a,b
        ld c,12
        call rtc_wr
        ld c,0Dh
        ld a,08h
        call rtc_wr
        xor a
        ret
.ng:    pop hl
        or 1
        ret
; HL の 2 桁の数字 -> A
num2:   ld a,(hl)
        sub '0'
        ld b,a
        add a,a
        add a,a
        add a,b
        add a,a
        ld b,a
        inc hl
        ld a,(hl)
        sub '0'
        add a,b
        ret

; ---------------------------------------------------------------- PC からの依頼 (AIRDESK.REQ)
req_due:
        ld hl,(JIFFY)
        ld de,(rt0)
        or a
        sbc hl,de
        ld de,(ht)
        or a
        sbc hl,de
        ret c
req_poll:
        ld hl,(JIFFY)
        ld (rt0),hl
        ld hl,90
        ld (ht),hl
        call aq_read
        ret c
        ld hl,aq_buf
        ld de,aq_s_magic
        call aq_match
        ret nz
        ld de,aq_seq
        ld b,8
.s:     ld a,(hl)
        cp '!'
        jr c,.se
        ld (de),a
        inc hl
        inc de
        djnz .s
.se:    xor a
        ld (de),a
        push hl
        ld hl,aq_seq
        ld de,aq_last
        call streq
        pop hl
        ret z                   ; 前と同じ番号 = 処理済み
        push hl
        ld hl,aq_seq
        ld de,aq_last
        ld bc,9
        ldir
        pop hl
        ld a,(ir)
        or a
        ret nz
        call skipsp
        ld de,s_q_hold
        call aq_match
        jr z,.hold
        ld de,s_q_quit
        call aq_match
        jr z,.quit
        ld de,s_q_time
        call aq_match
        jr z,.time
        ld de,s_q_runx          ; RUNX は RUN より先に (前が同じなので)
        call aq_match
        jr z,.runx
        ld de,s_q_run
        call aq_match
        jr z,.run
        ld de,s_q_load
        call aq_match
        jr z,.load
        ld hl,s_a_cmd
        jp aq_answer
.load:  ld a,1                  ; 一覧に戻ったときに読み直す
        ld (reload),a
        ld hl,s_a_ok
        jp aq_answer
.quit:  ld hl,s_a_menu
        jp aq_answer
.hold:  call skipsp
        call atoi               ; -> DE
        ld hl,1000
        or a
        sbc hl,de
        jr nc,.h
        ld de,1000
.h:     ld h,d
        ld l,e
        add hl,hl
        add hl,hl
        ld d,h
        ld e,l
        add hl,hl
        add hl,hl
        add hl,hl
        add hl,hl               ; x64
        or a
        sbc hl,de               ; x60
        ld (ht),hl
        ld hl,s_a_hold
        jp aq_answer
.time:  call skipsp
        call rtc_set
        ld hl,s_a_ok
        jr z,.t
        ld hl,s_a_cmd
.t:     call aq_answer
        ld a,0FFh
        ld (clklast),a
        jp clock
.runx:  ld a,2                  ; 一覧にない隠れたアプリ (SDLINK など): <ID>.APP をそのまま起動する
        jr .rid
.run:   ld a,1
.rid:   ld (runk),a
        call skipsp
        ld de,tmpid
        ld b,8
.r:     ld a,(hl)
        cp '!'
        jr c,.re
        ld (de),a
        inc hl
        inc de
        djnz .r
.re:    xor a
        ld (de),a
        ld a,(runk)
        cp 2
        jr nz,.cat
        ld a,(tmpid)
        or a
        jr z,.noapp
        ld hl,s_a_ok
        call aq_answer
        ld a,2
        ld (launch),a
        ret
.cat:   ld a,(napps)
        or a
        jr z,.noapp
        ld b,a
        ld c,0
.f:     push bc
        ld a,c
        call app_ptrs
        ld de,tmpid
        call streq
        pop bc
        jr z,.found
        inc c
        djnz .f
.noapp: ld hl,s_a_noapp
        jp aq_answer
.found: ld a,c
        ld (cur),a
        ld hl,s_a_ok
        call aq_answer
        ld a,1
        ld (launch),a
        ret

skipsp: ld a,(hl)
        cp ' '
        ret nz
        inc hl
        jr skipsp

; HL の 10 進数 -> DE
atoi:   ld de,0
.d:     ld a,(hl)
        sub '0'
        ret c
        cp 10
        ret nc
        push hl
        ld h,d
        ld l,e
        add hl,hl
        add hl,hl
        add hl,de
        add hl,hl
        ld e,a
        ld d,0
        add hl,de
        ex de,hl
        pop hl
        inc hl
        jr .d

; ---------------------------------------------------------------- AIRDESK.CAT
; PC が書き直した AIRDESK.CAT を読み直して描き直す (LOAD の依頼。タイトルを変えたときなど)
cat_reload:
        xor a
        ld (reload),a
        call cat_load
        call sdc_load
        ld a,(napps)
        ld b,a
        ld a,(cur)
        cp b
        jr c,.c
        xor a
        ld (cur),a
        ld (top),a
.c:     jp draw_all

; 読む -> Cy = ない
cat_load:
        xor a
        ld (napps),a
        ld hl,n_cat
        call f_open
        scf
        ret nz
        ld de,catbuf
        ld hl,CATMAX
        call f_read
        push hl
        call f_close
        pop hl
        ld de,catbuf
        add hl,de
        ld (hl),0
        ld hl,catbuf
        call getline            ; AIRDESK1
        call getline            ; 2 行目 (前の版の自動起動の ID。使わない)
        call getline            ; 3 行目 (前の版の待ち秒数。使わない)
.app:   ld a,(hl)
        or a
        jr z,.done
        call getline            ; DE = 行
        push hl
        ld h,d
        ld l,e
.c:     ld a,(hl)
        or a
        jr z,.skip
        cp ','
        jr z,.comma
        inc hl
        jr .c
.comma: ld a,l
        cp e
        jr nz,.ok
        ld a,h
        cp d
        jr z,.skip              ; ID がない
.ok:    ld (hl),0
        inc hl
        ld a,(napps)
        cp MAXAPP
        jr nc,.skip
        push hl
        ld l,a
        ld h,0
        add hl,hl
        ld b,h
        ld c,l
        ld hl,app_id
        add hl,bc
        ld (hl),e
        inc hl
        ld (hl),d
        pop de                  ; タイトル
        ld hl,app_ti
        add hl,bc
        ld (hl),e
        inc hl
        ld (hl),d
        ; 3 つ目の欄 = 場所 (なければ 0): 1 文字目が種類 (S = SD カードのアプリ、D = SD カードの DSK、W = SD カードの作業フォルダ)、続きがパス
        ex de,hl
        ld de,0
.lc:    ld a,(hl)
        or a
        jr z,.ls
        cp ','
        jr z,.lf
        inc hl
        jr .lc
.lf:    ld (hl),0
        inc hl
        ex de,hl
.ls:    ld hl,app_loc
        add hl,bc
        ld (hl),e
        inc hl
        ld (hl),d
        ld hl,napps
        inc (hl)
.skip:  pop hl
        jr .app
.done:  or a
        ret

; AIRDESK.CAT から ID が delid の行を外して書き直し、<delid>.APP を消す (行がなければ .APP だけ消す)
;  一覧 (app_id など) は catbuf を指しているので、このあと cat_load で読み直すこと
cat_del:
        ld hl,n_cat
        call f_open
        ret nz
        ld de,catbuf
        ld hl,CATMAX
        call f_read
        push hl
        call f_close
        pop bc
        ld hl,catbuf
        add hl,bc
        ld (hl),0
        ld (catend),hl
        ld hl,catbuf
        call nextline           ; AIRDESK1
        call nextline           ; 前の版の自動起動の ID
        call nextline           ; 前の版の待ち秒数
.l:     ld a,(hl)
        or a
        jr z,.app               ; 見つからない (PC が先に外した)
        push hl
        ld de,delid
.c:     ld a,(de)
        or a
        jr z,.e
        cp (hl)
        jr nz,.no
        inc hl
        inc de
        jr .c
.e:     ld a,(hl)
        cp ','
        jr z,.hit
.no:    pop hl
        call nextline
        jr .l
.hit:   pop hl
        ld (dl_s),hl
        call nextline
        ld (dl_n),hl
        ex de,hl
        ld hl,(catend)
        or a
        sbc hl,de
        inc hl                  ; 終わりの 0 も
        ld b,h
        ld c,l
        ld hl,(dl_n)
        ld de,(dl_s)
        ldir                    ; 後ろを詰める
        ld hl,(dl_n)
        ld de,(dl_s)
        or a
        sbc hl,de
        ex de,hl                ; DE = 外した行の長さ
        ld hl,(catend)
        or a
        sbc hl,de
        ld de,catbuf
        or a
        sbc hl,de               ; HL = 新しい長さ
        push hl
        ld hl,n_cat
        call f_create
        pop hl
        jr nz,.app
        push hl
        ld de,catbuf
        ld c,1Ah
        call AQ_BDOS
        pop hl
        ld de,fcb
        ld c,26h
        call AQ_BDOS
        call f_close
.app:   ld hl,namebuf           ; "<ID>     APP" (11 文字)
        ld b,11
.sp:    ld (hl),' '
        inc hl
        djnz .sp
        ld hl,delid
        ld de,namebuf
.i:     ld a,(hl)
        or a
        jr z,.x
        ld (de),a
        inc hl
        inc de
        jr .i
.x:     ld hl,s_app
        ld de,namebuf + 8
        ld bc,3
        ldir
        call aq_flush
        ld hl,namebuf
        call f_name
        ld de,fcb
        ld c,13h
        call AQ_BDOS
        jp aq_flush

; HL を次の行の先頭へ (0 の上では止まる)
nextline:
        ld a,(hl)
        or a
        ret z
        inc hl
        cp 10
        ret z
        jr nextline

; HL から 1 行: DE = 行の先頭、行末 (CR / LF / 1Ah) を 0 にして HL は次の行へ
getline:
        ld d,h
        ld e,l
.s:     ld a,(hl)
        or a
        ret z
        cp 13
        jr z,.cr
        cp 10
        jr z,.lf
        cp 1Ah
        jr z,.eof
        inc hl
        jr .s
.cr:    ld (hl),0
        inc hl
        ld a,(hl)
        cp 10
        ret nz
        inc hl
        ret
.lf:    ld (hl),0
        inc hl
        ret
.eof:   ld (hl),0
        ret

; ---------------------------------------------------------------- ファイル (FCB、Disk BASIC の BDOS)
; HL = 11 文字の名前 -> fcb
f_name: push hl
        ld hl,fcb
        ld b,37
.z:     ld (hl),0
        inc hl
        djnz .z
        pop hl
        ld de,fcb + 1
        ld bc,11
        ldir
        ret
f_open: call aq_flush           ; DOS2 の覚えを捨ててから (PC が書き換えているかもしれないため)
        call f_name
        ld de,fcb
        ld c,0Fh
        jr f_go
f_create:
        call aq_flush
        call f_name
        ld de,fcb
        ld c,16h
f_go:   call AQ_BDOS
        or a
        ret nz
        ld hl,1
        ld (fcb + 0Eh),hl
        dec hl
        ld (fcb + 21h),hl
        ld (fcb + 23h),hl
        xor a
        ret
; DE = 置き場所、HL = バイト数 -> HL = 読めたバイト数
f_read: push hl
        ld c,1Ah
        call AQ_BDOS
        pop hl
        ld de,fcb
        ld c,27h
        jp AQ_BDOS
f_close:
        ld de,fcb
        ld c,10h
        call AQ_BDOS
        jp aq_flush

; ---------------------------------------------------------------- ドライブ・スロットを調べる
sysinfo:
        ; 本体のメモリ (マッパーのセグメント数 x 16KB。マッパーがなければ 64KB とする)
    IFDEF DIAG
        DSTEP "RAMAD2 RAMAD3 EXPTBL:"
        ld a,(RAMAD2)
        call d_hex
        ld a,(RAMAD3)
        call d_hex
        ld a,(EXPTBL)
        call d_hex
        ld a,(EXPTBL + 1)
        call d_hex
        ld a,(EXPTBL + 2)
        call d_hex
        ld a,(EXPTBL + 3)
        call d_hex
      IFDEF DIAGTXT
        DSTEP "MEM TEST: M=TEST S=SKIP"
.dk:    call CHGET
        and 0DFh
        ld b,a
        cp 'S'
        ld a,4                  ; S: 調べずに 4 セグメント (64KB) とする
        jr z,.dm
        ld a,b
        cp 'M'
        jr nz,.dk
      ELSE
        DSTEP "MEM TEST"
        ld a,(DSKIP)
        bit 0,a
        ld a,4
        jr nz,.dm
      ENDIF
        call mem_test
        push af
        DSTEP "SEGMENTS:"
        pop af
        push af
        call d_hex
        pop af
.dm:
    ELSE
        call mem_test
    ENDIF
        ld l,a
        ld h,0
        or a
        jr nz,.mk
        inc h                   ; 0 = 256 セグメント
.mk:    add hl,hl
        add hl,hl
        add hl,hl
        add hl,hl
        ld de,64
        push hl
        or a
        sbc hl,de
        pop hl
        jr nc,.mk2
        ex de,hl
.mk2:   ld (memkb),hl
        call mem_ext            ; マッパーが何台もあるとき (SD Mapper など) は合計にする
        DSTEP "TCP/IP UNAPI"
        call ip_get             ; ESERAMair の IP アドレス (右下に出す)
        DSTEP "CURDRV / ALLOC"
        ; 今のドライブと容量
        ld c,_CURDRV
        call AQ_BDOS
        ld (curdrv),a
        xor a
        ld (capok),a
        ld e,0
        ld c,_ALLOC
        call AQ_BDOS
        cp 0FFh
        jr z,.drivers
        or a
        jr z,.drivers
        ld (spc),a
        ld (aclus),de
        ld (afree),hl
        ld a,d
        or e
        jr z,.drivers
        ld a,b                  ; 1 クラスタ = spc x (セクタの大きさ / 512) x 0.5KB
        srl a
        jr nz,.u
        inc a
.u:     ld c,a
        ld a,(spc)
        ld b,a
        xor a
.m:     add a,c
        djnz .m
        ld (units),a
        ld hl,(aclus)
        call kbmul
        ld de,kbtotal
        call st24
        ld hl,(afree)
        ld a,(units)
        call kbmul
        ld de,kbfree
        call st24
        ld hl,kbtotal           ; 使用 = 全体 - 空き
        ld de,kbfree
        ld bc,kbused
        call sub24
        call ratio
        ld a,1
        ld (capok),a
.drivers:
        ; ドライバの表 (dtab) を、ドライブ文字の情報 (_GDLI) から作る。
        ; _GDRVR (ドライバの名前) は使わない: SD Mapper (Nextor ドライバ 1.0.4) を挿すと、ESERAMair の Nextor から
        ; そのドライバを _GDRVR で問い合わせたときにリセット・停止することがあるため (2026-12-06 実機)。
        ; 名前は、いまのドライブ (ランチャーを起動したドライブ) のドライバを ESERAMair、ほかの Nextor ドライバを Nextor とする。
        ; デバイス番号 (+4) が 0 のドライブは昔の MSX-DOS のドライバ (= FDD) とみなす。
        xor a
        ld (ndrv),a
        ld (drvidx),a
    IFDEF DIAG
        ld a,(DSKIP)
        bit 3,a
        jp nz,.slots
    ENDIF
.dl:
    IFDEF DIAG
        DSTEP "DRV"
        ld a,(drvidx)
        call d_hex
    ENDIF
        ld a,(drvidx)
        ld hl,gbuf
        ld c,_GDLI
        call AQ_BDOS
        or a
        jr nz,.dend
        ld a,(gbuf + 0)
        cp 1
        jr nz,.dn
        call find_drv
        jr nc,.dn               ; もう表にある
        ld a,(ndrv)
        cp MAXDRV
        jr nc,.dn
        ld l,a
        ld h,0
        add hl,hl
        add hl,hl
        add hl,hl
        add hl,hl
        ld de,dtab
        add hl,de
        push hl
        pop ix
        ld a,(gbuf + 1)
        ld (ix + 0),a
        ld a,(gbuf + 2)
        ld (ix + 1),a
        ld hl,s_nextor
        ld c,81h                ; Nextor のドライバ (デバイスを使う)
        ld a,(curdrv)
        ld b,a
        ld a,(drvidx)
        cp b
        jr nz,.dnx
        ld hl,s_eseram
        jr .dnf
.dnx:   ld a,(gbuf + 4)
        or a
        jr nz,.dnf
        ld c,0                  ; 昔の MSX-DOS のドライバ
.dnf:   ld (ix + 2),c
        push ix
        pop de
        inc de
        inc de
        inc de
        ld b,12
        call strncpy
        ld hl,ndrv
        inc (hl)
.dn:    ld a,(drvidx)
        inc a
        ld (drvidx),a
        cp 8
        jp c,.dl
.dend:  ; ドライブ文字 (_GDLI)
        ld hl,drvstr
        ld (dstp),hl
        ld (hl),0
        xor a
        ld (dcnt),a
        ld hl,s_disk2
        ld de,diskname
        ld b,12
        call strncpy
        xor a
.ll:    ld (letter),a
    IFDEF DIAG
        DSTEP "GDLI"
        ld a,(letter)
        call d_hex
        ld a,(letter)
    ENDIF
        ld hl,gbuf
        ld c,_GDLI
        call AQ_BDOS
        or a
        jp nz,.oldtbl
        ld a,(gbuf + 0)
        or a
        jr z,.ln
        call letter_name        ; -> HL = 名前
        push hl
        ld a,(letter)
        ld b,a
        ld a,(curdrv)
        cp b
        jr nz,.nc
        pop hl
        push hl
        call set_diskname
.nc:    ld a,(letter)
        add a,'A'
        call app_chr
        ld a,':'
        call app_chr
        pop hl
        call app_str
        ld hl,s_sep
        call app_str
.ln:    ld a,(letter)
        inc a
        cp 8
        jr c,.ll
        jr .slots
.oldtbl:                        ; Nextor でないとき: DRVTBL (ドライブ数, スロット) x 4
        ld hl,drvstr
        ld (dstp),hl
        ld (hl),0
        xor a
        ld (dcnt),a
        ld hl,DRVTBL
        ld c,'A'
        ld b,4
.ot:    ld a,(hl)
        inc hl
        inc hl
        or a
        jr z,.on
        push bc
        push hl
.oc:    push af
        ld a,c
        call app_chr
        ld a,':'
        call app_chr
        ld hl,s_disk2
        call app_str
        ld hl,s_sep
        call app_str
        pop af
        inc c
        dec a
        jr nz,.oc
        pop hl
        ld a,c
        pop bc
        ld c,a
.on:    djnz .ot
.slots: ; スロット 1・2 (拡張されていれば 1-0 から 1-3)
        ld hl,slotstr
        ld (dstp),hl
        ld (hl),0
        xor a
        ld (dcnt),a
        ld a,1
.sp:    ld (pslot),a
        ld hl,EXPTBL
        ld e,a
        ld d,0
        add hl,de
        bit 7,(hl)
        jr nz,.sx
        ld a,(pslot)
        ld (islot),a
        call ident
        push hl
        ld a,(pslot)
        add a,'0'
        call app_chr
        ld a,':'
        call app_chr
        pop hl
        call app_str
        ld hl,s_sep
        call app_str
        jr .sn
.sx:    xor a
        ld (sub),a
        ld (shown),a
.ss:    ld a,(sub)
        add a,a
        add a,a
        ld b,a
        ld a,(pslot)
        or b
        or 80h
        ld (islot),a
        call ident
        ld de,s_empty
        call streq_hl_de
        jr z,.snext
        push hl
        ld a,(pslot)
        add a,'0'
        call app_chr
        ld a,'-'
        call app_chr
        ld a,(sub)
        add a,'0'
        call app_chr
        ld a,':'
        call app_chr
        pop hl
        call app_str
        ld hl,s_sep
        call app_str
        ld a,1
        ld (shown),a
.snext: ld a,(sub)
        inc a
        ld (sub),a
        cp 4
        jr c,.ss
        ld a,(shown)
        or a
        jr nz,.sn
        ld a,(pslot)
        add a,'0'
        call app_chr
        ld a,':'
        call app_chr
        ld hl,s_empty
        call app_str
        ld hl,s_sep
        call app_str
.sn:    ld a,(pslot)
        inc a
        cp 3
        jp c,.sp
        ret

; HL の名前を diskname に (12 文字まで)
set_diskname:
        ld de,diskname
        ld a,(letter)
        add a,'A'
        ld (de),a
        inc de
        ld a,':'
        ld (de),a
        inc de
        ld a,' '
        ld (de),a
        inc de
        ld b,12
        jp strncpy

; gbuf (_GDLI の結果) のドライブの名前 -> HL
letter_name:
        ld a,(gbuf + 0)
        ld hl,s_mount
        cp 3
        ret z
        ld hl,s_ramdisk
        cp 4
        ret z
        ld hl,s_unk
        cp 1
        ret nz
        call find_drv           ; スロット・セグメントの同じドライバ
        ld hl,s_unk
        ret c
        bit 7,(ix + 2)
        ld hl,s_fdd             ; Nextor でない (昔の MSX-DOS の) ドライバ = ディスク ROM = FDD
        ret z
        push ix
        pop hl
        inc hl
        inc hl
        inc hl
        ret
find_drv:
        ld ix,dtab
        ld a,(ndrv)
        or a
        scf
        ret z
        ld b,a
.l:     ld a,(gbuf + 1)
        cp (ix + 0)
        jr nz,.n
        ld a,(gbuf + 2)
        cp (ix + 1)
        ret z
.n:     ld de,DRVSZ
        add ix,de
        djnz .l
        scf
        ret

; islot のスロットに何があるか -> HL = 名前
ident:
    IFDEF DIAG
        DSTEP "SLOT"
        ld a,(islot)
        call d_hex
        ld a,(DSKIP)
        bit 1,a
        ld hl,s_empty
        ret nz
    ENDIF
        ; ディスクのドライバ
        ld ix,dtab
        ld a,(ndrv)
        or a
        jr z,.tbl
        ld b,a
.d:     ld a,(islot)
        cp (ix + 0)
        jr nz,.dn
        bit 7,(ix + 2)
        ld hl,s_diskif
        ret z
        push ix
        pop hl
        inc hl
        inc hl
        inc hl
        ret
.dn:    ld de,DRVSZ
        add ix,de
        djnz .d
        jr .ram
.tbl:   ld hl,DRVTBL + 1
        ld b,4
.t:     ld a,(islot)
        cp (hl)
        jr nz,.tn
        dec hl
        ld a,(hl)
        inc hl
        or a
        ld hl,s_diskif
        ret nz
.tn:    inc hl
        inc hl
        djnz .t
.ram:   ld a,(islot)
        ld hl,RAMAD2
        cp (hl)
        ld hl,s_ram
        ret z
        ld a,(islot)
        ld hl,RAMAD3
        cp (hl)
        ld hl,s_ram
        ret z
        ; MSX-MUSIC / FM-PAC ("OPLL" が 401Ch に)
        ld hl,401Ch
        ld de,s_opll
        call slotcmp
        jr nz,.scc
        ld hl,4018h
        ld de,s_pac2
        call slotcmp
        ld hl,s_fmpac
        ret z
        ld hl,s_music
        ret
.scc:   ; SCC カートリッジ (AirDeck 用) には書き込まない: 何が挿さっているかは読むだけで調べる
        ld a,(islot)
        ld hl,4000h
        call RDSLT
        cp 'A'
        jr nz,.r8
        ld a,(islot)
        ld hl,4001h
        call RDSLT
        cp 'B'
        ld hl,s_rom
        ret z
.r8:    ld a,(islot)
        ld hl,8000h
        call RDSLT
        cp 'A'
        jr nz,.e
        ld a,(islot)
        ld hl,8001h
        call RDSLT
        cp 'B'
        ld hl,s_rom
        ret z
.e:     ld hl,4000h             ; 4 バイトとも FFh なら何もない
        ld b,4
.f:     push bc
        push hl
        ld a,(islot)
        call RDSLT
        pop hl
        pop bc
        cp 0FFh
        ld de,s_unk
        jr nz,.u
        inc hl
        djnz .f
        ld hl,s_empty
        ret
.u:     ex de,hl
        ret

; スロット islot の HL からの 4 バイトが DE の文字列と同じなら Z
slotcmp:
        ld b,4
.l:     push bc
        push de
        push hl
        ld a,(islot)
        call RDSLT
        pop hl
        pop de
        pop bc
        ex de,hl
        cp (hl)
        ex de,hl
        ret nz
        inc hl
        inc de
        djnz .l
        ret

; ---------------------------------------------------------------- 数
; HL (クラスタ数) x (units) / 2 -> E:HL (KB)
kbmul:  ld a,(units)
        ex de,hl
        ld hl,0
        ld c,0
        ld b,8
.l:     add hl,hl
        rl c
        add a,a
        jr nc,.n
        add hl,de
        jr nc,.n
        inc c
.n:     djnz .l
        srl c
        rr h
        rr l
        ld e,c
        ret
; E:HL -> (DE) 3 バイト
st24:   ex de,hl
        ld (hl),e
        inc hl
        ld (hl),d
        inc hl
        ld (hl),a
        ret
; (HL) 3 バイト -> num32
ld24:   ld de,num32
        ld bc,3
        ldir
        xor a
        ld (de),a
        ret
; (BC) = (HL) - (DE)、3 バイト
sub24:  ld a,(de)
        ld (tmp),a
        ld a,(hl)
        push hl
        ld hl,tmp
        sub (hl)
        pop hl
        ld (bc),a
        inc hl
        inc de
        inc bc
        ld a,(de)
        ld (tmp),a
        ld a,(hl)
        push hl
        ld hl,tmp
        sbc a,(hl)
        pop hl
        ld (bc),a
        inc hl
        inc de
        inc bc
        ld a,(de)
        ld (tmp),a
        ld a,(hl)
        push hl
        ld hl,tmp
        sbc a,(hl)
        pop hl
        ld (bc),a
        ret
; 使用率 (pct) と棒の長さ (barn, 40 桁中)
ratio:  ld hl,(kbused)
        ld a,(kbused + 2)
        ld c,a
        ld de,(kbtotal)
        ld a,(kbtotal + 2)
        ld b,a
.sh:    ld a,b                  ; 全体が 16 ビットに収まるまで両方を半分に
        or a
        jr z,.go
        srl b
        rr d
        rr e
        srl c
        rr h
        rr l
        jr .sh
.go:    ld a,d
        or e
        ret z
        ld (rtot),de
        ld (ruse),hl
        ld a,100
        call mul16x8            ; -> E:HL
        ld bc,(rtot)
        call divsmall
        ld (pct),a
        ld hl,(ruse)
        ld a,40
        call mul16x8
        ld bc,(rtot)
        call divsmall
        cp 41
        jr c,.b
        ld a,40
.b:     ld (barn),a
        ret
; HL x A -> E:HL
mul16x8:
        ex de,hl
        ld hl,0
        ld c,0
        ld b,8
.l:     add hl,hl
        rl c
        add a,a
        jr nc,.n
        add hl,de
        jr nc,.n
        inc c
.n:     djnz .l
        ld e,c
        ret
; E:HL / BC -> A (商、255 まで)
divsmall:
        ld d,0
.l:     or a
        sbc hl,bc
        ld a,e
        sbc a,0
        ld e,a
        jr c,.d
        inc d
        ld a,d
        cp 255
        jr nz,.l
.d:     ld a,d
        ret

; A (0-255) -> numbuf
num8:   ld l,a
        ld h,0
        ld (num32),hl
        ld hl,0
        ld (num32 + 2),hl
; num32 -> numbuf (3 桁ごとに ","、先頭の 0 はなし)
fmt24:  ld ix,pow10
        ld de,numbuf
        ld b,8                  ; 残りの桁数
        ld c,0                  ; 書き始めたら 1
.dig:   xor a
        ld (digit),a
.sub:   ld hl,num32
        ld a,(hl)
        sub (ix + 0)
        ld (tmp32),a
        inc hl
        ld a,(hl)
        sbc a,(ix + 1)
        ld (tmp32 + 1),a
        inc hl
        ld a,(hl)
        sbc a,(ix + 2)
        ld (tmp32 + 2),a
        inc hl
        ld a,(hl)
        sbc a,(ix + 3)
        ld (tmp32 + 3),a
        jr c,.dd
        ld hl,(tmp32)
        ld (num32),hl
        ld hl,(tmp32 + 2)
        ld (num32 + 2),hl
        ld hl,digit
        inc (hl)
        jr .sub
.dd:    ld a,(digit)
        or c
        jr nz,.w
        ld a,b
        cp 1
        jr nz,.nx               ; 最後の桁だけは 0 でも書く
.w:     ld a,(digit)
        add a,'0'
        ld (de),a
        inc de
        ld c,1
        ld a,b
        cp 7
        jr z,.cm
        cp 4
        jr nz,.nx
.cm:    ld a,','
        ld (de),a
        inc de
.nx:    inc ix
        inc ix
        inc ix
        inc ix
        djnz .dig
        xor a
        ld (de),a
        ret

; ---------------------------------------------------------------- 文字列
strlen: ld c,0                  ; HL -> C = 長さ
.l:     ld a,(hl)
        or a
        ret z
        inc hl
        inc c
        jr .l
strend: ld a,(hl)               ; HL -> 0 の位置
        or a
        ret z
        inc hl
        jr strend
strskip:
        ld a,(hl)               ; HL -> 0 の次
        inc hl
        or a
        ret z
        jr strskip
; HL -> DE に B 文字まで写して 0 で終える (DE は 0 の位置)
strncpy:
        ld a,(hl)
        or a
        jr z,.e
        ld (de),a
        inc hl
        inc de
        djnz strncpy
.e:     xor a
        ld (de),a
        ret
; 同じ。ただし後ろの空白を取る
strncpy_trim:
        push de
        call strncpy
        pop hl
.t:     ld a,l
        cp e
        jr nz,.c
        ld a,h
        cp d
        ret z
.c:     dec de
        ld a,(de)
        cp ' '
        jr z,.z
        inc de
        ret
.z:     xor a
        ld (de),a
        jr .t
; HL と DE の文字列が同じなら Z
streq:  ld a,(de)
        cp (hl)
        ret nz
        or a
        ret z
        inc hl
        inc de
        jr streq
streq_hl_de:
        push hl
        call streq
        pop hl
        ret
; 追記 (dstp、60 文字まで)
app_chr:
        push hl
        ld hl,dcnt
        inc (hl)
        ld l,(hl)
        bit 6,l                 ; 63 文字を超えたら捨てる
        jr nz,.full
        ld hl,(dstp)
        ld (hl),a
        inc hl
        ld (hl),0
        ld (dstp),hl
.full:  pop hl
        ret
app_str:
        ld a,(hl)
        or a
        ret z
        push hl
        call app_chr
        pop hl
        inc hl
        jr app_str

; A 番のアプリ -> HL = ID、DE = タイトル
app_ptrs:
        ld l,a
        ld h,0
        add hl,hl
        ld b,h
        ld c,l
        ld hl,app_ti
        add hl,bc
        ld e,(hl)
        inc hl
        ld d,(hl)
        ld hl,app_id
        add hl,bc
        ld a,(hl)
        inc hl
        ld h,(hl)
        ld l,a
        ret

; DE のタイトルを名前 (namebuf) と説明 (descbuf) に分ける (2 つ以上の空白で区切る)
split:  ex de,hl
        ld de,namebuf
        ld b,30
.n:     ld a,(hl)
        or a
        jr z,.ne
        cp ' '
        jr nz,.c
        inc hl
        ld a,(hl)
        dec hl
        cp ' '
        jr z,.ne
        ld a,' '
.c:     inc hl
        dec b
        jr z,.n                 ; 長すぎる分は捨てる
        ld (de),a
        inc de
        jr .n
.ne:    xor a
        ld (de),a
.sp:    ld a,(hl)
        cp ' '
        jr nz,.d
        inc hl
        jr .sp
.d:     ld de,descbuf
        ld b,40
        jp strncpy

; ---------------------------------------------------------------- ページ 3 で動かす処理
; メモリマッパーの合計 (KB) を memkb に。MSX-DOS2 / Nextor のマッパーの表 (EXTBIO D=4 E=1) を使う
;  表は 8 バイトずつ (+0 スロット、0 なら終わり / +1 全セグメント数)。本体の RAM と SD Mapper などの合計になる。
;  EXTBIO がない・表を返さない (Nextor が MSX-DOS1 の動きのとき) なら、mem_test で調べた値のまま
mem_ext:
        ld a,(HOKVLD)
        rrca
        ret nc
        ld hl,0
        ld de,0401h
        xor a
        call EXTBIO
        ld a,h
        or l
        ret z
        ld de,0
.l:     ld a,(hl)
        or a
        jr z,.e
        inc hl
        ld a,(hl)
        add a,e
        ld e,a
        jr nc,.n
        inc d
.n:     ld bc,7
        add hl,bc
        jr .l
.e:     ld a,d
        or e
        ret z
        ex de,hl
        add hl,hl
        add hl,hl
        add hl,hl
        add hl,hl
        ld (memkb),hl
        ret

p3src:
        disp P3
p3start:
p3pad:  db 0                    ; mem_test はセグメント 0 の先頭 (C000h) に番号を書くので、処理はその後ろに置く
; 本体 RAM (ページ 3 のスロット) のメモリマッパーのセグメント数 -> A (0 = 256)
;  ページ 1 をその RAM にし、ポート FDh で各セグメントの先頭 1 バイトに番号を書いて読み返す (中身は msave に
;  残して元に戻す。鏡像になっても最後に元の値が残るよう、書くのは 255 から、戻すのは 0 から)。
;  セグメント 0 の先頭は C000h (p3pad) なので、ここ (mem_test) は C000h より後ろに置く。
mem_test:
        di
        ld a,(RAMAD3)
        ld h,40h
        call ENASLT
        di
        ld hl,msave + 255
        ld c,255
.w:     ld a,c
        out (0FDh),a
        ld a,(4000h)
        ld (hl),a
        dec hl
        ld a,c
        ld (4000h),a
        dec c
        ld a,c
        cp 255
        jr nz,.w
        ld c,0
.r:     ld a,c
        out (0FDh),a
        ld a,(4000h)
        cp c
        jr nz,.re
        inc c
        jr nz,.r
.re:    ld b,c
        ld hl,msave
        ld c,0
.s:     ld a,c
        out (0FDh),a
        ld a,(hl)
        ld (4000h),a
        inc hl
        inc c
        jr nz,.s
        ld a,2                  ; ページ 1 のセグメントは 2 (BIOS が最初に決める値)
        out (0FDh),a
        push bc
        ld a,(EXPTBL)
        ld h,40h
        call ENASLT
        pop bc
        ei
        ld a,b
        ret
p3end:
        ent

; ---------------------------------------------------------------- データ
pal_ui: db NAVY, 03h, 00h, MAGENTA, 75h, 02h, YELLOW, 72h, 07h, 0FFh
pal_def: db NAVY, 17h, 01h, MAGENTA, 65h, 02h, YELLOW, 64h, 06h, 0FFh

glyphs: ; 01h- (6 ドット幅: ビット 7-2)
        db 00h,00h,00h,0FCh,00h,00h,00h,00h      ; ─
        db 20h,20h,20h,20h,20h,20h,20h,20h      ; │
        db 00h,00h,00h,3Ch,20h,20h,20h,20h      ; ┌
        db 00h,00h,00h,0E0h,20h,20h,20h,20h     ; ┐
        db 20h,20h,20h,3Ch,00h,00h,00h,00h      ; └
        db 20h,20h,20h,0E0h,00h,00h,00h,00h     ; ┘
        db 20h,20h,20h,3Ch,20h,20h,20h,20h      ; ├
        db 20h,20h,20h,0E0h,20h,20h,20h,20h     ; ┤
        db 00h,00h,00h,0FCh,20h,20h,20h,20h     ; ┬
        db 20h,20h,20h,0FCh,00h,00h,00h,00h     ; ┴
        db 00h,20h,70h,0F8h,00h,00h,00h,00h     ; ▲
        db 00h,0F8h,70h,20h,00h,00h,00h,00h     ; ▼
        db 20h,20h,0F8h,70h,70h,0D8h,88h,00h    ; ★
        db 00h,0E0h,0FCh,0FCh,0FCh,0FCh,0FCh,00h ; フォルダ
        db 18h,1Ch,14h,10h,10h,70h,0F0h,60h     ; 音符
        db 0FCh,84h,0B4h,84h,8Ch,9Ch,0FCh,00h   ; 絵
        db 00h,0FCh,0ACh,0FCh,0D4h,0FCh,00h,00h ; キーボード
        db 0FCh,0FCh,84h,84h,84h,84h,0FCh,00h   ; アプリ
        db 00h,0F8h,0F8h,0F8h,0F8h,0F8h,0F8h,00h ; ■
        db 00h,0A8h,54h,0A8h,54h,0A8h,54h,00h   ; ░
        db 00h,20h,40h,0F8h,40h,20h,00h,00h     ; ←
        db 00h,20h,10h,0F8h,10h,20h,00h,00h     ; →
        db 20h,70h,0A8h,20h,20h,20h,20h,00h     ; ↑
        db 20h,20h,20h,20h,0A8h,70h,20h,00h     ; ↓
        db 0F0h,98h,0F8h,88h,0F8h,88h,0F8h,00h  ; 書類
        db 0F8h,0D8h,0F8h,0F8h,88h,88h,0F8h,00h ; フロッピー
        db 0F8h,88h,0A8h,88h,0F8h,70h,70h,00h   ; カートリッジ
        db 0F0h,0A8h,0ACh,84h,84h,84h,0FCh,00h  ; SD カード

pow10:  dd 10000000, 1000000, 100000, 10000, 1000, 100, 10, 1

tmask:  db 0,0,':',0,0,':',0,0,' ',0,0,'/',0,0,'/',0,0
tpos:   db 0,5, 1,4, 3,3, 4,2, 6,1, 7,0, 12,10, 13,9, 15,8, 16,7   ; (文字の位置, レジスタ)

n_cat:  db "AIRDESK CAT"
n_sdc:  db "AIRDESK SDC"
s_title: db " << ERA Launcher V1.2 >> ", 0   ; 長さを変えたら上の 25 も直す
s_disk: db "ﾃﾞｨｽｸ", 0
s_disk2: db "ﾃﾞｨｽｸ", 0
s_used: db "ｼﾖｳ", 0
s_free: db "ｱｷ", 0
s_total: db "ｾﾞﾝﾀｲ", 0
s_rate: db "ｼﾖｳﾘﾂ", 0
s_nocap: db "(ﾖｳﾘｮｳｶﾞ ﾜｶﾘﾏｾﾝ)", 0
s_drive: db "ﾄﾞﾗｲﾌﾞ", 0
s_slot: db "ｽﾛｯﾄ", 0
s_sdc:  db "SD:", 0
s_sdcard: db "SDｶｰﾄﾞ", 0
s_sdnone: db "(SD ﾘﾝｸ ﾉ ｱﾄﾃﾞ ﾃﾞﾏｽ)", 0
s_apps: db "ｱﾌﾟﾘ:", 0
s_ko:   db " ｺ", 0
s_noapp1: db "ｱﾌﾟﾘｶﾞ ﾄｳﾛｸｻﾚﾃｲﾏｾﾝ", 0
s_noapp2: db "PC ﾉ ERA Launcher ﾃﾞ ｱﾌﾟﾘｦ ﾄｳﾛｸｼﾃｸﾀﾞｻｲ", 0
s_msx2: db "MSX2 ", 0
s_msx2p: db "MSX2+ ", 0
s_kb:   db "KB", 0
s_turbor: db "turboR ", 0
s_sep:  db "  ", 0
s_fdd:  db "FDD", 0
s_eseram: db "ESERAMair", 0
s_nextor: db "Nextor", 0
s_mount: db "ﾏｳﾝﾄ", 0
s_ramdisk: db "RAMﾃﾞｨｽｸ", 0
s_unk:  db "?", 0
s_diskif: db "ﾃﾞｨｽｸ", 0
s_ram:  db "RAM", 0
s_music: db "MSX-MUSIC", 0
s_fmpac: db "FM-PAC", 0
s_rom:  db "ROM ｶｰﾄﾘｯｼﾞ", 0
s_empty: db "ﾅｼ", 0
s_opll: db "OPLL"
s_pac2: db "PAC2"
s_id_deck: db "AIRDECK", 0
s_id_frame: db "AIRFRAME", 0
s_id_key: db "KEYCHK", 0
keys:   db "RET", 0, " ｷﾄﾞｳ ", 0
        db G_UPA, G_DNA, 0, " ｾﾝﾀｸ ", 0
        db "ESC", 0, " BASIC ", 0
        db "D", 0, " DOS ", 0
        db "DEL", 0, " ｻｸｼﾞｮ ", 0
        db 0
s_delq: db " ｦ ｲﾁﾗﾝｶﾗ ｹｼﾏｽｶ?  ", 0
delkeys: db "Y", 0, " ﾊｲ ", 0
        db "N", 0, " ｲｲｴ ", 0
        db 0
s_app:  db "APP"
s_tcpip: db "TCP/IP", 0
s_ip:   db "IP ", 0
s_c_where: db "ﾊﾞｼｮ ", 0
s_c_work: db "ｻｷﾞｮｳ ", 0
s_p_a:  db "A:", 0
s_p_sd: db "SD", 0
s_p_dsk: db "DSK", 0
s_q_hold: db "HOLD", 0
s_q_quit: db "QUIT", 0
s_q_time: db "TIME", 0
s_q_run: db "RUN", 0
s_q_runx: db "RUNX", 0
s_q_load: db "LOAD", 0
s_a_ok: db "OK", 0
s_a_hold: db "HOLD", 0
s_a_menu: db "MENU", 0
s_a_noapp: db "NOAPP", 0
s_a_cmd: db "COMMAND", 0

; 初期値のある変数
launch: db 0
reload: db 0
ir:     db 0
digit:  db 0
        align 4
ctab:   ds 4, 0
fx:     dw 0                    ; HMMV (R#36-46 の順)
fy:     dw 0
fw:     dw 0
fh:     dw 0
fcol:   db 0
farg:   db 0
fcmd:   db 0C0h

; wline を空にして、app_chr / app_str の書き先にする
wl_init:
        ld hl,wline
        ld (dstp),hl
        ld (hl),0
        xor a
        ld (dcnt),a
        ret

; HL (0-65535) -> numbuf (10 進、先頭の 0 なし)
num16:  ld de,numbuf
        ld ix,p10_16
        ld b,5
        ld c,0
.d:     push bc
        ld c,(ix + 0)
        ld b,(ix + 1)
        xor a
.s:     sbc hl,bc
        jr c,.e
        inc a
        jr .s
.e:     add hl,bc
        pop bc
        ld (digit),a
        or c
        jr nz,.w
        ld a,b
        cp 1
        jr nz,.nx               ; 最後の桁だけは 0 でも書く
.w:     ld a,(digit)
        add a,'0'
        ld (de),a
        inc de
        ld c,1
.nx:    inc ix
        inc ix
        djnz .d
        xor a
        ld (de),a
        ret
p10_16: dw 10000, 1000, 100, 10, 1

        include "airdeskq.inc"
    IFDEF DIAG
; ---------------------------------------------------------------- 診断版だけ (どのレジスタも壊さない)
CHPUT       equ 00A2h
      IFDEF DIAGTXT
; 1 文字 (A) / 改行: SCREEN 0 は BIOS で
d_out:  jp CHPUT
d_nl:   push af
        ld a,13
        call CHPUT
        ld a,10
        call CHPUT
        pop af
        ret
      ELSE
; 1 文字 (A) / 改行: SCREEN 7 はランチャーの文字で、10-24 行目に (下まで行ったら 10 行目に戻る)
d_out:  push af
        push bc
        push de
        push hl
        push ix
        push iy
        ld e,a
        ld a,(d7col)
        cp COLS
        jr nc,.x
        ld b,a
        inc a
        ld (d7col),a
        ld a,(d7row)
        ld c,a
        ld a,A_TXT
        push de
        call at
        pop de
        ld a,e
        call chr
.x:     pop iy
        pop ix
        pop hl
        pop de
        pop bc
        pop af
        ret
d_nl:   push af
        push bc
        xor a
        ld (d7col),a
        ld a,(d7row)
        inc a
        cp 25
        jr c,.s
        ld a,10
.s:     ld (d7row),a
        ld b,COLS               ; 行を消す
.c:     ld a,' '
        call d_out
        djnz .c
        xor a
        ld (d7col),a
        pop bc
        pop af
        ret
d7row:  db 9
d7col:  db 0
      ENDIF
; call d_puts : db "文字列", 0  -> 改行してから表示
d_puts: ex (sp),hl
        push af
      IFNDEF DIAGTXT
        push bc                 ; SCREEN 7 版: 前の行 (16 進の値も) を読めるよう約 1 秒待つ
        ld b,50
.w:     ei
        halt
        djnz .w
        pop bc
      ENDIF
        call d_nl
.l:     ld a,(hl)
        inc hl
        or a
        jr z,.e
        call d_out
        jr .l
.e:     pop af
        ex (sp),hl
        ret
; A を空白 + 16 進 2 桁で表示
d_hex:  push af
        ld a,' '
        call d_out
        pop af
        push af
        rrca
        rrca
        rrca
        rrca
        call .n
        pop af
        push af
        call .n
        pop af
        ret
.n:     and 0Fh
        add a,'0'
        cp '9' + 1
        jr c,.p
        add a,7
.p:     jp d_out
; キーを待つ
d_key:  push af
        DSTEP "[PUSH ANY KEY]"
        call CHGET
        pop af
        ret
; 周りの色を B にする
d_border:
        push af
        push bc
        ld c,7
        call WRTVDP
        pop bc
        pop af
        ret
    ENDIF

last:                           ; ここまでをファイルに入れる
        outend
        org last                ; 作業領域 (ファイルには入れない。C000h まで)
memkb:  dw 0
ipbuf:  ds 16                   ; ESERAMair の IP アドレス ("192.168.1.9" 0。わからなければ空)
ipraw:  ds 4
ipent:  dw 0
msave:  ds 256                  ; mem_test が各セグメントの先頭 1 バイトを残す (ページ 2)
stkfn:  dw 0
; ここからはページ 3 から移したもの (ページ 2 は切り替えないので、どこからでも使える。
; SD Mapper などを挿すとメモリの上限が D811h まで下がるため、ページ 3 の作業領域を詰めた)
clkbuf: ds 17
clklast: ds 17
numbuf: ds 16
namebuf: ds 32
descbuf: ds 42
diskname: ds 18
drvstr: ds 70
slotstr: ds 70
linebuf: ds 90
wline:  ds 48                   ; 時計の枠の機種とメモリ ("turboR 512KB")、AIRDESK.SDC を読む場所
dtab:   ds MAXDRV * DRVSZ
app_id: ds MAXAPP * 2
app_ti: ds MAXAPP * 2
app_loc: ds MAXAPP * 2          ; AIRDESK.CAT の 3 つ目の欄 (場所。なければ 0)
delid:  ds 9                    ; DEL で外すアプリの ID
dl_s:   dw 0
dl_n:   dw 0
catend: dw 0
fs_end:
        assert fs_end <= MEMTOP             ; MEMTOP-MEMTOP+1 (BASIC との受け渡し) は使わない
        org 0C200h              ; 作業領域 (ページ 3。電源 ON のときのメモリの上限は DE6Fh、SD Mapper を挿すと D811h)
spsave: dw 0
cur:    db 0
oldcur: db 0
top:    db 0
napps:  db 0
laststk: db 0
lasttrig: db 0
repcnt: db 0
clkcnt: db 0
rt0:    dw 0
ht:     dw 0
tattr:  db 0
tcol:   db 0
trow:   db 0
rn:     db 0
rhi:    db 0
rlo:    db 0
rline:  db 0
rfont:  dw 0
rowapp: db 0
rowy:   db 0
rowbg:  db 0
rowk:   db 0                    ; 場所の種類 (0 / S / D / W)
rowfg:  db 0
tmpp:   dw 0
tmpp2:  dw 0
curdrv: db 0
capok:  db 0
spc:    db 0
units:  db 0
aclus:  dw 0
afree:  dw 0
kbtotal: ds 3
kbfree: ds 3
kbused: ds 3
rtot:   dw 0
ruse:   dw 0
pct:    db 0
barn:   db 0
tmp:    db 0
tyear:  db 0
num32:  ds 4
tmp32:  ds 4
ndrv:   db 0
drvidx: db 0
letter: db 0
pslot:  db 0
islot:  db 0
sub:    db 0
shown:  db 0
dstp:   dw 0
dcnt:   db 0
sdcok:  db 0
sdcdrv: ds 3                    ; "B:"
sdfree: ds 3
sdtot:  ds 3
SDCMAX  equ 40
sdcbuf  equ wline
tmpid:  ds 9
runk:   db 0
gbuf:   ds 64
fcb:    ds 37
font:   ds 2048
catbuf: ds CATMAX + 2
data_end:
        assert data_end <= 0D680h          ; AIRDESK.BAS はメモリの上限が D690h 以上かを確かめてから呼ぶ (SD Mapper を挿すと D811h)
        assert last <= 0C000h
        assert p3end <= STACK - 100h
