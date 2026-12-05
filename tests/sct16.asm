; SCCT16.ROM - SCC カートリッジ起動の確認用 16KB ROM (4000h-7FFFh)
;  起動すると画面にメッセージを出し、ROM の最後 (7FF0h) の印を読めるか確かめる
CHPUT   equ 00A2h
INITXT  equ 006Ch
BEEP    equ 00C0h

        output "build/SCCT16.ROM"
        org 4000h
        db "AB"
        dw init, 0, 0, 0
        ds 6, 0

init:   call INITXT
        ld hl,m_title
        call puts
        ld hl,7FF0h
        ld de,sig
        ld b,8
.c:     ld a,(de)
        cp (hl)
        jr nz,.ng
        inc hl
        inc de
        djnz .c
        ld hl,m_ok
        jr .p
.ng:    ld hl,m_ng
.p:     call puts
        call BEEP
        ld hl,m_end
        call puts
        ei
.l:     halt
        jr .l

puts:   ld a,(hl)
        or a
        ret z
        call CHPUT
        inc hl
        jr puts

sig:    db "END-16K!"
m_title: db "SCC ROM TEST (16KB ROM)", 13, 10, 13, 10
         db "ROM ｶﾞ ｷﾄﾞｳ ｼﾏｼﾀ", 13, 10, 0
m_ok:   db "16KB ﾉ ｻｲｺﾞﾏﾃﾞ ﾖﾒﾏｼﾀ: OK", 13, 10, 0
m_ng:   db "16KB ﾉ ｻｲｺﾞｶﾞ ﾁｶﾞｲﾏｽ: NG", 13, 10, 0
m_end:  db 13, 10, "ﾃﾞﾝｹﾞﾝｦ ｷﾙﾄ AirDesk ﾆ ﾓﾄﾞﾘﾏｽ", 0

        ds 7FF0h - $, 0FFh
        db "END-16K!"
        ds 8000h - $, 0FFh
