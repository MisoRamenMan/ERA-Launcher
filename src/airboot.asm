; ===========================================================================
;  AIRBOOT.BIN  -  AirDesk ファイラー用: ESERAMair に置いた DSK から起動する
;
;  Nextor の「ディスクエミュレーション」(一回だけのモード) を使う。SOFARUN と同じ仕組み。
;   1. 今のドライブ (ESERAMair) の DSK ファイルの場所を、ルートディレクトリと FAT から求める
;      (ひと続きに置かれていなければ起動しない)
;   2. エミュレーションのデータファイル AIRBOOT.EMU を書く (DSK の最初のセクタと大きさ)
;   3. A000h に "NEXTOR_EMU_DATA" + データファイルの場所を置いてリセットする
;      → Nextor が DSK を A: として (DOS1 モードで) 起動する。もう一度リセットすれば元に戻る
;  条件: Nextor 2.1 以降、ESERAMair のドライバがデバイス型 (bit0)、一番目のコントローラー
;
;  使い方 (BASIC): ファイル名 (FCB 形式 11 文字) を C003h に置いてから実行する
;     CLEAR 200,&HBFFF : BLOAD "AIRBOOT.BIN" : (POKE で C003h-C00Dh) : DEFUSR=&HC000 : A=USR(0)
;  起動できなかったときは理由を表示して BASIC に戻る。
; ===========================================================================

CHPUT       equ 00A2h
CHGET       equ 009Fh
KILBUF      equ 0156h
CALSLT      equ 001Ch
EXPTBL      equ 0FCC1h
BDOS        equ 0F37Dh

F_CLOSE     equ 10h
F_CREATE    equ 16h
_CURDRV     equ 19h
F_SETDTA    equ 1Ah
F_WRBLK     equ 26h
F_RDABS     equ 2Fh
_GDRVR      equ 78h
_GDLI       equ 79h

EMUPTR      equ 0A000h      ; 一回だけのエミュレーションの合図 (Nextor がリセット後に見る)
FATBUF      equ 0A800h      ; FAT を読む場所 (12 セクタまで。BASIC のプログラムより上)
FATMAX      equ 12

        output "build/AIRBOOT.BIN"
        org 0C000h - 7
        db 0FEh
        dw start, last - 1, start

start:  jr main
        db 0
imgname: db "AIRBOOT DSK"        ; C003h: 起動する DSK (FCB 形式)

main:
        ld hl,s_title
        call puts

        ; ---- ESERAMair のドライブとドライバ
        ld c,_CURDRV
        call BDOS
        ld (drv),a
        ld hl,gbuf
        ld c,_GDLI
        call BDOS
        or a
        ld hl,e_nonx
        jp nz,fail
        ld a,(gbuf)
        cp 1
        ld hl,e_drive
        jp nz,fail
        ld a,(gbuf + 4)
        ld (dev),a
        ld a,(gbuf + 5)
        ld (lun),a
        ld hl,gbuf + 6
        ld de,part
        ld bc,4
        ldir
        ld a,(gbuf + 1)
        ld d,a
        ld a,(gbuf + 2)
        ld e,a
        xor a
        ld hl,dbuf
        ld c,_GDRVR
        call BDOS
        or a
        ld hl,e_drive
        jp nz,fail
        ld a,(dbuf + 4)
        and 81h
        cp 81h                  ; Nextor のドライバで、デバイス型
        ld hl,e_devb
        jp nz,fail

        ; ---- BPB
        ld de,0
        ld h,1
        call rdabs
        ld hl,e_read
        jp nz,fail
        ld hl,(secbuf + 11)
        ld de,512
        or a
        sbc hl,de
        ld hl,e_bpb
        jp nz,fail
        ld a,(secbuf + 13)
        ld (spc),a
        ld hl,(secbuf + 14)     ; 予約セクタ = FAT の始め
        ld (fatstart),hl
        ld de,(secbuf + 22)     ; FAT のセクタ数
        ld (fatsz),de
        ld a,(secbuf + 16)      ; FAT の数
        ld b,a
.f:     add hl,de
        djnz .f
        ld (rootstart),hl
        ld de,(secbuf + 17)     ; ルートのエントリ数 / 16 = セクタ数
        ld b,4
.r:     srl d
        rr e
        djnz .r
        ld (rootsecs),de
        add hl,de
        ld (datastart),hl

        ; ---- DSK ファイルを探す
        ld hl,imgname
        call findfile
        ld hl,e_nofile
        jp nz,fail
        ld hl,(fcl)
        ld (imgclus),hl
        ld hl,(fsize)           ; セクタ数 = 大きさ / 512 (24 ビットまで)
        ld a,(fsize + 2)
        ld l,h
        ld h,a
        srl h
        rr l
        ld (imgsecs),hl
        ld a,h
        or l
        ld hl,e_small
        jp z,fail

        ; ---- ひと続きか (FAT をたどる)
        ld hl,(fatsz)
        ld de,FATMAX + 1
        or a
        sbc hl,de
        ld hl,e_bigfat
        jp nc,fail
        ld de,(fatstart)
        ld a,(fatsz)
        ld h,a
        ld a,(drv)
        ld l,a
        push hl
        ld de,FATBUF
        ld c,F_SETDTA
        call BDOS
        pop hl
        ld de,(fatstart)
        ld c,F_RDABS
        call BDOS
        or a
        ld hl,e_read
        jp nz,fail
        ld hl,(imgsecs)         ; クラスタ数 = ceil(セクタ数 / spc)
        ld a,(spc)
        dec a
        ld e,a
        ld d,0
        add hl,de
        ld a,(spc)
.cs:    rrca
        jr c,.csd
        srl h
        rr l
        jr .cs
.csd:   ld b,h
        ld c,l                  ; BC = クラスタ数
        ld hl,(imgclus)
.ck:    dec bc
        ld a,b
        or c
        jr z,.ckok
        push hl
        push bc
        call fatnext
        pop bc
        pop hl
        inc hl
        or a
        sbc hl,de               ; 次のクラスタ = 今 + 1 ?
        add hl,de
        jr z,.ck
        ld hl,e_frag
        jp fail
.ckok:
        ; ---- DSK の最初のセクタ
        ld hl,(imgclus)
        call clus2sec
        ld hl,sector
        ld de,emudata + 24 + 2
        ld bc,4
        ldir
        ld hl,(imgsecs)
        ld (emudata + 24 + 6),hl

        ; ---- データファイル AIRBOOT.EMU を書く
        ld hl,emuname
        ld de,fcb + 1
        ld bc,11
        ldir
        xor a
        ld (fcb),a
        ld hl,fcb + 12
        ld b,25
.fz:    ld (hl),a
        inc hl
        djnz .fz
        ld de,fcb
        ld c,F_CREATE
        call BDOS
        or a
        ld hl,e_write
        jp nz,fail
        ld hl,1
        ld (fcb + 14),hl
        ld de,emudata
        ld c,F_SETDTA
        call BDOS
        ld hl,32
        ld de,fcb
        ld c,F_WRBLK
        call BDOS
        push af
        ld de,fcb
        ld c,F_CLOSE
        call BDOS
        pop af
        or a
        ld hl,e_write
        jp nz,fail
        ld hl,emuname
        call findfile
        ld hl,e_write
        jp nz,fail
        ld hl,(fcl)
        call clus2sec

        ; ---- 合図を置いてリセット
        ld hl,s_boot
        call puts
        ld hl,emusig
        ld de,EMUPTR
        ld bc,16
        ldir
        ld a,(dev)
        ld (EMUPTR + 10h),a
        ld a,(lun)
        ld (EMUPTR + 11h),a
        ld hl,sector
        ld de,EMUPTR + 12h
        ld bc,4
        ldir
        ld b,0                  ; 文字が見えるよう少し待つ
.w:     halt
        djnz .w
        ld iy,(EXPTBL - 1)      ; IYh = BIOS のスロット
        ld ix,0
        jp CALSLT               ; 0000h へ: リセット

; 起動できない: 理由を表示して BASIC に戻る
fail:   push hl
        ld hl,s_fail
        call puts
        pop hl
        call puts
        ld hl,s_key
        call puts
        call KILBUF
        call CHGET
        ret

; ---------------------------------------------------------------- 下請け
; セクタを読む: DE = セクタ, H = 数 → secbuf。Z = 成功
rdabs:  push de
        push hl
        ld de,secbuf
        ld c,F_SETDTA
        call BDOS
        pop hl
        pop de
        ld a,(drv)
        ld l,a
        ld c,F_RDABS
        call BDOS
        or a
        ret

; ルートディレクトリで名前 (HL, 11 文字) を探す → fcl, fsize。Z = 見つかった
findfile:
        ld (fname),hl
        ld hl,(rootstart)
        ld (rsec),hl
        ld hl,(rootsecs)
        ld (rleft),hl
.sec:   ld hl,(rleft)
        ld a,h
        or l
        jr z,.no
        dec hl
        ld (rleft),hl
        ld de,(rsec)
        ld h,1
        call rdabs
        jr nz,.no
        ld hl,(rsec)
        inc hl
        ld (rsec),hl
        ld ix,secbuf
        ld b,16
.ent:   ld a,(ix)
        or a
        jr z,.no                ; ここから先は空き
        push bc
        ld hl,(fname)
        push ix
        pop de
        ld b,11
.cmp:   ld a,(de)
        cp (hl)
        jr nz,.ne
        inc hl
        inc de
        djnz .cmp
        pop bc
        ld l,(ix + 26)
        ld h,(ix + 27)
        ld (fcl),hl
        ld l,(ix + 28)
        ld h,(ix + 29)
        ld (fsize),hl
        ld l,(ix + 30)
        ld h,(ix + 31)
        ld (fsize + 2),hl
        xor a
        ret
.ne:    pop bc
        ld de,32
        add ix,de
        djnz .ent
        jr .sec
.no:    or 1
        ret

; FAT12 で HL の次のクラスタ → DE
fatnext:
        ld d,h
        ld e,l
        srl d
        rr e                    ; DE = c / 2
        push hl
        add hl,de               ; c * 3 / 2
        ld de,FATBUF
        add hl,de
        ld e,(hl)
        inc hl
        ld d,(hl)
        pop hl
        bit 0,l
        jr z,.even
        ld b,4
.sh:    srl d
        rr e
        djnz .sh
        ret
.even:  ld a,d
        and 0Fh
        ld d,a
        ret

; クラスタ HL の、装置全体でのセクタ番号 → sector (4 バイト)
;  part + datastart + (HL - 2) * spc
clus2sec:
        dec hl
        dec hl
        ld de,0                 ; DEHL = (HL - 2)
        ld a,(spc)
.m:     rrca
        jr c,.md
        add hl,hl
        rl e
        rl d
        jr .m
.md:    ld bc,(datastart)
        add hl,bc
        jr nc,.n1
        inc de
.n1:    ld bc,(part)
        add hl,bc
        ex de,hl
        ld bc,(part + 2)
        adc hl,bc
        ld (sector + 2),hl
        ld (sector),de
        ret

puts:   ld a,(hl)
        or a
        ret z
        call CHPUT
        inc hl
        jr puts

s_title: db "AirDesk: DSK ｶﾗ ｷﾄﾞｳ", 13, 10, 13, 10, 0
s_boot:  db "ﾘｾｯﾄ ｼﾃ DSK ｶﾗ ｷﾄﾞｳｼﾏｽ", 13, 10, "(ﾓｳｲﾁﾄﾞ ﾘｾｯﾄ ｽﾙﾄ ﾓﾄﾞﾘﾏｽ)", 13, 10, 0
s_fail:  db "DSK ｶﾗ ｷﾄﾞｳ ﾃﾞｷﾏｾﾝ:", 13, 10, 0
s_key:   db 13, 10, 13, 10, "ﾅﾆｶ ｷｰｦ ｵｽﾄ ﾓﾄﾞﾘﾏｽ", 0
e_nonx:  db "Nextor ｶﾞ ﾐﾂｶﾘﾏｾﾝ", 0
e_drive: db "ESERAMair ﾉ ﾄﾞﾗｲﾌﾞｶﾞ ﾜｶﾘﾏｾﾝ", 0
e_devb:  db "ﾄﾞﾗｲﾊﾞｶﾞ ﾃﾞﾊﾞｲｽｶﾞﾀ ﾃﾞﾊ ｱﾘﾏｾﾝ", 0
e_read:  db "ﾃﾞｨｽｸｦ ﾖﾒﾏｾﾝ", 0
e_bpb:   db "ｾｸﾀｶﾞ 512 ﾊﾞｲﾄ ﾃﾞﾊ ｱﾘﾏｾﾝ", 0
e_nofile: db "DSK ﾌｧｲﾙｶﾞ ﾐﾂｶﾘﾏｾﾝ", 0
e_small: db "DSK ｶﾞ ﾁｲｻｽｷﾞﾏｽ", 0
e_bigfat: db "FAT ｶﾞ ｵｵｷｽｷﾞﾏｽ", 0
e_frag:  db "DSK ｶﾞ ﾋﾄﾂﾂﾞｷﾆ ｵｶﾚﾃｲﾏｾﾝ", 0
e_write: db "AIRBOOT.EMU ｦ ｶｹﾏｾﾝ", 0
emuname: db "AIRBOOT EMU"
emusig:  db "NEXTOR_EMU_DATA", 0

; エミュレーションのデータ: 見出し 24 バイト + 1 件 8 バイト
emudata: db "NEXTOR_EMU_DATA", 0
        db 1                    ; 件数
        db 1                    ; 起動する番号
        dw 0                    ; 作業場所 (起動時に決める)
        db 0, 0, 0, 0
        db 0, 0                 ; 装置 / LUN (データファイルと同じ = 0)
        ds 4                    ; 最初のセクタ
        dw 0                    ; セクタ数

drv:    db 0
dev:    db 0
lun:    db 0
part:   ds 4
spc:    db 0
fatstart: dw 0
fatsz:  dw 0
rootstart: dw 0
rootsecs: dw 0
datastart: dw 0
imgclus: dw 0
imgsecs: dw 0
fname:  dw 0
rsec:   dw 0
rleft:  dw 0
fcl:    dw 0
fsize:  ds 4
sector: ds 4
gbuf:   ds 64
dbuf:   ds 64
fcb:    ds 37
secbuf: ds 512
last:
