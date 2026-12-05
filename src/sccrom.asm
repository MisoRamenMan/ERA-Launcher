; ===========================================================================
;  SCCROM.BIN  -  ERA Launcher ファイラー用: ROM ファイルを SCC カートリッジ (スナッチャー SCC = SCC-I) の
;                 RAM に読み込み、カートリッジとして起動する (実験)
;
;  使い方 (AIRRUN.BAS が書く):
;     CLEAR 200,&H9FFF : BLOAD "SCCROM.BIN"
;     POKE &HC003,最初のブロック : POKE &HC004,ブロック数 : C005h-C00Fh にファイル名 (FCB 形式 11 文字)
;     DEFUSR=&HC000 : A=USR(0)        (やめたとき・失敗したときは BASIC に戻る)
;
;  SCC-I: バンク切り替え 5000h / 7000h / 9000h / B000h、モード BFFEh (bit4 = 4000-BFFF が RAM)。
;         書き込める間はバンク切り替えの番地も RAM になるので、切り替えはモード 0 のときにする。
;  読み込みは A000h-BFFFh (CLEAR で BASIC の外にした 8KB) を通す。BASIC のスタックはページ 2 にあるので、
;  最初から最後までページ 3 の自前のスタックを使う。
;  起動: バンクを 0,1,2,3 に戻し、モード 0 (読むだけ) にしてから 0000h (ソフトリセット)。
;        RAM は電源を切るまで残るので、リセットボタンでも同じ ROM が起動する。
; ===========================================================================

CHGET       equ 009Fh
CHPUT       equ 00A2h
RDSLT       equ 000Ch
ENASLT      equ 0024h
EXPTBL      equ 0FCC1h
RAMAD2      equ 0F343h      ; Disk BASIC: ページ 2 の RAM のスロット
RAMAD3      equ 0F344h
BDOS        equ 0F37Dh
_FOPEN      equ 0Fh
_SETDTA     equ 1Ah
_RDBLK      equ 27h

MODE        equ 0BFFEh
BUF         equ 0A000h

        output "build/SCCROM.BIN"
        org 0C000h - 7
        db 0FEh
        dw start, last - 1, start

start:  jr main
        db 0
p_first: db 0               ; C003h 最初のブロック (0-7)
p_count: db 1               ; C004h ブロック数
p_name: db "ROM        "    ; C005h-C00Fh

main:   ld (spsave),sp
        ld sp,stack
        ld hl,m_title
        call puts
        ; ---- SCC カートリッジを探す
        call findscc
        ld hl,m_noscc
        jp c,fail
        ld hl,m_slot
        call puts
        ld a,(scc)
        and 3
        add a,'0'
        call CHPUT
        ld a,(scc)
        bit 7,a
        jr z,.p
        ld a,'-'
        call CHPUT
        ld a,(scc)
        rrca
        rrca
        and 3
        add a,'0'
        call CHPUT
.p:     call crlf
        ; ---- ファイルを開く
        ld hl,p_name
        ld de,fcb + 1
        ld bc,11
        ldir
        ld de,fcb
        ld c,_FOPEN
        call BDOS
        or a
        ld hl,m_open
        jp nz,fail
        ld hl,1
        ld (fcb + 14),hl        ; レコードの大きさ 1 バイト
        ld hl,0
        ld (fcb + 33),hl
        ld (fcb + 35),hl
        ld de,BUF
        ld c,_SETDTA
        call BDOS
        ; ---- 前の ROM が残っていても起動しないよう、ヘッダの場所 (ブロック 0 と 2) を消す
        call clearbuf
        xor a
        call putblock
        ld a,2
        call putblock
        ; ---- 読み込む
        ld hl,m_load
        call puts
        ld a,(p_first)
        ld (blk),a
        ld a,(p_count)
        ld (left),a
.l:     call clearbuf
        ld de,fcb
        ld hl,2000h
        ld c,_RDBLK
        call BDOS               ; ファイルの終わりなら足りない分は FFh のまま
        ld a,(blk)
        call putblock
        ld a,'.'
        call CHPUT
        ld hl,blk
        inc (hl)
        ld hl,left
        dec (hl)
        jr nz,.l
        call crlf
        ; ---- 起動するか聞く
        ld hl,m_ready
        call puts
.k:     call CHGET
        cp 13
        jr z,boot
        cp 27
        jr nz,.k
        ; やめる: ヘッダを消して BASIC (ファイラー) に戻る
        call clearbuf
        xor a
        call putblock
        ld a,2
        call putblock
        ld hl,m_cancel
        call puts
        jr back

boot:   ld hl,m_boot
        call puts
        di
        call pages_scc
        xor a
        ld (MODE),a
        ld (5000h),a
        inc a
        ld (7000h),a
        inc a
        ld (9000h),a
        inc a
        ld (0B000h),a
        rst 0                   ; ソフトリセット (BIOS がスロットを調べて、SCC の ROM を起動する)

fail:   call puts
        ld hl,m_key
        call puts
        call CHGET
back:   ld sp,(spsave)
        ret

; ---- SCC-I を探す。見つかれば (scc) にスロット、CF = 0
;  ROM ("AB") のあるスロット・本体 RAM のスロットには触らない。
;  モード bit4 で書けて、モード 0 では書けない RAM なら SCC-I とみなす (普通の RAM と区別する)
findscc:
        ld c,1
.pr:    ld hl,EXPTBL
        ld b,0
        add hl,bc
        ld a,(hl)
        and 80h
        jr nz,.ex
        ld a,c
        call try
        ret nc
        jr .np
.ex:    ld b,0
.sl:    ld a,b
        add a,a
        add a,a
        or 80h
        or c
        push bc
        call try
        pop bc
        ret nc
        inc b
        ld a,b
        cp 4
        jr nz,.sl
.np:    inc c
        ld a,c
        cp 4
        jr nz,.pr
        scf
        ret

try:    ld (scc),a
        ld hl,RAMAD2
        cp (hl)
        jr z,.no
        ld hl,RAMAD3
        cp (hl)
        jr z,.no
        ld hl,4000h
        call hasab
        jr z,.no
        ld hl,8000h
        call hasab
        jr z,.no
        push bc
        di
        call pages_scc
        xor a
        ld (MODE),a
        ld (5000h),a            ; ブロック 0 を 4000h に
        ld a,10h
        ld (MODE),a
        ld hl,4000h
        ld a,(hl)
        cpl
        ld (hl),a
        cp (hl)
        ld d,1                  ; 1 = 書けなかった
        jr nz,.m0
        ld d,0
        xor a                   ; モード 0 では書けないこと
        ld (MODE),a
        ld a,(hl)
        cpl
        ld (hl),a
        cp (hl)
        jr nz,.m0
        ld d,1                  ; 書けてしまった = 普通の RAM
.m0:    xor a
        ld (MODE),a
        push de                 ; ENASLT はレジスタを壊すので結果 (D) を守る
        call pages_basic
        pop de
        pop bc
        ld a,d
        or a
        ret z                   ; CF = 0
.no:    scf
        ret

; HL の番地に "AB" があれば Z (スロット (scc) を RDSLT で読む)
hasab:  push bc
        push hl
        ld a,(scc)
        call RDSLT
        pop hl
        push af
        inc hl
        ld a,(scc)
        call RDSLT
        ld e,a
        pop af
        pop bc
        ei
        cp 'A'
        ret nz
        ld a,e
        cp 'B'
        ret

; ---- ページ 1 / 2 を SCC に (割り込みは止まる)
pages_scc:
        ld a,(scc)
        ld h,40h
        call ENASLT
        ld a,(scc)
        ld h,80h
        jp ENASLT

; ---- ページ 1 を BIOS / BASIC、ページ 2 を RAM に戻す
pages_basic:
        ld a,(EXPTBL)
        ld h,40h
        call ENASLT
        ld a,(RAMAD2)
        ld h,80h
        call ENASLT
        ei
        ret

; ---- BUF (8KB) を A 番のブロックに書く
putblock:
        di
        push af
        call pages_scc
        xor a
        ld (MODE),a
        pop af
        ld (5000h),a
        ld a,10h
        ld (MODE),a
        ld a,(RAMAD2)           ; ページ 2 だけ RAM に戻して写す (ページ 1 は SCC のまま)
        ld h,80h
        call ENASLT
        ld hl,BUF
        ld de,4000h
        ld bc,2000h
        ldir
        ld a,(scc)
        ld h,80h
        call ENASLT
        xor a
        ld (MODE),a
        jp pages_basic

clearbuf:
        ld hl,BUF
        ld de,BUF + 1
        ld bc,1FFFh
        ld (hl),0FFh
        ldir
        ret

; ---- 表示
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

m_title:  db 12, "SCC ｶｰﾄﾘｯｼﾞ ﾃﾞ ROM ｦ ｷﾄﾞｳ (ｼﾞｯｹﾝ)", 13, 10, 13, 10, 0
m_noscc:  db "SCC ｶｰﾄﾘｯｼﾞ (ｽﾅｯﾁｬｰ ﾉ SCC) ｶﾞ", 13, 10, "ﾐﾂｶﾘﾏｾﾝ", 13, 10, 0
m_slot:   db "SCC: ｽﾛｯﾄ ", 0
m_open:   db "ROM ﾌｧｲﾙｶﾞ ﾋﾗｹﾏｾﾝ", 13, 10, 0
m_load:   db "ﾖﾐｺﾝﾃﾞｲﾏｽ ", 0
m_ready:  db 13, 10, "RET: ｷﾄﾞｳ ｽﾙ  ESC: ﾔﾒﾙ", 13, 10, 13, 10
          db "ﾘｾｯﾄ ﾎﾞﾀﾝﾃﾞﾓ ｷﾄﾞｳ ｼﾏｽ", 13, 10
          db "ﾓﾄﾞﾙﾄｷﾊ ﾃﾞﾝｹﾞﾝｦ 1-2ﾌﾝ ｷｯﾃｸﾀﾞｻｲ", 13, 10, 0
m_cancel: db "ﾔﾒﾏｼﾀ", 13, 10, 0
m_boot:   db "ｷﾄﾞｳ ｼﾏｽ...", 0
m_key:    db 13, 10, "ﾅﾆｶ ｷｰｦ ｵｽﾄ ﾓﾄﾞﾘﾏｽ", 0

scc:    db 0
blk:    db 0
left:   db 0
spsave: dw 0
fcb:    db 0
        ds 36
        ds 160
stack:
last:
