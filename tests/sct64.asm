; SCCT64.ROM - SCC カートリッジ起動の確認用 64KB MegaROM (コナミ SCC 方式, 8KB x 8)
;  各ブロックの最後 (オフセット 1FF0h) に "SCCBLK" + 番号。7000h でブロックを 6000h-7FFFh に出して確かめる。
;  最後に SCC で音を 2 つ鳴らす (9000h に 3Fh で 9800h- が SCC のレジスタ)。
;  プログラムはブロック 0 (4000h-5FFFh) の中だけで動く。
CHPUT   equ 00A2h
INITXT  equ 006Ch
RSLREG  equ 0138h
ENASLT  equ 0024h
EXPTBL  equ 0FCC1h
SLTTBL  equ 0FCC5h

        output "build/SCCT64.ROM"
        org 4000h
        db "AB"
        dw init, 0, 0, 0
        ds 6, 0

init:   call INITXT
        ld hl,m_title
        call puts
        ; ---- バンク切り替え
        ld c,0
        ld ix,0                 ; IXL = NG の数
.b:     ld a,c
        ld (7000h),a
        ld a,' '
        call CHPUT
        ld a,c
        add a,'0'
        call CHPUT
        ld a,':'
        call CHPUT
        ld hl,7FF0h
        ld de,sig
        ld b,6
.c:     ld a,(de)
        cp (hl)
        jr nz,.ng
        inc hl
        inc de
        djnz .c
        ld a,(hl)
        cp c
        jr nz,.ng
        ld hl,m_ok
        jr .p
.ng:    ld hl,m_ng
        inc ixl
.p:     call puts
        ld a,c
        and 3
        cp 3
        call z,crlf
        inc c
        ld a,c
        cp 8
        jr nz,.b
        ld a,1
        ld (7000h),a
        call crlf
        ld a,ixl
        or a
        ld hl,m_bank_ok
        jr z,.r
        ld hl,m_bank_ng
.r:     call puts

        ; ---- SCC の音 (ページ 2 も自分のスロットにする)
        ld hl,m_sound
        call puts
        call RSLREG
        rrca
        rrca
        and 3
        ld c,a
        ld b,0
        ld hl,EXPTBL
        add hl,bc
        ld a,(hl)
        and 80h
        or c
        ld c,a
        jp p,.prim
        ld hl,SLTTBL
        ld a,c
        and 3
        ld e,a
        ld d,0
        add hl,de
        ld a,(hl)
        and 0Ch                 ; ページ 1 の拡張スロット
        or c
        ld c,a
.prim:  ld a,c
        ld h,80h
        call ENASLT             ; 割り込みは止まったまま
        ld a,3Fh
        ld (9000h),a
        ld hl,9800h             ; チャンネル 1 の波形 (矩形波)
        ld b,16
.w1:    ld (hl),60h
        inc hl
        djnz .w1
        ld b,16
.w2:    ld (hl),0A0h
        inc hl
        djnz .w2
        ld a,0Fh
        ld (988Ah),a            ; 音量
        ld hl,126               ; 約 880Hz
        ld (9880h),hl
        ld a,1
        ld (988Fh),a            ; チャンネル 1 を鳴らす
        call wait
        ld hl,94                ; 約 1175Hz
        ld (9880h),hl
        call wait
        xor a
        ld (988Fh),a
        ld (988Ah),a
        ld a,2
        ld (9000h),a

        ld hl,m_end
        call puts
        ei
.l:     halt
        jr .l

wait:   ld de,450
.d:     ld b,0
.i:     djnz .i
        dec de
        ld a,d
        or e
        jr nz,.d
        ret

puts:   ld a,(hl)
        or a
        ret z
        call CHPUT
        inc hl
        jr puts

crlf:   ld a,13
        call CHPUT
        ld a,10
        jp CHPUT

sig:    db "SCCBLK"
m_title: db "SCC ROM TEST (64KB SCC MEGAROM)", 13, 10, 13, 10
         db "ROM ｶﾞ ｷﾄﾞｳ ｼﾏｼﾀ", 13, 10, 13, 10, "BANK:", 13, 10, 0
m_ok:   db "OK  ", 0
m_ng:   db "NG  ", 0
m_bank_ok: db "ﾊﾞﾝｸ ｷﾘｶｴ: OK (8 ﾌﾞﾛｯｸ)", 13, 10, 0
m_bank_ng: db "ﾊﾞﾝｸ ｷﾘｶｴ: NG ｱﾘ", 13, 10, 0
m_sound: db 13, 10, "SCC ﾉ ｵﾄ: ﾋﾟ ﾎﾟ", 13, 10, 0
m_end:  db 13, 10, "ﾃﾞﾝｹﾞﾝｦ ｷﾙﾄ AirDesk ﾆ ﾓﾄﾞﾘﾏｽ", 0

        ds 5FF0h - $, 0FFh
        db "SCCBLK", 0
        ds 6000h - $, 0FFh

        macro BLOCK n
        org 6000h
        ds 1FF0h, 0FFh
        db "SCCBLK", n
        ds 9, 0FFh
        endm
        BLOCK 1
        BLOCK 2
        BLOCK 3
        BLOCK 4
        BLOCK 5
        BLOCK 6
        BLOCK 7
