; ===========================================================================
;  DRIVES.BIN  -  ERA Launcher ドライブ確認ツール (開発用)
;
;  どのドライブ文字が内蔵 FDD で、どれが ESERAMair などかを調べて表示する。
;  ファイラーで「FDD は FDD として表示する」ための下調べ。
;   - Nextor の _GDRVR (78h): ドライバの一覧 (スロット・最初のドライブ・Nextor か MSX-DOS か・名前)
;   - Nextor の _GDLI (79h): ドライブ文字ごとの割り当て (どのドライバか / ファイルのマウント / RAM ディスク)
;   - DRVTBL (FB21h): Disk BASIC のドライブ表 (Nextor がないときの手がかり)
;  ディスクには触らない (FDD にディスクが入っていなくても止まらない)。
;  表示した内容は DRIVES.TXT にも書く (PC から ESERAMair の REST API で読める)。
;
;  起動 (Disk BASIC / Nextor の BASIC):
;     CLEAR 200,&HBFFF : BLOAD "DRIVES.BIN",R
; ===========================================================================

CHPUT       equ 00A2h
CHGET       equ 009Fh
CHSNS       equ 009Ch
KILBUF      equ 0156h
BDOS        equ 0F37Dh      ; Disk BASIC からの BDOS 呼び出し口
DRVTBL      equ 0FB21h      ; (ドライブ数, スロット) x 4

_CURDRV     equ 19h
_DOSVER     equ 6Fh
F_CLOSE     equ 10h
F_CREATE    equ 16h
F_SETDTA    equ 1Ah
F_WRBLK     equ 26h
_GDRVR      equ 78h
_GDLI       equ 79h

MAXDRV      equ 8           ; 覚えておくドライバの数
TABSZ       equ 32          ; +0 スロット +1 セグメント +2 フラグ +3 最初のドライブ +4 ドライブ数 +8 名前 24 文字
LOGMAX      equ 1536

        output "build/DRIVES.BIN"
        org 0C000h - 7
        db 0FEh
        dw start, last - 1, start

start:
        call aq_init            ; 起動したときに残っていた AIRDESK.REQ を覚えておく
        ld hl,log
        ld (logp),hl
        ld hl,fcb               ; FCB: ドライブ 0 (今のドライブ) "DRIVES  TXT"、残りは 0
        ld b,37
.fz:    ld (hl),0
        inc hl
        djnz .fz
        ld hl,fcbname
        ld de,fcb + 1
        ld bc,11
        ldir
        ld hl,s_title
        call puts

        ; ---- DOS のバージョンと今のドライブ
        ld c,_DOSVER
        call BDOS
        push bc
        ld hl,s_kernel
        call puts
        pop bc
        ld a,b
        call puthex
        ld c,_CURDRV
        call BDOS
        ld (curdrv),a
        ld hl,s_cur
        call puts
        ld a,(curdrv)
        add a,'A'
        call putc
        ld a,':'
        call putc
        call crlf

        ; ---- DRVTBL
        ld hl,s_drvtbl
        call puts
        ld hl,DRVTBL
        ld b,4
.tbl:   ld a,(hl)
        inc hl
        or a
        jr z,.tbl_n
        push bc
        add a,'0'
        call putc
        ld a,'@'
        call putc
        ld a,(hl)
        call putslot
        ld a,' '
        call putc
        pop bc
.tbl_n: inc hl
        djnz .tbl
        call crlf

        ; ---- ドライバの一覧 (_GDRVR)
        ld hl,s_drivers
        call puts
        xor a
        ld (ndrv),a
        ld ix,dtab
        ld a,1
        ld (drvidx),a
.drv:   push ix
        ld a,(drvidx)
        ld hl,buf
        ld c,_GDRVR
        call BDOS
        pop ix
        or a
        jp nz,.drv_end
        ; 表に覚える
        ld a,(buf + 0)
        ld (ix + 0),a
        ld a,(buf + 1)
        ld (ix + 1),a
        ld a,(buf + 4)
        ld (ix + 2),a
        ld a,(buf + 3)
        ld (ix + 3),a
        ld a,(buf + 2)
        ld (ix + 4),a
        push ix
        pop de
        ld hl,8
        add hl,de
        ex de,hl
        ld hl,buf + 8
        ld bc,24
        ldir
        ; 表示: " 1 S3-2 A:x2 MSX-DOS 00"  次の行に名前
        ld a,' '
        call putc
        ld a,(drvidx)
        add a,'0'
        call putc
        ld a,' '
        call putc
        ld a,(ix + 0)
        call putslot
        ld a,' '
        call putc
        ld a,(ix + 3)
        add a,'A'
        call putc
        ld a,':'
        call putc
        ld a,'x'
        call putc
        ld a,(ix + 4)
        add a,'0'
        call putc
        ld a,' '
        call putc
        ld hl,s_msxdos
        bit 7,(ix + 2)
        jr z,.drv_k
        ld hl,s_nextor
.drv_k: call puts
        ld a,' '
        call putc
        ld a,(ix + 2)
        call puthex
        call crlf
        ld hl,s_indent
        call puts
        push ix
        pop hl
        ld de,8
        add hl,de
        ld b,24
        call putn
        call crlf
        ld de,TABSZ
        add ix,de
        ld a,(ndrv)
        inc a
        ld (ndrv),a
        ld a,(drvidx)
        inc a
        ld (drvidx),a
        cp MAXDRV + 1
        jp c,.drv
.drv_end:
        ld a,(ndrv)
        or a
        jr nz,.letters
        ld hl,s_nonext
        call puts

        ; ---- ドライブ文字ごと (_GDLI)
.letters:
        ld hl,s_letters
        call puts
        xor a
.let:   ld (letter),a
        ld hl,buf
        ld c,_GDLI
        call BDOS
        or a
        jp nz,.let_err
        ld a,(buf + 0)
        or a
        jp z,.let_n             ; 割り当てなし
        push af
        ld a,(letter)
        add a,'A'
        call putc
        ld a,':'
        call putc
        ld a,(curdrv)
        ld b,a
        ld a,(letter)
        cp b
        ld a,' '
        jr nz,.let_c
        ld a,'*'
.let_c: call putc
        pop af
        cp 1
        jr z,.let_dev
        ld hl,s_mount
        cp 3
        jr z,.let_p
        ld hl,s_ramdisk
        cp 4
        jr z,.let_p
        ld hl,s_status
        call puts
        ld a,(buf + 0)
        call puthex
        call crlf
        jp .let_n
.let_p: call puts
        call crlf
        jp .let_n
.let_dev:
        ld a,(buf + 1)
        call putslot
        ld a,' '
        call putc
        ; ドライバを探す
        ld ix,dtab
        ld a,(ndrv)
        or a
        jr z,.let_unk
        ld b,a
.find:  ld a,(buf + 1)
        cp (ix + 0)
        jr nz,.find_n
        ld a,(buf + 2)
        cp (ix + 1)
        jr z,.found
.find_n:
        ld de,TABSZ
        add ix,de
        djnz .find
.let_unk:
        ld hl,s_unknown
        call puts
        call crlf
        jp .let_n
.found: bit 7,(ix + 2)
        jr nz,.let_nx
        ld hl,s_fdd             ; Nextor ではない (昔の MSX-DOS) ドライバ = 内蔵/外付けのディスク ROM
        call puts
        call crlf
        jp .let_n
.let_nx:
        push ix
        pop hl
        ld de,8
        add hl,de
        ld b,22
        call putn
        call crlf
.let_n: ld a,(letter)
        inc a
        cp 8
        jp c,.let
        jr .done
.let_err:
        ld hl,s_noglet
        call puts

.done:
        call savelog
        ld hl,s_key
        call puts
        call KILBUF
.wait:  halt                    ; キーか、PC (ERA Launcher) からの QUIT を待つ
        call CHSNS
        jr nz,.key
        call aq_tick
        jr nc,.wait
        ret
.key:   call CHGET
        ret

; ---------------------------------------------------------------------------
; 表示した内容を DRIVES.TXT に書く (今のドライブ = ESERAMair)。失敗しても止めない
;  (DOS1 の FCB の関数を使う。AirFrame の AIRFRAME.STS と同じやり方で、実機で書けている)
savelog:
        ld de,fcb
        ld c,F_CREATE
        call BDOS
        or a
        jr nz,.fail
        ld hl,1
        ld (fcb + 0Eh),hl       ; レコード長 1
        ld hl,0
        ld (fcb + 21h),hl       ; ランダムレコード 0
        ld (fcb + 23h),hl
        ld de,log
        ld c,F_SETDTA
        call BDOS
        ld hl,(logp)
        ld de,log
        or a
        sbc hl,de
        ld de,fcb
        ld c,F_WRBLK
        call BDOS
        ld de,fcb
        ld c,F_CLOSE
        call BDOS
        ld hl,s_saved
        jp puts_scr
.fail:  ld hl,s_nosave
        jp puts_scr

; ---------------------------------------------------------------------------
; 文字の表示 (画面と log の両方)
putc:   push af
        push hl
        call CHPUT
        ld hl,(logp)
        push de
        ld de,log + LOGMAX
        or a
        sbc hl,de
        pop de
        jr nc,.full
        ld hl,(logp)
        ld (hl),a
        inc hl
        ld (logp),hl
.full:  pop hl
        pop af
        ret

puts:   ld a,(hl)
        or a
        ret z
        call putc
        inc hl
        jr puts

; 画面だけに表示 (log には入れない)
puts_scr:
        ld a,(hl)
        or a
        ret z
        call CHPUT
        inc hl
        jr puts_scr

; HL から B 文字 (後ろの空白と 0 は出さない)
putn:   push hl
        push bc
        ld c,b
        ld b,0
        add hl,bc               ; 末尾から空白を数える
        pop bc
.trim:  dec hl
        ld a,(hl)
        cp ' ' + 1
        jr nc,.go
        djnz .trim
        pop hl
        ret
.go:    pop hl
.out:   ld a,(hl)
        cp ' '
        jr nc,.ok
        ld a,'.'
.ok:    call putc
        inc hl
        djnz .out
        ret

crlf:   ld a,13
        call putc
        ld a,10
        jp putc

puthex: push af
        rrca
        rrca
        rrca
        rrca
        call .nib
        pop af
.nib:   and 0Fh
        add a,'0'
        cp '9' + 1
        jr c,.p
        add a,7
.p:     jp putc

; スロット番号 (E000SSPP) を "S1" / "S3-2" で表示
putslot:
        push af
        ld a,'S'
        call putc
        pop af
        push af
        and 3
        add a,'0'
        call putc
        pop af
        bit 7,a
        ret z
        push af
        ld a,'-'
        call putc
        pop af
        rrca
        rrca
        and 3
        add a,'0'
        jp putc

; ---------------------------------------------------------------------------
s_title:    db "ERA Launcher DRIVES (drive check)", 13, 10, 0
s_kernel:   db "Kernel ", 0
s_cur:      db "  Current ", 0
s_drvtbl:   db "DRVTBL: ", 0
s_drivers:  db "Drivers (_GDRVR):", 13, 10, 0
s_indent:   db "   ", 0
s_msxdos:   db "MSX-DOS", 0
s_nextor:   db "Nextor", 0
s_nonext:   db " (none: not Nextor?)", 13, 10, 0
s_letters:  db "Drives (_GDLI):", 13, 10, 0
s_mount:    db "file mounted", 0
s_ramdisk:  db "RAM disk", 0
s_status:   db "status ", 0
s_unknown:  db "(unknown driver)", 0
s_fdd:      db "FDD (MSX-DOS driver)", 0
s_noglet:   db " (_GDLI not available)", 13, 10, 0
fcbname:    db "DRIVES  TXT"
s_saved:    db "Saved DRIVES.TXT", 13, 10, 0
s_nosave:   db "Could not save DRIVES.TXT", 13, 10, 0
s_key:      db "Press any key", 0

        include "airdeskq.inc"   ; PC (ERA Launcher) から終わらせる依頼に答える

last:                           ; ここまでをファイルに入れる (以下は作業領域)
        outend

logp:       dw 0
curdrv:     db 0
ndrv:       db 0
drvidx:     db 0
letter:     db 0
buf:        ds 64
fcb:        ds 37               ; start で "DRIVES  TXT" を入れる
dtab:       ds MAXDRV * TABSZ
log:        ds LOGMAX
            assert $ < 0DE00h, "work area too close to Disk BASIC HIMEM"
