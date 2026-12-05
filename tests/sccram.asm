; ===========================================================================
;  SCCRAM.BIN  -  SCC カートリッジ (スナッチャー / SD スナッチャーのサウンドカートリッジ, SCC-I) の
;                 RAM が使えるか調べる (実験用。ファイラーから「ｷﾄﾞｳ ｽﾙ」で動く)
;
;  SCC-I のしくみ (openMSX / Sean Young の資料より):
;    バンク切り替え: 5000h (4000-5FFF) / 7000h / 9000h / B000h に 8KB ブロックの番号 (0-15)
;    モード (BFFEh): bit4 = 1 で 4000-BFFF の全バンクが RAM (書き込める)。0 なら ROM のように読むだけ
;      ※ 書き込める間はバンク切り替えの番地も RAM になるので、切り替えはモード 0 のときにする
;    スナッチャー版はブロック 0-7、SD スナッチャー版は 8-15 に 64KB ずつ (ないブロックは FFh)
;
;  調べ方: 1) ブロックごとに 8KB を書いて、すぐ読み戻す (RAM として動くか)
;          2) 使えたブロックの先頭に別々の印を書いてから読み直す (同じ RAM が二重に見えていないか)
;  RAM の中身は消える (電源を入れた直後は何も入っていないので問題ない)。
;  スロットに ROM ("AB") があるときや、本体の RAM のスロットは調べない。
; ===========================================================================

CHGET       equ 009Fh
CHPUT       equ 00A2h
ENASLT      equ 0024h
EXPTBL      equ 0FCC1h
RAMAD2      equ 0F343h      ; Disk BASIC: ページ 2 の RAM のスロット

MODE        equ 0BFFEh
BANK0       equ 5000h

        output "build/SCCRAM.BIN"
        org 0C000h - 7
        db 0FEh
        dw start, last - 1, start

start:  ld hl,m_title
        call puts
        ; ---- スロットを聞く
.ask:   ld hl,m_slot
        call puts
.k:     call CHGET
        cp 27
        jp z,bye
        sub '1'
        jr c,.k
        cp 3
        jr nc,.k
        inc a                   ; 1-3
        ld (slot),a
        add a,'0'
        call CHPUT
        ld a,(slot)
        ld e,a
        ld d,0
        ld hl,EXPTBL
        add hl,de
        ld a,(hl)
        and 80h
        jr z,.prim
        ld hl,m_sub
        call puts
.s:     call CHGET
        cp 27
        jp z,bye
        sub '0'
        jr c,.s
        cp 4
        jr nc,.s
        ld b,a
        add a,'0'
        call CHPUT
        ld a,b
        add a,a
        add a,a
        or 80h
        ld b,a
        ld a,(slot)
        or b
        ld (slot),a
.prim:  call crlf
        ld a,(RAMAD2)
        ld b,a
        ld a,(slot)
        cp b
        jr nz,.go
        ld hl,m_ram
        call puts
        jr .ask

        ; ---- 調べる (割り込みは止めたまま)
.go:    ld hl,m_wait
        call puts
        di
        ld (spsave),sp          ; BASIC のスタックはページ 2 (CLEAR 200,&HBFFF の下) にあるので、
        ld sp,stack             ; 切り替える前にページ 3 の自前のスタックに移る
        ld a,(slot)
        ld h,40h
        call ENASLT
        ld a,(slot)
        ld h,80h
        call ENASLT
        ld hl,(4000h)
        ld de,4241h             ; "AB"
        or a
        sbc hl,de
        jr nz,.test
        call restore
        ld hl,m_rom
        call puts
        jp start.ask

.test:  xor a
        ld (MODE),a
        ; 1) ブロックごとに書いてすぐ読み戻す
        ld c,0
.t1:    call select
        ld a,10h
        ld (MODE),a
        call fill
        xor a
        ld (MODE),a
        call check              ; A = 0 ない / 1 使える / 2 おかしい
        ld hl,result
        ld b,0
        add hl,bc
        ld (hl),a
        inc c
        ld a,c
        cp 16
        jr nz,.t1
        ; 2) 使えたブロックに印を書く
        ld c,0
.t2:    call isok
        jr nz,.n2
        call select
        ld a,10h
        ld (MODE),a
        ld a,c
        xor 0A5h
        ld (4000h),a
        cpl
        ld (4001h),a
        xor a
        ld (MODE),a
.n2:    inc c
        ld a,c
        cp 16
        jr nz,.t2
        ; 印が残っているか (ほかのブロックに上書きされていたら二重に見えている)
        ld c,0
.t3:    call isok
        jr nz,.n3
        call select
        ld a,c
        xor 0A5h
        ld hl,4000h
        cp (hl)
        jr nz,.dup
        cpl
        inc hl
        cp (hl)
        jr z,.n3
.dup:   ld hl,result
        ld b,0
        add hl,bc
        ld (hl),3
.n3:    inc c
        ld a,c
        cp 16
        jr nz,.t3
        call restore

        ; ---- 結果
        call crlf
        ld c,0
.p:     ld a,c
        and 3
        call z,crlf
        ld a,' '
        call CHPUT
        ld a,c
        call hex2
        ld a,':'
        call CHPUT
        ld hl,result
        ld b,0
        add hl,bc
        ld a,(hl)
        add a,a
        add a,a
        ld e,a
        ld d,0
        ld hl,m_res
        add hl,de
        ld b,4
.pc:    ld a,(hl)
        call CHPUT
        inc hl
        djnz .pc
        inc c
        ld a,c
        cp 16
        jr nz,.p
        call crlf
        call crlf
        ; 使える KB
        ld hl,result
        ld b,16
        ld e,0
.cnt:   ld a,(hl)
        cp 1
        jr nz,.nc
        inc e
.nc:    inc hl
        djnz .cnt
        ld hl,m_kb1
        call puts
        ld a,e
        add a,a
        add a,a
        add a,a                 ; x 8KB
        call dec3
        ld hl,m_kb2
        call puts
        ld a,e
        or a
        ld hl,m_none
        jr z,.msg
        ld hl,m_okmsg
.msg:   call puts
bye:    ld hl,m_key
        call puts
        call CHGET
        ret

; ---- C 番のブロックを 4000-5FFF に出す (モード 0 のときに呼ぶ)
select: ld a,c
        ld (BANK0),a
        ret

isok:   ld hl,result
        ld b,0
        add hl,bc
        ld a,(hl)
        cp 1
        ret

; ---- 4000-5FFF に C 番用の模様を書く
seed:   ld a,c
        add a,a
        add a,a
        add a,a
        add a,c                 ; x 9
        xor 5Ah
        ld e,a
        ret

fill:   call seed
        ld hl,4000h
.f:     ld a,l
        xor h
        xor e
        ld (hl),a
        inc hl
        ld a,h
        cp 60h
        jr nz,.f
        ret

; ---- 読み戻す。A = 0 (全部 FFh: ない) / 1 (全部合う) / 2 (合わない)
check:  call seed
        ld hl,4000h
        ld d,0FFh               ; 全部の AND
        ld b,0                  ; 合わなかった
.c:     ld a,d
        and (hl)
        ld d,a
        ld a,l
        xor h
        xor e
        cp (hl)
        jr z,.ok
        ld b,1
.ok:    inc hl
        ld a,h
        cp 60h
        jr nz,.c
        ld a,b
        or a
        ld a,1
        ret z
        ld a,d
        inc a
        ld a,0
        ret z
        ld a,2
        ret

; ---- バンクとモードを元に戻し、ページ 1 / 2 を BASIC に戻す
restore:
        xor a
        ld (MODE),a
        ld (5000h),a
        inc a
        ld (7000h),a
        inc a
        ld (9000h),a
        inc a
        ld (0B000h),a
        ld a,(EXPTBL)
        ld h,40h
        call ENASLT
        ld a,(RAMAD2)
        ld h,80h
        call ENASLT
        pop hl                  ; 戻り先
        ld sp,(spsave)          ; BASIC のスタックに戻る
        ei
        jp (hl)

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

hex2:   push af
        rrca
        rrca
        rrca
        rrca
        call .h
        pop af
.h:     and 0Fh
        add a,'0'
        cp '9' + 1
        jr c,.o
        add a,7
.o:     jp CHPUT

dec3:   ld d,'0' - 1            ; 100 の位
.d1:    inc d
        sub 100
        jr nc,.d1
        add a,100
        ld b,a
        ld a,d
        cp '0'
        call nz,CHPUT
        ld c,d
        ld a,b
        ld d,'0' - 1
.d2:    inc d
        sub 10
        jr nc,.d2
        add a,10
        ld b,a
        ld a,d
        cp '0'
        jr nz,.p10
        ld a,c
        cp '0'
        jr z,.s10
        ld a,d
.p10:   call CHPUT
.s10:   ld a,b
        add a,'0'
        jp CHPUT

m_title: db 12, "SCC ｶｰﾄﾘｯｼﾞ ﾉ RAM ﾁｪｯｸ", 13, 10
         db "(ｽﾅｯﾁｬｰ / SD ｽﾅｯﾁｬｰ ﾉ SCC)", 13, 10, 13, 10, 0
m_slot:  db "SCC ﾉ ｽﾛｯﾄ (1-3, ESC=ﾔﾒﾙ) ? ", 0
m_sub:   db "-", 0
m_ram:   db "ｺﾉ ｽﾛｯﾄﾊ ﾎﾝﾀｲﾉ RAM ﾃﾞｽ", 13, 10, 0
m_rom:   db "ROM ｶﾞ ｱﾘﾏｽ (SCC ﾃﾞﾊ ｱﾘﾏｾﾝ)", 13, 10, 0
m_wait:  db "ｼﾗﾍﾞﾃｲﾏｽ...", 13, 10, 0
m_res:   db "--  OK  NG  x2  "     ; 0 ない / 1 使える / 2 おかしい / 3 二重
m_kb1:   db "ﾂｶｴﾙ RAM: ", 0
m_kb2:   db "KB", 13, 10, 0
m_none:  db "RAM ｶﾞ ﾐﾂｶﾘﾏｾﾝ", 13, 10, 0
m_okmsg: db "ROM ﾉ ｷﾄﾞｳﾆ ﾂｶｴｿｳﾃﾞｽ", 13, 10, 0
m_key:   db 13, 10, "ﾅﾆｶ ｷｰｦ ｵｽﾄ ﾓﾄﾞﾘﾏｽ", 0

spsave: dw 0
slot:   db 0
result: ds 16
        ds 128
stack:
last:
