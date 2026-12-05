; テスト ROM 共通: ESC を待ち、押されたら SCC カートリッジ (SCC-I) の RAM の ROM ヘッダを消してリセットする
;  (SCC の RAM は電源を短く切っても残るので、こうしないと何度でも同じ ROM が起動してしまう)
;  ROM はページ 1 (ブロック 0) で動いている。モード (BFFEh) を書くためにページ 2 も自分のスロットにする。
RSLREG  equ 0138h
ENASLT  equ 0024h
CHGET   equ 009Fh
EXPTBL  equ 0FCC1h
SLTTBL  equ 0FCC5h

esc_wait:
        ld hl,m_esc
        call puts
        ei
.k:     call CHGET
        cp 27
        jr nz,.k
        di
        call myslot
        ld h,80h
        call ENASLT             ; ページ 2 も SCC に (割り込みは止まったまま)
        xor a
        ld (0BFFEh),a
        ld a,2
        ld (9000h),a            ; ページ 2 はブロック 2
        ld a,10h
        ld (0BFFEh),a           ; RAM に書ける
        xor a
        ld (4000h),a            ; "AB" を消す
        ld (4001h),a
        ld (8000h),a
        ld (8001h),a
        ld (0BFFEh),a           ; 読むだけに戻す
        rst 0

; ページ 1 (自分) のスロット → A (ENASLT の形)
myslot: call RSLREG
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
        ret p
        ld c,a
        ld hl,SLTTBL
        and 3
        ld e,a
        ld d,0
        add hl,de
        ld a,(hl)
        and 0Ch
        or c
        ret

m_esc:  db 13, 10, "ESC: ROM ｦ ｹｼﾃ ERA Launcher ﾆ ﾓﾄﾞﾙ", 0
