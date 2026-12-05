; ===========================================================================
;  AIRFD.BIN  -  ERA Launcher ファイラー用: 内蔵 FDD のドライブ文字を調べる
;
;  ファイラー (AIRPC.BAS) が「FDD にコピー」するときに使う。FDD リンクと同じく、
;  「Nextor ではない (MSX-DOS の) ドライバのドライブ」を FDD とする。
;  ディスクには触らない。結果は C003h に置く (0 = A: ... 7 = H:、FFh = 見つからない)。
;
;  使い方 (BASIC):
;     CLEAR 200,&HBFFF : BLOAD "AIRFD.BIN",R : D = PEEK(&HC003)
; ===========================================================================

BDOS        equ 0F37Dh      ; Disk BASIC からの BDOS 呼び出し口
_GDRVR      equ 78h
_GDLI       equ 79h

        output "build/AIRFD.BIN"
        org 0C000h - 7
        db 0FEh
        dw start, last - 1, start

start:  jr find
        db 0
result: db 0FFh             ; C003h

find:   xor a
.d:     ld (letter),a
        ld hl,gbuf
        ld c,_GDLI          ; A = ドライブ (0 = A:)
        call BDOS
        or a
        jr nz,.none         ; Nextor がない
        ld a,(gbuf + 0)
        cp 1                ; 1 = ドライバに割り当てられたドライブ
        jr nz,.n
        ld a,(gbuf + 1)
        ld d,a              ; ドライバのスロット
        ld a,(gbuf + 2)
        ld e,a              ; セグメント
        xor a
        ld hl,gbuf
        ld c,_GDRVR
        call BDOS
        or a
        jr nz,.n
        ld a,(gbuf + 4)
        bit 7,a             ; 7 ビット目が 1 = Nextor のドライバ
        jr nz,.n
        ld a,(letter)
        ld (result),a
        ret
.n:     ld a,(letter)
        inc a
        cp 8
        jr c,.d
.none:  ld a,0FFh
        ld (result),a
        ret

letter: db 0
gbuf:   ds 64
last:
