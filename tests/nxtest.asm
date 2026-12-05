; ===========================================================================
;  NXTEST.BIN  -  Nextor のディスクイメージのマウントを実機で確かめる (開発用)
;
;   1. _DOSVER (6Fh) を Nextor の合図つきで呼び、Nextor の版と DOS1 / DOS2 モードを表示
;   2. 今のドライブ (ESERAMair) のドライバの情報 (_GDLI / _GDRVR): フラグ bit0 = デバイス型
;      (Nextor の「ディスクエミュレーション」で起動するにはデバイス型のドライバが要る)
;   3. 空いているドライブに NXTEST.DSK を読み込み専用でマウント (_MAPDRV 7Ch, B=3)
;   4. マウントできたら、そのドライブの最初のファイル名を表示 (FCB の検索)
;   5. マウントを外す
;  結果は画面に出し、NXTEST.TXT にも書く (PC から REST で読める)。
;  起動: CLEAR 200,&HBFFF : BLOAD "NXTEST.BIN",R
; ===========================================================================

CHPUT       equ 00A2h
CHGET       equ 009Fh
KILBUF      equ 0156h
BDOS        equ 0F37Dh

F_CLOSE     equ 10h
F_SFIRST    equ 11h
F_CREATE    equ 16h
_CURDRV     equ 19h
F_SETDTA    equ 1Ah
F_WRBLK     equ 26h
_DOSVER     equ 6Fh
_GDRVR      equ 78h
_GDLI       equ 79h
_MAPDRV     equ 7Ch

        output "build/NXTEST.BIN"
        org 0C000h - 7
        db 0FEh
        dw start, last - 1, start

start:
        ld hl,log
        ld (logp),hl
        ld hl,s_title
        call puts

        ; ---- 1. DOSVER
        push ix
        push iy
        ld b,5Ah
        ld hl,1234h
        ld de,0ABCDh
        ld ix,0
        ld iy,0
        ld c,_DOSVER
        call BDOS
        ld (r_a),a
        ld (r_bc),bc
        ld (r_de),de
        ld (r_ix),ix
        ld (r_iy),iy
        pop iy
        pop ix
        ld hl,s_dosver
        call puts
        ld a,(r_a)
        call phex
        ld hl,s_b
        call puts
        ld a,(r_bc + 1)
        call phex
        ld hl,s_c
        call puts
        ld a,(r_bc)
        call phex
        ld hl,s_de
        call puts
        ld hl,(r_de)
        call phex16
        call nl
        ld hl,s_ix
        call puts
        ld hl,(r_ix)
        call phex16
        ld hl,s_iy
        call puts
        ld hl,(r_iy)
        call phex16
        call nl
        ; Nextor の版 (IXh=1 のとき IXl.IYh.IYl)
        ld a,(r_ix + 1)
        cp 1
        jr nz,.notnx
        ld hl,s_nextor
        call puts
        ld a,(r_ix)
        call pdec
        ld a,'.'
        call putc
        ld a,(r_iy + 1)
        call pdec
        ld a,'.'
        call putc
        ld a,(r_iy)
        call pdec
        ld a,(r_bc + 1)
        cp 2
        ld hl,s_dos2
        jr nc,.m2
        ld hl,s_dos1
.m2:    call puts
        jr .ver_done
.notnx: ld hl,s_nonx
        call puts
.ver_done:

        ; ---- 2. 今のドライブのドライバ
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
        ld a,(curdrv)
        ld hl,gbuf
        ld c,_GDLI
        call BDOS
        or a
        jr nz,.gerr
        ld hl,s_st
        call puts
        ld a,(gbuf)
        call phex
        ld a,(gbuf + 1)
        ld d,a
        ld a,(gbuf + 2)
        ld e,a
        xor a
        ld hl,dbuf
        ld c,_GDRVR
        call BDOS
        or a
        jr nz,.gerr
        ld hl,s_flags
        call puts
        ld a,(dbuf + 4)
        call phex
        and 1
        ld hl,s_devb
        jr nz,.fl
        ld hl,s_drvb
.fl:    call puts
        ld hl,s_name
        call puts
        ld hl,dbuf + 8
        ld b,32
.nm:    ld a,(hl)
        or a
        jr z,.nme
        call putc
        inc hl
        djnz .nm
.nme:   call nl
        jr .find
.gerr:  push af
        ld hl,s_err
        call puts
        pop af
        call phex
        call nl

        ; ---- 3. 空いているドライブを探してマウント
.find:  xor a
.fd:    ld (mdrv),a
        ld hl,gbuf
        ld c,_GDLI
        call BDOS
        or a
        jr nz,.nofree           ; ドライブ番号が大きすぎる
        ld a,(gbuf)
        or a
        jr z,.free
        ld a,(mdrv)
        inc a
        cp 8
        jr c,.fd
.nofree:
        ld hl,s_nofree
        call puts
        jp done
.free:  ld hl,s_mount
        call puts
        ld a,(mdrv)
        add a,'A'
        call putc
        ld a,':'
        call putc
        call nl
        ld a,(curdrv)           ; "X:NXTEST.DSK"
        add a,'A'
        ld (fname),a
        ld a,(mdrv)
        ld b,3
        ld d,1                  ; 読み込み専用
        ld hl,fname
        ld c,_MAPDRV
        call BDOS
        ld (merr),a
        ld hl,s_res
        call puts
        ld a,(merr)
        call phex
        call nl
        ld a,(merr)
        or a
        jp nz,done

        ; ---- 4. マウントしたドライブの中身
        ld a,(mdrv)
        ld hl,gbuf
        ld c,_GDLI
        call BDOS
        ld hl,s_st
        call puts
        ld a,(gbuf)
        call phex
        ld hl,s_clus
        call puts
        ld hl,(gbuf + 17)
        call phex16
        call nl
        ld de,dta
        ld c,F_SETDTA
        call BDOS
        ld hl,sfcb
        ld b,37
.fz:    ld (hl),0
        inc hl
        djnz .fz
        ld a,(mdrv)
        inc a
        ld (sfcb),a
        ld hl,sfcb + 1
        ld b,11
.fq:    ld (hl),'?'
        inc hl
        djnz .fq
        ld de,sfcb
        ld c,F_SFIRST
        call BDOS
        push af
        ld hl,s_file
        call puts
        pop af
        or a
        jr nz,.nof
        ld hl,dta + 1
        ld b,11
.fn:    ld a,(hl)
        call putc
        inc hl
        djnz .fn
        call nl
        jr .umount
.nof:   call phex
        call nl

        ; ---- 5. 外す
.umount:
        ld a,(mdrv)
        ld b,0
        ld c,_MAPDRV
        call BDOS
        push af
        ld hl,s_umount
        call puts
        pop af
        call phex
        call nl

done:   call savelog
        ld hl,s_key
        call puts
        call KILBUF
        call CHGET
        ret

; ---------------------------------------------------------------- 表示 (画面と記録)
putc:   push hl
        push af
        call CHPUT
        pop af
        ld hl,(logp)
        ld (hl),a
        inc hl
        ld (logp),hl
        pop hl
        ret
puts:   ld a,(hl)
        or a
        ret z
        call putc
        inc hl
        jr puts
nl:     ld a,13
        call putc
        ld a,10
        jp putc
phex16: ld a,h
        call phex
        ld a,l
phex:   push af
        rrca
        rrca
        rrca
        rrca
        call .d
        pop af
.d:     and 0Fh
        add a,'0'
        cp '9' + 1
        jr c,.p
        add a,7
.p:     jp putc
pdec:   ld b,100                ; 0-255 を 10 進で (先頭の 0 は出さない)
        ld c,0
        call .dg
        ld b,10
        call .dg
        add a,'0'
        jp putc
.dg:    ld d,'0' - 1
.l:     inc d
        sub b
        jr nc,.l
        add a,b
        push af
        ld a,d
        cp '0'
        jr nz,.o
        ld a,c
        or a
        jr z,.s
        ld a,d
.o:     ld c,1
        call putc
.s:     pop af
        ret

; 記録を NXTEST.TXT に書く (DOS1 の FCB)
savelog:
        ld hl,lfcb
        ld b,37
.z:     ld (hl),0
        inc hl
        djnz .z
        ld hl,lname
        ld de,lfcb + 1
        ld bc,11
        ldir
        ld de,lfcb
        ld c,F_CREATE
        call BDOS
        or a
        ret nz
        ld hl,1
        ld (lfcb + 14),hl       ; レコード長 1
        ld de,log
        ld c,F_SETDTA
        call BDOS
        ld hl,(logp)
        ld de,log
        or a
        sbc hl,de
        ld de,lfcb
        ld c,F_WRBLK
        call BDOS
        ld de,lfcb
        ld c,F_CLOSE
        jp BDOS

s_title:  db "NXTEST - Nextor mount test", 13, 10, 13, 10, 0
s_dosver: db "DOSVER A=", 0
s_b:      db " B=", 0
s_c:      db " C=", 0
s_de:     db " DE=", 0
s_ix:     db "IX=", 0
s_iy:     db " IY=", 0
s_nextor: db "Nextor ", 0
s_dos1:   db " (DOS1 mode)", 13, 10, 0
s_dos2:   db " (DOS2 mode)", 13, 10, 0
s_nonx:   db "Nextor not detected", 13, 10, 0
s_cur:    db 13, 10, "Current drive ", 0
s_st:     db " status=", 0
s_flags:  db 13, 10, "Driver flags=", 0
s_devb:   db " (device-based)", 0
s_drvb:   db " (drive-based)", 0
s_name:   db 13, 10, "Driver: ", 0
s_err:    db " error=", 0
s_nofree: db 13, 10, "No free drive letter", 13, 10, 0
s_mount:  db 13, 10, "Mount NXTEST.DSK on ", 0
s_res:    db "MAPDRV result=", 0
s_clus:   db " cluster=", 0
s_file:   db 13, 10, "First file: ", 0
s_umount: db "Unmount result=", 0
s_key:    db 13, 10, "Press any key", 0
fname:    db "A:NXTEST.DSK", 0
lname:    db "NXTEST  TXT"

r_a:    db 0
r_bc:   dw 0
r_de:   dw 0
r_ix:   dw 0
r_iy:   dw 0
curdrv: db 0
mdrv:   db 0
merr:   db 0
logp:   dw 0
gbuf:   ds 64
dbuf:   ds 64
dta:    ds 40
sfcb:   ds 37
lfcb:   ds 37
log:    ds 1024
last:
